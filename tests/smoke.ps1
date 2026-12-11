<#
.SYNOPSIS
    Smoke tests for ForceDelete.exe.

.DESCRIPTION
    Builds a scratch directory under .smoke\, locks files with a helper
    process, and checks what the tool actually does. ASCII-only on purpose:
    PowerShell 5.1 reads .ps1 files without a BOM as ANSI.

    Run from an elevated PowerShell if you want the handle-closing tests to
    pass (closing another process's handle needs SeDebugPrivilege).
#>
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\dist\ForceDelete.exe')
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path $Exe)) { throw "Not built: $Exe" }

$root = Join-Path $PSScriptRoot '..\.smoke'
if (Test-Path $root) { Remove-Item $root -Recurse -Force }
New-Item -ItemType Directory -Path $root | Out-Null

$holderScript = Join-Path $root 'holder.ps1'
@'
param([string]$Path, [string]$Share)
$handle = [System.IO.File]::Open($Path, 'Open', 'ReadWrite', $Share)
try { Start-Sleep -Seconds 300 } finally { $handle.Dispose() }
'@ | Set-Content -Path $holderScript -Encoding ASCII

$holders = New-Object System.Collections.ArrayList
$script:pass = 0
$script:fail = 0

# The tool prints Chinese; this file must stay ASCII-only (see header), so the
# patterns we match on are built from code points.
$refused = [string]::Join('', [char[]]@(0x62D2, 0x7EDD))   # "refuse"
$closed = [string]::Join('', [char[]]@(0x5173, 0x95ED))    # "closed"

function Start-Holder([string]$Path, [string]$Share) {
    $arguments = @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', ('"{0}"' -f $holderScript),
        '-Path', ('"{0}"' -f $Path), '-Share', $Share
    )
    $process = Start-Process powershell.exe -PassThru -WindowStyle Hidden -ArgumentList $arguments
    [void]$holders.Add($process)
    Start-Sleep -Milliseconds 1200
    return $process
}

function Read-Text([string]$File) {
    $bytes = [System.IO.File]::ReadAllBytes($File)
    $utf8 = New-Object System.Text.UTF8Encoding($false, $true)
    try { return $utf8.GetString($bytes) } catch { return [System.Text.Encoding]::Default.GetString($bytes) }
}

function Invoke-Tool([string[]]$Arguments) {
    $outFile = Join-Path $root ('out-' + [Guid]::NewGuid().ToString('N') + '.txt')
    $quoted = $Arguments | ForEach-Object { if ($_ -match '[\s"]') { '"' + $_ + '"' } else { $_ } }
    $process = Start-Process -FilePath $Exe -ArgumentList $quoted -Wait -PassThru -NoNewWindow -RedirectStandardOutput $outFile
    $text = Read-Text $outFile
    Remove-Item $outFile -Force
    return New-Object psobject -Property @{ Code = $process.ExitCode; Text = $text }
}

function Check([string]$Name, [bool]$Condition, [string]$Detail) {
    if ($Condition) {
        $script:pass++
        Write-Host ("PASS  " + $Name)
    } else {
        $script:fail++
        Write-Host ("FAIL  " + $Name)
        if ($Detail) { Write-Host ("      " + $Detail.Trim()) }
    }
}

function New-File([string]$Name, [string]$Content = 'x') {
    $path = Join-Path $root $Name
    Set-Content -Path $path -Value $Content -Encoding ASCII
    return $path
}

Write-Host "Tool: $Exe"
Write-Host ""

# 1. plain file
$f = New-File 'plain.txt'
$r = Invoke-Tool @($f)
Check 'plain file is deleted' ($r.Code -eq 0 -and -not (Test-Path $f)) $r.Text

# 2. read-only file
$f = New-File 'readonly.txt'
Set-ItemProperty -Path $f -Name IsReadOnly -Value $true
$r = Invoke-Tool @($f)
Check 'read-only file is deleted' ($r.Code -eq 0 -and -not (Test-Path $f)) $r.Text

# 3. exclusive lock (FileShare.None) - needs handle closing
$f = New-File 'exclusive.txt'
$h = Start-Holder $f 'None'
$r = Invoke-Tool @($f)
$alive = -not $h.HasExited
Check 'exclusive lock: file deleted' ($r.Code -eq 0 -and -not (Test-Path $f)) $r.Text
Check 'exclusive lock: holder process survived' $alive $r.Text

# 4. lock without FILE_SHARE_DELETE - needs handle closing
$f = New-File 'noshare-delete.txt'
$h = Start-Holder $f 'ReadWrite'
$r = Invoke-Tool @($f)
Check 'no share-delete: file deleted' ($r.Code -eq 0 -and -not (Test-Path $f)) $r.Text

