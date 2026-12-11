using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

namespace ForceDelete
{
    internal enum Outcome
    {
        Deleted,
        Scheduled,
        Failed
    }

    internal sealed class Report
    {
        public int DeletedCount;
        public int ScheduledCount;
        public int ClosedHandles;
        public int UnreadableProcesses;
        public int BlockedItems;
        public bool NeedsElevation;

        public readonly List<string> Failures = new List<string>();

        private readonly List<string> _notes = new List<string>();
        private readonly HashSet<string> _seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public IEnumerable<string> Notes { get { return _notes; } }

        public void Note(string note)
        {
            if (_seen.Add(note)) _notes.Add(note);
        }

        public Outcome Outcome
        {
            get
            {
                if (Failures.Count > 0) return Outcome.Failed;
                if (ScheduledCount > 0) return Outcome.Scheduled;
                return Outcome.Deleted;
            }
        }
    }

    /// <summary>
    /// 删除阶梯。顺序就是优先级：用能生效的最轻手段，而不是最猛的那个。
    ///   1. POSIX 语义删除 —— 别的句柄还开着，文件名也能立刻消失，字节等最后一个句柄关闭时释放
    ///   2. 关掉占用它的句柄（需要管理员权限），再删
    ///   3. --reboot —— 交给下次开机（PendingFileRenameOperations），用于用户态确实破不了的锁
    /// </summary>
    internal static class Deleter
    {
        public static Report Delete(string path, bool allowReboot)
        {
            var report = new Report();
            Privilege.EnableDebug();

            uint attributes = Native.GetFileAttributesW(path);
            bool isDirectory = attributes != Native.InvalidFileAttributes
                && (attributes & Native.FileAttributeDirectory) != 0;

            if (isDirectory) DeleteTree(path, allowReboot, report);
            else DeleteItem(path, allowReboot, report);

            return report;
        }

        private static void DeleteTree(string root, bool allowReboot, Report report)
        {
            // 先一次性关掉整棵子树里的句柄：监视器（索引器、同步盘、图标缓存）会在毫秒级重新打开，
            // 边删边关追不上它们。
            Target target = Target.Create(root);
            if (target != null) HandleCloser.Close(target, report);

            DeleteDirectory(root, allowReboot, report, 0);
        }

        private static bool DeleteDirectory(string dir, bool allowReboot, Report report, int depth)
        {
            if (depth > 64)
            {
                report.Failures.Add(PathUtil.Display(dir) + " —— 目录嵌套过深，已放弃");
                return false;
            }

            string[] files = SafeEnumerate(dir, false, report);
            string[] subdirectories = SafeEnumerate(dir, true, report);
            if (files == null || subdirectories == null) return false;

            bool childrenGone = true;

            foreach (string file in files)
                if (!DeleteItem(file, allowReboot, report)) childrenGone = false;

            foreach (string sub in subdirectories)
            {
                uint attributes = Native.GetFileAttributesW(sub);
                bool isLink = attributes != Native.InvalidFileAttributes
                    && (attributes & Native.FileAttributeReparsePoint) != 0;

                // 符号链接 / 目录联接只删链接本身，绝不递归进去
                if (isLink)
                {
                    if (!DeleteItem(sub, allowReboot, report)) childrenGone = false;
                }
                else if (!DeleteDirectory(sub, allowReboot, report, depth + 1))
                {
                    childrenGone = false;
                }
            }

            // 里面还有东西：删不掉，失败项已经记在孩子身上了
            if (!childrenGone) return false;

            return DeleteDirectoryItself(dir, allowReboot, report);
        }

        private static bool DeleteDirectoryItself(string dir, bool allowReboot, Report report)
        {
            uint status = 0;
            int win32 = 0;

            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (TryPosixDelete(dir, out status, out win32))
                {
                    report.DeletedCount++;
                    return true;
                }
                if (!IsSharingViolation(status, win32)) break;

                Target target = Target.Create(dir);
                if (target != null) HandleCloser.Close(target, report);
                Thread.Sleep(60 * (attempt + 1));
            }

            if (allowReboot && Native.MoveFileExW(dir, null, Native.MoveFileDelayUntilReboot))
            {
                report.ScheduledCount++;
                return true;
            }

            AddFailure(report, dir, status, win32);
            return false;
        }

        private static bool DeleteItem(string path, bool allowReboot, Report report)
        {
            uint status;
            int win32;
            if (TryPosixDelete(path, out status, out win32))
            {
                report.DeletedCount++;
                return true;
            }

            // 共享冲突 = 有人没开 FILE_SHARE_DELETE。关掉这些句柄，POSIX 语义才用得上。
            if (IsSharingViolation(status, win32))
            {
                Target target = Target.Create(path);
                if (target == null)
                {
                    report.Note("读不到文件标识，无法定位是谁占着它");
                }
                else if (HandleCloser.Close(target, report) > 0 && TryPosixDelete(path, out status, out win32))
                {
                    report.DeletedCount++;
                    return true;
                }
            }

            if (allowReboot && Native.MoveFileExW(path, null, Native.MoveFileDelayUntilReboot))
            {
                report.ScheduledCount++;
                return true;
            }

            AddFailure(report, path, status, win32);
            return false;
        }

