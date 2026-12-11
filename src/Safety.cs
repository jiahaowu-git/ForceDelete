using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace ForceDelete
{
    internal static class Privilege
    {
        public static bool IsElevated()
        {
            try
            {
                var identity = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>打开 SeDebugPrivilege，否则读不到其他进程的句柄。</summary>
        public static bool EnableDebug()
        {
            IntPtr token;
            if (!Native.OpenProcessToken(Native.GetCurrentProcess(),
                    Native.TokenAdjustPrivileges | Native.TokenQuery, out token))
                return false;

            try
            {
                Luid luid;
                if (!Native.LookupPrivilegeValueW(null, "SeDebugPrivilege", out luid)) return false;

                var privileges = new TokenPrivileges();
                privileges.PrivilegeCount = 1;
                privileges.Luid = luid;
                privileges.Attributes = Native.SePrivilegeEnabled;

                if (!Native.AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero))
                    return false;
                // 成功返回但 ERROR_NOT_ALL_ASSIGNED = 令牌里其实没有这个特权（非管理员）
                return Marshal.GetLastWin32Error() != Win32Error.NotAllAssigned;
            }
            finally
            {
                Native.CloseHandle(token);
            }
        }
    }

    /// <summary>硬限制：哪些进程碰不得、哪些路径删不得。在别的进程里关句柄，轻则程序崩溃，重则蓝屏。</summary>
    internal static class Safety
    {
        private static readonly string[] DeniedProcesses =
        {
            "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon",
            "services", "lsass", "lsaiso", "memcompression", "msmpeng"
        };

        public static bool IsDeniedProcess(int pid, string name, out string reason)
        {
            reason = "";
            if (pid <= 4)
            {
                reason = "系统进程";
                return true;
            }

            string baseName = name;
            if (baseName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                baseName = baseName.Substring(0, baseName.Length - 4);

            for (int i = 0; i < DeniedProcesses.Length; i++)
            {
                if (string.Equals(baseName, DeniedProcesses[i], StringComparison.OrdinalIgnoreCase))
                {
                    reason = "关键系统进程，关闭它的句柄可能让系统崩溃";
                    return true;
                }
            }

            if (ProcessProbe.IsProtected(pid))
            {
                reason = "受 PPL 保护";
                return true;
            }
            return false;
        }

        public static bool IsProtectedPath(string displayPath, out string reason)
        {
            reason = "";
            string path = displayPath.TrimEnd('\\');
            if (path.Length == 0)
            {
                reason = "无效路径";
                return true;
            }

            try
            {
                if (string.Equals(PathUtil.Display(Path.GetPathRoot(path)), path, StringComparison.OrdinalIgnoreCase))
                {
                    reason = "这是磁盘或共享的根目录";
                    return true;
                }
            }
            catch
            {
                // GetPathRoot 抛异常说明路径本身就不正常，交给后面的存在性检查去报错
            }

            string[] guarded =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };

            for (int i = 0; i < guarded.Length; i++)
            {
                string guard = guarded[i];
                if (string.IsNullOrEmpty(guard)) continue;

                if (string.Equals(path, guard, StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith(guard + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    reason = "系统目录（" + guard + "）";
                    return true;
                }
            }
            return false;
        }
    }
}
