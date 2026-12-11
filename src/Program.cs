using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;

namespace ForceDelete
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Ui.Init();
            try
            {
                return Run(args);
            }
            catch (Exception e)
            {
                // WinExe 里未捕获的异常会留下一个僵死进程，必须兜住
                string message = "内部错误：" + e.Message;
                if (Ui.IsConsole) Ui.Line(message);
                else Ui.Box(message, Native.MbIconError);
                return 1;
            }
        }

        private static int Run(string[] args)
        {
            if (args.Length == 0)
            {
                // 双击（没有控制台）就是安装向导。命令行里不带参数仍然只显示用法，免得脚本误装。
                if (Ui.IsConsole)
                {
                    Usage();
                    return 2;
                }
                return Interactive();
            }

            bool allowReboot = false;
            var paths = new List<string>();

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg == "--install") return ShellMenu.Install();
                if (arg == "--uninstall") return ShellMenu.Uninstall();
                if (arg == "--reboot") { allowReboot = true; continue; }
                if (arg == "-h" || arg == "--help") { Usage(); return 0; }
                if (arg.Length > 1 && arg[0] == '-')
                {
                    Ui.Line("未知参数：" + arg);
                    Usage();
                    return 2;
                }
                paths.Add(arg);
            }

            if (paths.Count == 0)
            {
                Usage();
                return 2;
            }

            int exitCode = 0;
            for (int i = 0; i < paths.Count; i++)
            {
                int code = RunOne(paths[i], allowReboot);
                if (code > exitCode) exitCode = code;
            }
            return exitCode;
        }

        /// <summary>双击运行时的向导：没装就问要不要装，装了就在重新安装 / 卸载之间选。</summary>
        private static int Interactive()
        {
            if (ShellMenu.IsInstalled())
            {
                int answer = Native.MessageBoxW(IntPtr.Zero,
                    "「强制删除」右键菜单已经安装。\n\n" +
                    "是：重新安装（更新到当前版本）\n" +
                    "否：卸载\n" +
                    "取消：什么都不做",
                    "强制删除", Native.MbYesNoCancel | Native.MbIconQuestion);
                if (answer == Native.IdYes) return ShellMenu.Install();
                if (answer == Native.IdNo) return ShellMenu.Uninstall();
                return 0;
            }

            int confirm = Native.MessageBoxW(IntPtr.Zero,
                "要安装「强制删除」右键菜单吗？\n\n" +
                "安装后，在文件或文件夹上点右键 →「强制删除」，可以直接删掉被其他程序占用的文件。\n\n" +
                "只对当前用户生效，不需要管理员权限。",
                "强制删除", Native.MbYesNo | Native.MbIconQuestion);
            if (confirm != Native.IdYes) return 0;
            return ShellMenu.Install();
        }

        private static int RunOne(string input, bool allowReboot)
        {
            string error;
            string path = PathUtil.Normalize(input, out error);
            if (path == null)
            {
                Complain("路径无效：" + input + "（" + error + "）");
                return 2;
            }

            string display = PathUtil.Display(path);
            if (Native.GetFileAttributesW(path) == Native.InvalidFileAttributes)
            {
                Complain("路径不存在或无法访问：" + display);
                return 2;
            }

            string reason;
            if (Safety.IsProtectedPath(display, out reason))
            {
                Complain("拒绝删除 " + display + "：" + reason);
                return 1;
            }

            return Present(display, Deleter.Delete(path, allowReboot), allowReboot);
        }

        private static int Present(string display, Report report, bool allowReboot)
        {
            if (report.Outcome == Outcome.Deleted)
            {
                string extra = report.ClosedHandles > 0 ? "（关闭了 " + report.ClosedHandles + " 个占用句柄）" : "";
                Ui.Line("已删除：" + display + extra);
                return 0;
            }

            var text = new StringBuilder();
            if (report.Outcome == Outcome.Scheduled) text.Append("已安排在下次开机时删除：").Append(display);
            else text.Append("删除失败：").Append(display);

            foreach (string note in report.Notes) text.Append("\n· ").Append(note);
            foreach (string failure in report.Failures) text.Append("\n· ").Append(failure);

            if (report.Outcome == Outcome.Failed)
            {
                if (report.BlockedItems > 0)
                {
                    if (report.UnreadableProcesses > 0 && !Privilege.IsElevated())
                    {
                        // 读不到别人的句柄表 ≠ 锁在内核里。占用者权限更高时就是这个结果，不能误报。
                        text.Append("\n\n有 ").Append(report.UnreadableProcesses)
                            .Append(" 个进程的句柄表读不到（权限不足）：占用者可能以管理员权限运行，或属于其他用户。");
                        if (Ui.IsConsole) text.Append("以管理员身份运行本工具再试。");
                    }
                    else
                    {
                        text.Append("\n\n没有找到可关闭的句柄：锁在内核里（杀毒 / 同步盘的过滤驱动，" +
                                    "或文件被当作映像加载），或被受保护进程持有，用户态无解。");
                    }
                }
                if (!allowReboot)
                    text.Append("\n可以用 --reboot 把删不掉的项目排到下次开机删除。");
            }

            if (Ui.IsConsole)
            {
                Ui.Line(text.ToString());
                return report.Outcome == Outcome.Failed ? 1 : 0;
            }

            bool needsAdmin = !Privilege.IsElevated() &&
                              (report.NeedsElevation || report.UnreadableProcesses > 0);
            if (needsAdmin)
            {
                text.Append("\n\n需要管理员权限才能解除占用。是否以管理员身份重试？");
                if (Native.MessageBoxW(IntPtr.Zero, text.ToString(), "强制删除",
                        Native.MbYesNo | Native.MbIconQuestion) == Native.IdYes)
                    Elevate(display, allowReboot);
                return 1;
            }

            Ui.Box(text.ToString(), report.Outcome == Outcome.Failed ? Native.MbIconError : Native.MbIconInfo);
            return report.Outcome == Outcome.Failed ? 1 : 0;
        }

        private static void Elevate(string display, bool allowReboot)
        {
            try
            {
                var startInfo = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
                    "\"" + display + "\"" + (allowReboot ? " --reboot" : ""));
                startInfo.UseShellExecute = true;
                startInfo.Verb = "runas";
                Process.Start(startInfo);
            }
            catch (Exception e)
            {
                Ui.Box("无法以管理员身份启动：" + e.Message, Native.MbIconError);
            }
        }

        private static void Complain(string message)
        {
            if (Ui.IsConsole) Ui.Line(message);
            else Ui.Box(message, Native.MbIconError);
        }

        private static void Usage()
        {
            string text =
                "强制删除 —— 删掉被其他进程占用的文件或文件夹\n" +
                "\n" +
                "双击本程序即可安装或卸载右键菜单。命令行用法：\n" +
                "  ForceDelete.exe <路径> [更多路径...] [--reboot]\n" +
                "  ForceDelete.exe --install      安装右键菜单（仅当前用户）\n" +
                "  ForceDelete.exe --uninstall    卸载右键菜单\n" +
                "\n" +
                "删除阶梯（能生效的最轻手段优先）：\n" +
                "  1. POSIX 语义删除：别的句柄还开着，文件名也能立刻消失\n" +
                "  2. 关掉占用它的句柄（需要管理员权限），再删\n" +
                "  3. --reboot：排到下次开机删除（需要管理员权限）\n" +
                "\n" +
                "退出码：0 成功；1 删除失败；2 参数或路径错误";

            if (Ui.IsConsole) Ui.Line(text);
            else Ui.Box(text, Native.MbIconInfo);
        }
    }

    /// <summary>
    /// 输出分三路：有控制台就写控制台（WriteConsoleW，Unicode，不改控制台代码页）；
    /// 标准输出被重定向就写管道；都没有（从资源管理器右键启动）就只用消息框。
    /// </summary>
    internal static class Ui
    {
        private static IntPtr _console = IntPtr.Zero;
        private static TextWriter _writer;

        public static bool IsConsole { get; private set; }

        public static void Init()
        {
            IntPtr handle = Native.GetStdHandle(Native.StdOutputHandle);
            if (IsUsable(handle))
            {
                if (Native.GetFileType(handle) == Native.FileTypeChar)
                {
                    _console = handle;
                    IsConsole = true;
                    return;
                }

                _writer = Console.Out;
                IsConsole = true;
                return;
            }

            if (!Native.AttachConsole(Native.AttachParentProcess)) return;

            IntPtr console = Native.CreateFileW("CONOUT$", Native.GenericWrite, Native.ShareReadWrite,
                IntPtr.Zero, Native.OpenExisting, 0, IntPtr.Zero);
            if (!IsUsable(console) || Native.GetFileType(console) != Native.FileTypeChar) return;

            _console = console;
            IsConsole = true;
        }

        public static void Line(string text)
        {
            if (!IsConsole) return;

            if (_writer != null)
            {
                _writer.WriteLine(text);
                return;
            }

            string line = text.Replace("\r\n", "\n").Replace("\n", "\r\n") + "\r\n";
            int written;
            Native.WriteConsoleW(_console, line, line.Length, out written, IntPtr.Zero);
        }

        public static void Box(string text, uint flags)
        {
            Native.MessageBoxW(IntPtr.Zero, text, "强制删除", flags);
        }

        private static bool IsUsable(IntPtr handle)
        {
            return handle != IntPtr.Zero && handle.ToInt64() != -1;
        }
    }

    internal static class PathUtil
    {
        /// <summary>
        /// 转成 \\?\ 扩展形式，绕开 MAX_PATH。已经是绝对路径时不做规范化 ——
        /// .NET 的 Path.GetFullPath 在长路径上可能直接抛异常。
        /// </summary>
        public static string Normalize(string input, out string error)
        {
            error = null;
            try
            {
                string full = input.Replace('/', '\\');
                if (!IsAbsolute(full) || HasDotSegments(full)) full = Path.GetFullPath(full);

                if (full.StartsWith(@"\\?\")) return full;
                if (full.StartsWith(@"\\")) return @"\\?\UNC\" + full.Substring(2);
                return @"\\?\" + full;
            }
            catch (Exception e)
            {
                error = e.Message;
                return null;
            }
        }

        /// <summary>去掉 \\?\ 前缀，用于显示和路径比较。</summary>
        public static string Display(string path)
        {
            if (path.StartsWith(@"\\?\UNC\")) return @"\\" + path.Substring(8);
            if (path.StartsWith(@"\\?\")) return path.Substring(4);
            return path;
        }

        private static bool IsAbsolute(string path)
        {
            if (path.StartsWith(@"\\")) return true;
            return path.Length >= 3 && path[1] == ':' && path[2] == '\\';
        }

        private static bool HasDotSegments(string path)
        {
            return path.Contains(@"\.\") || path.Contains(@"\..\") ||
                   path.EndsWith(@"\.") || path.EndsWith(@"\..");
        }
    }
}