# 5. lock with FILE_SHARE_DELETE - POSIX delete alone must be enough
$f = New-File 'shared.txt'
$h = Start-Holder $f 'ReadWrite,Delete'
$r = Invoke-Tool @($f)
Check 'share-delete: file unlinked without closing handles' `
    ($r.Code -eq 0 -and -not (Test-Path $f) -and $r.Text -notmatch $closed) $r.Text

# 6. directory tree with a locked file inside
$tree = Join-Path $root 'tree'
New-Item -ItemType Directory -Path $tree | Out-Null
New-Item -ItemType Directory -Path (Join-Path $tree 'sub') | Out-Null
Set-Content -Path (Join-Path $tree 'free.txt') -Value 'y' -Encoding ASCII
Set-Content -Path (Join-Path $tree 'sub\nested.txt') -Value 'z' -Encoding ASCII
$locked = Join-Path $tree 'locked.txt'
Set-Content -Path $locked -Value 'x' -Encoding ASCII
$h = Start-Holder $locked 'None'
$r = Invoke-Tool @($tree)
Check 'tree with a locked file is deleted' ($r.Code -eq 0 -and -not (Test-Path $tree)) $r.Text

# 7. junction inside the tree: the link goes, the target stays
$outside = Join-Path $root 'outside'
New-Item -ItemType Directory -Path $outside | Out-Null
Set-Content -Path (Join-Path $outside 'keep.txt') -Value 'k' -Encoding ASCII
$tree2 = Join-Path $root 'tree2'
New-Item -ItemType Directory -Path $tree2 | Out-Null
New-Item -ItemType Junction -Path (Join-Path $tree2 'link') -Target $outside | Out-Null
$r = Invoke-Tool @($tree2)
Check 'junction: link removed, target kept' `
    ($r.Code -eq 0 -and -not (Test-Path $tree2) -and (Test-Path (Join-Path $outside 'keep.txt'))) $r.Text

# 8. running exe - mapped image, must be refused honestly
$running = Join-Path $root 'running.exe'
Copy-Item (Join-Path $env:WINDIR 'System32\cmd.exe') $running
$proc = Start-Process $running -PassThru -WindowStyle Hidden -ArgumentList '/k'
Start-Sleep -Milliseconds 1000
$r = Invoke-Tool @($running)
Check 'running exe is refused (exit 1) and left alone' ($r.Code -eq 1 -and (Test-Path $running)) $r.Text
Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue

# 9. several paths in one call
$a = New-File 'multi-a.txt'
$b = New-File 'multi-b.txt'
$r = Invoke-Tool @($a, $b)
Check 'multiple paths in one call' ($r.Code -eq 0 -and -not (Test-Path $a) -and -not (Test-Path $b)) $r.Text

# 10. guards
$r = Invoke-Tool @('C:\Windows')
Check 'system directory is refused' ($r.Code -eq 1 -and $r.Text -match $refused) $r.Text
$r = Invoke-Tool @('C:\')
Check 'drive root is refused' ($r.Code -eq 1 -and $r.Text -match $refused) $r.Text
$r = Invoke-Tool @((Join-Path $root 'does-not-exist.txt'))
Check 'missing path exits with code 2' ($r.Code -eq 2) $r.Text
$r = Invoke-Tool @('--no-such-flag')
Check 'unknown flag exits with code 2' ($r.Code -eq 2) $r.Text

# 11. context menu registration
# The key name contains a literal '*'. PowerShell's registry provider treats it
# as a wildcard and enumerates every key under HKCU\Classes, so use the .NET API.
function Test-MenuKey([string]$SubKey) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($SubKey)
    if ($null -eq $key) { return $false }
    $key.Close()
    return $true
}

function Get-MenuCommand {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Classes\*\shell\ForceDelete\command')
    if ($null -eq $key) { return '' }
    try { return [string]$key.GetValue('') } finally { $key.Close() }
}

$keyFile = 'Software\Classes\*\shell\ForceDelete'
$keyDir = 'Software\Classes\Directory\shell\ForceDelete'
$keyUninstall = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\ForceDelete'

function Get-Value([string]$SubKey, [string]$Name) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($SubKey)
    if ($null -eq $key) { return '' }
    try { return [string]$key.GetValue($Name) } finally { $key.Close() }
}

$r = Invoke-Tool @('--install')
$command = Get-MenuCommand
$iconValue = Get-Value $keyFile 'Icon'
Check 'install writes the file and directory menu keys' `
    ((Test-MenuKey $keyFile) -and (Test-MenuKey $keyDir)) $r.Text
Check 'menu command is "exe" "%1"' ($command -match '^".*ForceDelete\.exe" "%1"$') $command
Check 'menu icon is a hash-named .ico next to the installed exe' `
    (($iconValue -match '\\icon-[0-9a-f]{8}\.ico$') -and (Test-Path $iconValue)) $iconValue
Check 'install writes the uninstall entry (Settings > Apps)' `
    ((Get-Value $keyUninstall 'DisplayName') -and
     (Get-Value $keyUninstall 'UninstallString') -match 'ForceDelete\.exe" --uninstall') `
    (Get-Value $keyUninstall 'UninstallString')

$r = Invoke-Tool @('--uninstall')
Check 'uninstall removes both menu keys' `
    (-not (Test-MenuKey $keyFile) -and -not (Test-MenuKey $keyDir)) $r.Text
Check 'uninstall removes the uninstall entry' (-not (Test-MenuKey $keyUninstall)) $r.Text
Check 'uninstall removes the icon file and the install directory' `
    ((-not (Test-Path $iconValue)) -and (-not (Test-Path (Split-Path $iconValue -Parent)))) $iconValue

# 12. no arguments inside a console still prints usage instead of installing
$noArgsOut = Join-Path $root 'noargs.txt'
$noArgs = Start-Process -FilePath $Exe -Wait -PassThru -NoNewWindow -RedirectStandardOutput $noArgsOut
Check 'no arguments in a console prints usage (exit 2)' ($noArgs.ExitCode -eq 2) (Read-Text $noArgsOut)

foreach ($h in $holders) {
    if (-not $h.HasExited) { Stop-Process -Id $h.Id -Force -ErrorAction SilentlyContinue }
}
Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue

Write-Host ''
Write-Host ("{0} passed, {1} failed" -f $script:pass, $script:fail)
if ($script:fail -gt 0) { exit 1 }
