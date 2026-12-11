# AGENTS.md

ForceDelete is a single-file Windows utility (C# / .NET Framework 4.8) that force-deletes files and folders held open by other processes. It installs one right-click entry, "强制删除", for the current user.

## Setup commands

There is no dependency install step: the tool references only `mscorlib` and `System` from .NET Framework 4.8, which ships with Windows 10/11. No .NET SDK is required.

- Build: `.\build.ps1` → `dist\ForceDelete.exe`. Uses Roslyn `csc` from Visual Studio / Build Tools, falling back to the C# 5 compiler in `C:\Windows\Microsoft.NET\Framework64\v4.0.30319`.
- Test: `.\tests\smoke.ps1` (22 checks). Run it from an elevated PowerShell: closing another process's handle needs `SeDebugPrivilege`.
- Icon: `.\tools\make-icon.ps1` → `assets\icon.ico`, `assets\icon.png`, `assets\icon-preview.png`.
- Run: `.\dist\ForceDelete.exe <path>` in a console, or double-click for the install / reinstall / uninstall wizard.

## Project layout

- `src/Native.cs` — P/Invoke (ntdll, kernel32, advapi32, user32), structs, constants.
- `src/Handles.cs` — target identity (volume serial + file id), system handle scan, handle closing, process probe.
- `src/Deleter.cs` — the delete ladder (POSIX delete → close handles → reboot delete) and the result report.
- `src/Safety.cs` — path and process guards, `SeDebugPrivilege`.
- `src/ShellMenu.cs` — HKCU context-menu registration, uninstall entry, embedded icon file.
- `src/Program.cs` — CLI, output (console or message box), path normalisation, double-click wizard.
- `src/AssemblyInfo.cs` — version attributes.
- `tests/smoke.ps1` — end-to-end tests with a helper process that locks files.
- `tools/make-icon.ps1` — draws the icon from vector geometry.
- `assets/` — generated icon files and the logo sheet screenshot.
- `dist/` — build output, git-ignored.

## Code style

- C# 5 syntax only (no string interpolation, `out var`, `?.`, expression-bodied members), so the Framework compiler can build the sources.
- `internal` types, one static class per concern, no LINQ, nothing beyond `mscorlib` + `System`.
- User-facing strings are Chinese and live in `Program.cs` and `ShellMenu.cs`. Comments explain why, not what.
- PowerShell scripts are ASCII-only: PowerShell 5.1 reads `.ps1` files without a BOM as ANSI and would corrupt non-ASCII characters.

## Testing instructions

- `.\tests\smoke.ps1` must print `22 passed, 0 failed` before pushing.
- The suite installs and uninstalls the context menu under HKCU and removes its scratch directory; it leaves no registry keys behind.
- The double-click wizard and the self-delete on uninstall are manual flows and are not covered by the suite.
- After changing the icon, run `tools\make-icon.ps1` and rebuild: the icon is embedded twice (`/win32icon` and `/resource`).

## PR & commit conventions

- Branch from `main`; conventional commits (`feat:` / `fix:` / `docs:` / `refactor:`).
- Keep `README.md` (Chinese) in sync when behaviour, commands or limits change.

## Security

- This tool closes handles inside other processes and deletes files irreversibly. Do not weaken `Safety.cs`: the denied-process list and the protected-path checks are deliberate.
- Writes go to HKCU only. HKLM is touched only by `--reboot` (`PendingFileRenameOperations`).
- Never commit secrets. `dist/`, `.smoke/` and `.e2e/` are git-ignored.
