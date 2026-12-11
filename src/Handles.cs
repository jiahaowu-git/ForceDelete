using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace ForceDelete
{
    /// <summary>
    /// 一个待删除的目标。身份是「卷序列号 + 64 位文件 ID」，不是路径字符串 ——
    /// 硬链接、\\?\ 别名、盘符映射都骗不过它。
    /// 目标是目录时，额外按路径前缀匹配整棵子树：被占的几乎总是里面的文件，而不是目录本身。
    /// </summary>
    internal sealed class Target
    {
        public string Path;
        public uint Volume;
        public ulong FileId;
        public bool IsDirectory;

        private string _subtreePrefix;

        /// <summary>打不开目标（拿不到身份）时返回 null。</summary>
        public static Target Create(string path)
        {
            uint volume;
            ulong fileId;
            if (!HandleScanner.TryGetIdentity(path, out volume, out fileId)) return null;

            var target = new Target();
            target.Path = path;
            target.Volume = volume;
            target.FileId = fileId;

            uint attributes = Native.GetFileAttributesW(path);
            target.IsDirectory = attributes != Native.InvalidFileAttributes
                && (attributes & Native.FileAttributeDirectory) != 0;
            if (target.IsDirectory)
                target._subtreePrefix = PathUtil.Display(path).TrimEnd('\\').ToUpperInvariant() + "\\";
            return target;
        }

        /// <summary>这个句柄指向的是不是目标本身（或目标目录内部）。</summary>
        public bool Matches(IntPtr handle)
        {
            uint volume;
            ulong fileId;
            if (!HandleScanner.TryGetIdentity(handle, out volume, out fileId)) return false;
            if (volume != Volume) return false;
            if (fileId == FileId) return true;
            if (!IsDirectory) return false;

            string path;
            if (!HandleScanner.TryGetPath(handle, out path)) return false;
            return path.ToUpperInvariant().StartsWith(_subtreePrefix, StringComparison.Ordinal);
        }
    }

    internal sealed class HandleMatch
    {
        public int Pid;
        public long Handle;
        public uint GrantedAccess;
    }

    internal sealed class ScanResult
    {
        public readonly List<HandleMatch> Matches = new List<HandleMatch>();
        public int UnreadableProcesses;
    }

    /// <summary>
    /// 枚举全系统打开的句柄，找出指向目标的那几个。
    /// 匹配靠对象身份（GetFileInformationByHandle），不靠 NtQueryObject 解析名字 ——
    /// 后者在某些过滤驱动上会死锁，而且身份比路径更准。
    /// </summary>
    internal static class HandleScanner
    {
        private static int _fileTypeIndex = -1;

        public static ScanResult Scan(Target target)
        {
            var result = new ScanResult();
            int typeIndex = FileTypeIndex();
            if (typeIndex < 0) return result;

            SystemHandleEntry[] entries = QueryAllHandles();
            var processes = new Dictionary<int, IntPtr>();
            var unreadable = new HashSet<int>();
            IntPtr self = Native.GetCurrentProcess();
            uint selfPid = Native.GetCurrentProcessId();

            try
            {
                for (int i = 0; i < entries.Length; i++)
                {
                    SystemHandleEntry entry = entries[i];
                    if (entry.ObjectTypeIndex != typeIndex) continue;

                    int pid = (int)entry.ProcessId.ToInt64();
                    if (pid <= 0 || (uint)pid == selfPid) continue;

                    IntPtr process;
                    if (!processes.TryGetValue(pid, out process))
                    {
                        process = Native.OpenProcess(
                            Native.ProcessDupHandle | Native.ProcessQueryLimitedInformation, false, pid);
                        processes[pid] = process;
                    }
                    if (process == IntPtr.Zero)
                    {
                        unreadable.Add(pid);
                        continue;
                    }

                    IntPtr local;
                    if (!Native.DuplicateHandle(process, entry.HandleValue, self, out local, 0, false,
                            Native.DuplicateSameAccess))
                        continue;

                    try
                    {
                        // File 对象类型也覆盖管道和字符设备；同步管道会让 GetFileInformationByHandle 永久阻塞。
                        if (Native.GetFileType(local) != Native.FileTypeDisk) continue;
                        if (!target.Matches(local)) continue;

                        var match = new HandleMatch();
                        match.Pid = pid;
                        match.Handle = entry.HandleValue.ToInt64();
                        match.GrantedAccess = entry.GrantedAccess;
                        result.Matches.Add(match);
                    }
                    finally
                    {
                        Native.CloseHandle(local);
                    }
                }
            }
            finally
            {
                foreach (KeyValuePair<int, IntPtr> pair in processes)
                    if (pair.Value != IntPtr.Zero) Native.CloseHandle(pair.Value);
            }

            result.UnreadableProcesses = unreadable.Count;
            return result;
        }

        public static bool TryGetIdentity(string path, out uint volume, out ulong fileId)
        {
            volume = 0;
            fileId = 0;

            // 0 访问权限 + 全共享：只读元数据，不参与任何共享冲突。
            IntPtr handle = Native.CreateFileW(path, 0, Native.ShareAll, IntPtr.Zero, Native.OpenExisting,
                Native.FileFlagBackupSemantics | Native.FileFlagOpenReparsePoint, IntPtr.Zero);
            if (handle == IntPtr.Zero || handle.ToInt64() == -1) return false;

            try
            {
                return TryGetIdentity(handle, out volume, out fileId);
            }
            finally
            {
                Native.CloseHandle(handle);
            }
        }

        public static bool TryGetIdentity(IntPtr handle, out uint volume, out ulong fileId)
        {
            volume = 0;
            fileId = 0;

            ByHandleFileInformation info;
            if (!Native.GetFileInformationByHandle(handle, out info)) return false;

            volume = info.VolumeSerialNumber;
            fileId = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
            return true;
        }

        public static bool TryGetPath(IntPtr handle, out string path)
        {
            path = "";
            char[] buffer = new char[1024];
            int length = Native.GetFinalPathNameByHandleW(handle, buffer, buffer.Length, 0);
            if (length <= 0) return false;
            if (length >= buffer.Length)
            {
                buffer = new char[length + 2];
                length = Native.GetFinalPathNameByHandleW(handle, buffer, buffer.Length, 0);
                if (length <= 0 || length >= buffer.Length) return false;
            }
            path = PathUtil.Display(new string(buffer, 0, length));
            return true;
        }

        /// <summary>句柄表里的「文件」类型号随 Windows 版本变化，所以自己开一个文件，从表里反查。</summary>
        private static int FileTypeIndex()
        {
            if (_fileTypeIndex >= 0) return _fileTypeIndex;

            string probe = Path.Combine(Path.GetTempPath(), "forcedelete-probe-" + Guid.NewGuid().ToString("N"));
            try
            {
                File.WriteAllText(probe, "x");
                IntPtr handle = Native.CreateFileW(probe, 0, Native.ShareAll, IntPtr.Zero, Native.OpenExisting, 0,
                    IntPtr.Zero);
                if (handle == IntPtr.Zero || handle.ToInt64() == -1) return -1;

                try
                {
                    long mine = handle.ToInt64();
                    uint pid = Native.GetCurrentProcessId();
                    SystemHandleEntry[] entries = QueryAllHandles();
                    for (int i = 0; i < entries.Length; i++)
                    {
                        if (entries[i].ProcessId.ToInt64() == pid && entries[i].HandleValue.ToInt64() == mine)
                        {
                            _fileTypeIndex = entries[i].ObjectTypeIndex;
                            return _fileTypeIndex;
                        }
                    }
                }
                finally
                {
                    Native.CloseHandle(handle);
                }
            }
            catch
            {
                // 探针失败只是拿不到类型号，不该让删除流程崩掉
            }
            finally
            {
                try { File.Delete(probe); } catch { }
            }
            return -1;
        }

        private static SystemHandleEntry[] QueryAllHandles()
        {
            var empty = new SystemHandleEntry[0];
            int size = 1 << 21;
            int entrySize = Marshal.SizeOf(typeof(SystemHandleEntry));

            for (int attempt = 0; attempt < 8; attempt++)
            {
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    int needed;
                    uint status = Native.NtQuerySystemInformation(Native.SystemExtendedHandleInformation, buffer,
                        size, out needed);

                    if (status == NtStatus.InfoLengthMismatch || status == NtStatus.BufferTooSmall ||
                        status == NtStatus.BufferOverflow)
                    {
                        size = Math.Max(needed + (1 << 16), size * 2);
                        continue;
                    }
                    if (status != NtStatus.Success) return empty;

                    long count = Marshal.ReadIntPtr(buffer).ToInt64();
                    var entries = new SystemHandleEntry[count];
                    // 头部是 NumberOfHandles + Reserved 两个指针
                    IntPtr cursor = IntPtr.Add(buffer, IntPtr.Size * 2);
                    for (long i = 0; i < count; i++)
                    {
                        entries[i] = (SystemHandleEntry)Marshal.PtrToStructure(cursor, typeof(SystemHandleEntry));
                        cursor = IntPtr.Add(cursor, entrySize);
                    }
                    return entries;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            return empty;
        }
    }

    /// <summary>关闭占用目标的句柄。每个句柄在真正关闭前都会重新校验它指向的还是不是目标。</summary>
    internal static class HandleCloser
    {
        public static int Close(Target target, Report report)
        {
            ScanResult scan = HandleScanner.Scan(target);
            if (scan.UnreadableProcesses > report.UnreadableProcesses)
                report.UnreadableProcesses = scan.UnreadableProcesses;
            if (scan.Matches.Count == 0) return 0;

            var byProcess = new Dictionary<int, List<HandleMatch>>();
            foreach (HandleMatch match in scan.Matches)
            {
                List<HandleMatch> list;
                if (!byProcess.TryGetValue(match.Pid, out list))
                {
                    list = new List<HandleMatch>();
                    byProcess[match.Pid] = list;
                }
                list.Add(match);
            }

            int closed = 0;
            IntPtr self = Native.GetCurrentProcess();

            foreach (KeyValuePair<int, List<HandleMatch>> pair in byProcess)
            {
                int pid = pair.Key;
                string name = ProcessProbe.NameOf(pid);

                string reason;
                if (Safety.IsDeniedProcess(pid, name, out reason))
                {
                    report.Note("拒绝触碰 " + name + "（PID " + pid + "）：" + reason);
                    continue;
                }

                IntPtr process = Native.OpenProcess(Native.ProcessDupHandle, false, pid);
                if (process == IntPtr.Zero)
                {
                    report.Note("无法打开 " + name + "（PID " + pid + "）：" +
                                (Privilege.IsElevated() ? "受系统保护" : "需要管理员权限"));
                    report.NeedsElevation = true;
                    continue;
                }

                try
                {
                    foreach (HandleMatch match in pair.Value)
                    {
                        // 第一步：先复制一份（不关源句柄），重新确认它指向的还是目标。
                        // 从枚举到现在，源句柄可能已经关闭、句柄号被复用给了别的对象。
                        IntPtr probe;
                        if (!Native.DuplicateHandle(process, new IntPtr(match.Handle), self, out probe, 0, false,
                                Native.DuplicateSameAccess))
                            continue;

                        bool stillTarget;
                        try { stillTarget = target.Matches(probe); }
                        finally { Native.CloseHandle(probe); }
                        if (!stillTarget) continue;

                        if ((match.GrantedAccess & 0x0002) != 0 || (match.GrantedAccess & 0x0004) != 0)
                            report.Note(name + "（PID " + pid + "）以写方式打开着它，未保存的数据可能丢失");

                        // 第二步：确认无误后才在对方进程里关掉它。
                        IntPtr copy;
                        if (Native.DuplicateHandle(process, new IntPtr(match.Handle), self, out copy, 0, false,
                                Native.DuplicateCloseSource))
                        {
                            Native.CloseHandle(copy);
                            closed++;
                        }
                    }
                }
                finally
                {
                    Native.CloseHandle(process);
                }
            }

            report.ClosedHandles += closed;
            return closed;
        }
    }

    internal static class ProcessProbe
    {
        public static string NameOf(int pid)
        {
            IntPtr process = Native.OpenProcess(Native.ProcessQueryLimitedInformation, false, pid);
            if (process == IntPtr.Zero) return "pid " + pid;

            try
            {
                char[] buffer = new char[1024];
                int size = buffer.Length;
                if (Native.QueryFullProcessImageNameW(process, 0, buffer, ref size) && size > 0)
                    return Path.GetFileName(new string(buffer, 0, size));
                return "pid " + pid;
            }
            finally
            {
                Native.CloseHandle(process);
            }
        }

        /// <summary>PPL（受保护进程）即使有 SeDebugPrivilege 也打不开，提前识别出来好说实话。</summary>
        public static bool IsProtected(int pid)
        {
            IntPtr process = Native.OpenProcess(Native.ProcessQueryLimitedInformation, false, pid);
            if (process == IntPtr.Zero) return false;

            try
            {
                var info = new ProcessProtectionInformation();
                int returned;
                uint status = Native.NtQueryInformationProcess(process, Native.ProcessProtectionInformation, ref info,
                    2, out returned);
                return status == NtStatus.Success && info.Level != 0;
            }
            finally
            {
                Native.CloseHandle(process);
            }
        }
    }
}