        /// <summary>
        /// 枚举目录里的一层。必须用 FindFirstFileW：.NET Framework 的 Directory.GetFiles
        /// 拒绝 \\?\ 扩展路径（报「路径中具有非法字符」），而长路径正是靠这个前缀绕开 MAX_PATH 的。
        /// </summary>
        private static string[] SafeEnumerate(string dir, bool directories, Report report)
        {
            var found = new List<string>();
            string prefix = dir.EndsWith("\\") ? dir : dir + "\\";

            Win32FindData data;
            IntPtr search = Native.FindFirstFileW(prefix + "*", out data);
            if (search == new IntPtr(-1))
            {
                int error = Marshal.GetLastWin32Error();
                if (error == Win32Error.FileNotFound) return found.ToArray();

                report.Failures.Add(PathUtil.Display(dir) + " —— 无法列出内容（Windows 错误 " + error + "）");
                return null;
            }

            try
            {
                do
                {
                    string name = data.FileName;
                    if (name == "." || name == "..") continue;

                    bool isDirectory = (data.FileAttributes & Native.FileAttributeDirectory) != 0;
                    if (isDirectory != directories) continue;

                    found.Add(prefix + name);
                }
                while (Native.FindNextFileW(search, out data));
            }
            finally
            {
                Native.FindClose(search);
            }
            return found.ToArray();
        }

        private static void AddFailure(Report report, string path, uint status, int win32)
        {
            if (IsSharingViolation(status, win32)) report.BlockedItems++;
            report.Failures.Add(PathUtil.Display(path) + " —— " + Explain(status, win32));
        }

        private static bool IsSharingViolation(uint status, int win32)
        {
            return status == NtStatus.SharingViolation || win32 == Win32Error.SharingViolation;
        }

        /// <summary>
        /// POSIX 语义删除：文件名立刻解除链接，即使还有别的句柄开着；只读属性一并忽略。
        /// 目录用 FILE_FLAG_BACKUP_SEMANTICS 打开；FILE_FLAG_OPEN_REPARSE_POINT 保证删的是链接本身。
        /// </summary>
        public static bool TryPosixDelete(string path, out uint status, out int win32)
        {
            status = 0;
            win32 = 0;

            IntPtr handle = Native.CreateFileW(path, Native.Delete | Native.Synchronize, Native.ShareAll,
                IntPtr.Zero, Native.OpenExisting,
                Native.FileFlagBackupSemantics | Native.FileFlagOpenReparsePoint, IntPtr.Zero);

            if (handle == IntPtr.Zero || handle.ToInt64() == -1)
            {
                win32 = Marshal.GetLastWin32Error();
                if (win32 == Win32Error.SharingViolation) status = NtStatus.SharingViolation;
                else if (win32 == Win32Error.AccessDenied) status = NtStatus.AccessDenied;
                return false;
            }

            try
            {
                var info = new FileDispositionInformationEx();
                info.Flags = Native.DispositionDelete | Native.DispositionPosixSemantics |
                             Native.DispositionIgnoreReadonly;

                IoStatusBlock ioStatus;
                status = Native.NtSetInformationFile(handle, out ioStatus, ref info,
                    Marshal.SizeOf(typeof(FileDispositionInformationEx)), Native.FileDispositionInformationEx);

                if (status == NtStatus.InvalidParameter)
                {
                    // 不认识 EX 标志的旧系统：退回经典语义
                    IntPtr legacy = Marshal.AllocHGlobal(1);
                    try
                    {
                        Marshal.WriteByte(legacy, 1);
                        status = Native.NtSetInformationFileRaw(handle, out ioStatus, legacy, 1,
                            Native.FileDispositionInformation);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(legacy);
                    }
                }

                return status == NtStatus.Success;
            }
            finally
            {
                Native.CloseHandle(handle);
            }
        }

        private static string Explain(uint status, int win32)
        {
            if (status == NtStatus.SharingViolation || win32 == Win32Error.SharingViolation)
                return "被其他进程占用，且对方没有以「共享删除」方式打开";
            if (status == NtStatus.CannotDelete)
                return "文件被映射为映像（正在运行的 exe/dll），不能删除";
            if (status == NtStatus.AccessDenied || win32 == Win32Error.AccessDenied)
                return "拒绝访问：当前账户没有 DELETE 权限（这是权限问题，不是占用）";
            if (status == NtStatus.DirectoryNotEmpty)
                return "目录里还有东西没删掉";
            if (win32 != 0)
                return "Windows 错误 " + win32 + "（" + new Win32Exception(win32).Message + "）";
            return "NTSTATUS 0x" + status.ToString("X8");
        }
    }
}
