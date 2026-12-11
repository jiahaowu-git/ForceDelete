# ForceDelete（强制删除）

![ForceDelete 图标](assets/icon.png)

删掉被其他进程占用的文件或文件夹。Windows 右键菜单里只加一个条目「强制删除」，单个 exe，不需要安装任何运行时。

![标识规范](assets/logo-sheet.png)

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20x64-4B5563.svg)
![Runtime](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4.svg)

机制设计参考 [UnlockKit](https://github.com/MikeKen-Ken/UnlockKit)，代码为独立重写，只保留「右键直接删掉被占用的文件」这一条路径。

## 快速开始

```powershell
.\build.ps1     # 生成 dist\ForceDelete.exe
```

**双击 `dist\ForceDelete.exe` 就是安装**：弹出确认框 →「是」→ 安装完成。装好之后，在文件或文件夹上点右键 →「强制删除」。

已经装过再双击时，会给三个选项：**是** = 重新安装（更新到当前版本），**否** = 卸载，**取消** = 什么都不做。也可以到「设置 → 应用 → 已安装的应用」里卸载。

安装只对当前用户生效，全程不需要管理员权限。

- **Windows 11**：这是传统注册表菜单项，位于「显示更多选项」（Shift+F10）里。要进一级菜单必须用 MSIX 打包的 `IExplorerCommand`，这是 shell 的策略。
- **成功时静默**，什么都不弹；**失败时弹窗**说明卡在哪个环节、为什么。
- **菜单本身没有确认对话框**，点了就删 —— 别手滑。
- 未签名，第一次运行 SmartScreen 会拦一下：「更多信息 → 仍要运行」。

## 它怎么工作

### 删除阶梯

能生效的最轻手段优先，每一级失败才升到下一级：

1. **POSIX 语义删除**。`NtSetInformationFile(FileDispositionInformationEx)` 带上 `POSIX_SEMANTICS | IGNORE_READONLY_ATTRIBUTE`：即使别的句柄还开着，文件名也立刻消失，字节等最后一个句柄关闭时释放。只读属性一并忽略。对方以「共享删除」方式打开时，这一级就够了，不碰任何句柄。
2. **关掉占用它的句柄，再删**。需要管理员权限（`SeDebugPrivilege`）。
3. **`--reboot`**。用户态确实破不了的锁，交给下次开机：`MoveFileEx(MOVEFILE_DELAY_UNTIL_REBOOT)` 写进 `PendingFileRenameOperations`，由 SMSS 在开机阶段执行。需要管理员权限。右键菜单不走这一级，只有命令行加 `--reboot` 才会。`--reboot` 不挑原因：任何没删掉的项目都会被排进开机删除，包括正在运行的 exe —— 路径别指错。

目标是目录时，先一次性关掉整棵子树里的句柄，再自底向上删 —— 被占的几乎总是里面的某个文件，而索引器、同步盘、图标缓存会在毫秒级重新打开它。符号链接和目录联接只删链接本身，不递归进去。

### 句柄是怎么找到的

不靠路径字符串，按对象身份匹配：

1. `NtQuerySystemInformation(SystemExtendedHandleInformation)` 拿全系统句柄表。
2. 把每个文件句柄复制进本进程，`GetFileInformationByHandle` 取 **卷序列号 + 64 位文件 ID** 比对。硬链接、`\\?\` 别名、盘符映射都骗不过它；也不用 `NtQueryObject` 解析对象名（在某些过滤驱动上会死锁）。
3. 目标是目录时，额外用 `GetFinalPathNameByHandleW` 判断句柄路径是否落在目标目录内。
4. **真正关闭前再校验一次**同一个句柄是否还指向目标，然后才用 `DuplicateHandle(DUPLICATE_CLOSE_SOURCE)` 在对方进程里关掉 —— 句柄号可能已被回收复用，盲关会打到别的东西上。

## 命令行

脚本和自动化用得上的接口（双击走的是向导，不经过这里）：

```
ForceDelete.exe <路径> [更多路径...] [--reboot]
ForceDelete.exe --install      安装右键菜单
ForceDelete.exe --uninstall    卸载右键菜单
```

| 退出码 | 含义 |
| --- | --- |
| `0` | 全部删除（或已排到下次开机） |
| `1` | 删除失败 |
| `2` | 参数或路径错误 |

不带参数时：有控制台就只显示用法（不安装，免得脚本误装），没有控制台（双击）才进入安装 / 卸载向导。

它是 WinExe：从 `cmd` 里跑不会等它结束，需要输出时用 `start /wait ForceDelete.exe ...`。

## 安全边界

- 拒绝删除：盘符或共享的根目录、`%SystemRoot%`、`Program Files`、`Program Files (x86)` 以及它们下面的所有内容。
- 拒绝关闭这些进程的句柄：`System`、`smss`、`csrss`、`wininit`、`winlogon`、`services`、`lsass`、`lsaiso`、`MsMpEng` 等，以及任何受 PPL 保护的进程。
- **不结束任何进程**，只关句柄。关句柄有可能让占用它的程序出错（它以写方式打开时会在报告里提醒）。

## 做不到的事

- **内核过滤驱动持有的锁**（杀毒、同步盘、备份代理的 minifilter）：用户态关不掉，只有 `--reboot` 一条路。
- **正在运行的 exe、已加载的 dll**：被映射为映像节，删不掉，工具会如实拒绝。
- **PPL 保护进程**：即使有 `SeDebugPrivilege` 也打不开，工具会说明原因而不是报一个笼统的失败。
- **ACL 缺 DELETE 权限**：这是权限问题不是占用，工具如实报告，不偷偷夺取所有权。
- **占用者权限更高时**：从资源管理器右键启动，本工具是非管理员的。占用它的进程和你同级（同用户、同权限）时，关句柄不需要管理员权限；只有占用者以管理员权限运行或属于其他用户时才需要提权 —— 这时工具会如实说「句柄表读不到」，并弹窗询问是否以管理员身份重试。

## 构建与测试

要求：Windows 10/11 x64、.NET Framework 4.8（系统自带）。编译器优先用 Visual Studio / Build Tools 自带的 Roslyn，找不到就退回系统自带的 C# 5 编译器（源码按 C# 5 语法写），**不需要 .NET SDK**。

```powershell
.\build.ps1            # → dist\ForceDelete.exe
.\tests\smoke.ps1      # 22 项冒烟测试，建议在管理员 PowerShell 下跑
```

冒烟测试会用辅助进程锁住文件，覆盖：普通文件、只读文件、独占占用、无共享删除、有共享删除（应只靠 POSIX 语义）、含被占文件的目录树、目录联接、运行中的 exe（应拒绝）、多路径、系统路径与盘符根保护、菜单项与菜单图标文件、卸载入口的注册和移除、控制台里不带参数只显示用法。

双击向导（确认框 → 安装；已安装时三选一）和「从安装副本卸载时的自删」是人工驱动的流程，不在冒烟测试里。

`build.ps1` 和 `tests\smoke.ps1` 是纯 ASCII：PowerShell 5.1 读取无 BOM 的 `.ps1` 时按 ANSI 解码，中文会变成乱码。

### 图标

图标由 `tools\make-icon.ps1` 用矢量几何绘制（4 倍超采样，透明底），输出 `assets\icon.ico`（16/24/32/48/64/128/256 七个尺寸）和 `assets\icon.png`；构建时通过 `/win32icon` 嵌进 exe，同时用 `/resource` 把同一份 .ico 作为资源内嵌。图案是朱红圆角方块里的白色 F —— 一个被删掉最下面一横的 E，被删的那一横用墨色错位显示（F 就是 E 少一横）。想改颜色或形状，直接改那个脚本再重跑。

安装时程序把内嵌的图标写成安装目录里一个独立的 `icon-<哈希>.ico`，右键菜单的 `Icon` 指向它，而不是直接指向 exe。原因：资源管理器按路径缓存图标，图标换了而路径没变时，菜单里会一直显示旧图标；文件名带内容哈希，图标一改路径就变，不会命中旧缓存。

## 项目结构

```
ForceDelete/
  src/                C# 源码
    Native.cs         P/Invoke、结构体、常量
    Handles.cs        目标身份、句柄扫描与关闭、进程探测
    Deleter.cs        删除阶梯与结果报告
    Safety.cs         路径 / 进程保护名单、提权
    ShellMenu.cs      右键菜单注册、卸载入口、图标文件
    Program.cs        命令行、输出、路径规范化、双击向导
    AssemblyInfo.cs   版本信息
  tests/smoke.ps1     22 项冒烟测试
  tools/make-icon.ps1 图标生成脚本
  assets/             图标与标识规范页
  build.ps1           构建脚本
  dist/               构建产物（已 gitignore）
```

## 参考与许可

机制设计参考 UnlockKit（MIT，© 2026 MikeKen-Ken）。本项目代码为独立重写，采用 MIT 许可，见 [LICENSE](LICENSE)。

UnlockKit 的许可声明：

```
MIT License

Copyright (c) 2026 MikeKen-Ken

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
