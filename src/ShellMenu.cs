using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace ForceDelete
{
    /// <summary>
    /// 安装 / 卸载。全部写在 HKCU 下：当前用户生效，安装和卸载都不需要管理员权限。
    ///   - 右键菜单：HKCU\Software\Classes\{*|Directory}\shell\ForceDelete
    ///   - 卸载入口：HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\ForceDelete
    /// 菜单是传统注册表项，在 Windows 11 上位于「显示更多选项」(Shift+F10) 里。
    /// </summary>
    internal static class ShellMenu
    {
        private const string Verb = "ForceDelete";
        private const string Caption = "强制删除";
        private const string Version = "1.0.0";
        private const string UninstallKey = "Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\ForceDelete";

        /// <summary>内嵌在 exe 里的图标资源名（build.ps1 用 /resource 嵌入）。</summary>
        private const string IconResourceName = "ForceDelete.icon.ico";

        private static readonly string[] Scopes = { "*", "Directory" };

        private static string CurrentExe { get { return Assembly.GetExecutingAssembly().Location; } }

        private static string InstallDirectory
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs", "ForceDelete");
            }
        }

        private static string InstalledExe { get { return Path.Combine(InstallDirectory, "ForceDelete.exe"); } }

        public static bool IsInstalled()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey("Software\\Classes\\*\\shell\\" + Verb))
                return key != null;
        }

        public static int Install()
        {
            try
            {
                string target = InstalledExe;
                if (!string.Equals(CurrentExe, target, StringComparison.OrdinalIgnoreCase))
                {
                    Directory.CreateDirectory(InstallDirectory);
                    File.Copy(CurrentExe, target, true);
                }

                string icon = WriteIconFile();

                foreach (string scope in Scopes)
                {
                    using (RegistryKey key = Registry.CurrentUser.CreateSubKey(
                        "Software\\Classes\\" + scope + "\\shell\\" + Verb))
                    {
                        key.SetValue("MUIVerb", Caption);
                        key.SetValue("Icon", icon);
                        using (RegistryKey command = key.CreateSubKey("command"))
                            command.SetValue(null, "\"" + target + "\" \"%1\"");
                    }
                }

                WriteUninstallEntry(target);

                string message =
                    "安装完成。\n\n" +
                    "在文件或文件夹上点右键 →「强制删除」，可以直接删掉被其他程序占用的文件。\n" +
                    "Windows 11 上它位于「显示更多选项」（Shift+F10）里。\n\n" +
                    "卸载：再次双击本程序并选择卸载，或到「设置 → 应用 → 已安装的应用」里卸载。\n\n" +
                    "程序位置：" + target;

                if (Ui.IsConsole) Ui.Line(message);
                else Ui.Box(message, Native.MbIconInfo);
                return 0;
            }
            catch (Exception e)
            {
                return Fail("安装失败：", e);
            }
        }

        public static int Uninstall()
        {
            try
            {
                foreach (string scope in Scopes)
                    TryDeleteKey("Software\\Classes\\" + scope + "\\shell\\" + Verb);
                TryDeleteKey(UninstallKey);

                string leftover = "";
                bool selfDelete = false;
                string installed = InstalledExe;

                if (File.Exists(installed))
                {
                    if (string.Equals(installed, CurrentExe, StringComparison.OrdinalIgnoreCase))
                    {
                        // 正在运行的就是安装副本（从「设置 → 应用」卸载时会这样）：自己删不掉自己
                        selfDelete = true;
                    }
                    else
                    {
                        try
                        {
                            File.Delete(installed);
                            DeleteIconFiles();
                            Directory.Delete(InstallDirectory);
                        }
                        catch
                        {
                            leftover = "\n\n程序文件没能删掉，请手动删除目录：" + InstallDirectory;
                        }
                    }
                }

                string message = "右键菜单已卸载" + leftover;
                if (Ui.IsConsole) Ui.Line(message);
                else Ui.Box(message, Native.MbIconInfo);

                // 提示框关掉之后再安排自删，这样进程能立刻退出，文件才释放得掉
                if (selfDelete) ScheduleSelfDelete();
                return 0;
            }
            catch (Exception e)
            {
                return Fail("卸载失败：", e);
            }
        }

        /// <summary>
        /// 把内嵌的图标写成安装目录里的一个独立 .ico，菜单的 Icon 指向它。
        /// 文件名带内容哈希：资源管理器按路径缓存图标，图标换了就得换路径，否则菜单里还是旧的。
        /// </summary>
        private static string WriteIconFile()
        {
            byte[] bytes = ReadIconResource();
            var name = new StringBuilder("icon-");
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                for (int i = 0; i < 4; i++) name.Append(hash[i].ToString("x2"));
            }
            name.Append(".ico");

            string path = Path.Combine(InstallDirectory, name.ToString());
            foreach (string old in Directory.GetFiles(InstallDirectory, "icon-*.ico"))
            {
                if (string.Equals(old, path, StringComparison.OrdinalIgnoreCase)) continue;
                try { File.Delete(old); } catch { }
            }
            File.WriteAllBytes(path, bytes);
            return path;
        }

        private static byte[] ReadIconResource()
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(IconResourceName))
            {
                if (stream == null)
                    throw new InvalidOperationException("程序里没有内嵌图标资源，请用 build.ps1 重新构建");

                var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                return buffer.ToArray();
            }
        }

        private static void DeleteIconFiles()
        {
            foreach (string file in Directory.GetFiles(InstallDirectory, "icon-*.ico"))
                File.Delete(file);
        }

        private static void WriteUninstallEntry(string target)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                key.SetValue("DisplayName", Caption);
                key.SetValue("DisplayIcon", target);
                key.SetValue("DisplayVersion", Version);
                key.SetValue("InstallLocation", InstallDirectory);
                key.SetValue("UninstallString", "\"" + target + "\" --uninstall");
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        private static void TryDeleteKey(string subKey)
        {
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(subKey, false);
            }
            catch
            {
                // 没有这个键，或者正被占用：不影响卸载结论
            }
        }

        /// <summary>
        /// 自己删自己：exe 正在运行时文件被映像节占着，删不掉。
        /// 交给一个先等两秒的 cmd，等本进程退出后再删文件和目录。
        /// </summary>
        private static void ScheduleSelfDelete()
        {
            try
            {
                string command = "/c ping 127.0.0.1 -n 3 >nul & del /f /q \"" + InstalledExe +
                                 "\" & del /f /q \"" + Path.Combine(InstallDirectory, "icon-*.ico") +
                                 "\" & rmdir /q \"" + InstallDirectory + "\"";
                var startInfo = new ProcessStartInfo("cmd.exe", command);
                startInfo.UseShellExecute = false;
                startInfo.CreateNoWindow = true;
                startInfo.WindowStyle = ProcessWindowStyle.Hidden;
                Process.Start(startInfo);
            }
            catch
            {
                // 删不掉就留着，用户可以手动删
            }
        }

        private static int Fail(string prefix, Exception e)
        {
            string message = prefix + e.Message;
            if (Ui.IsConsole) Ui.Line(message);
            else Ui.Box(message, Native.MbIconError);
            return 1;
        }
    }
}
