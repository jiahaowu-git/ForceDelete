<#
.SYNOPSIS
    Build ForceDelete.exe (single file, x64, WinExe).

.DESCRIPTION
    Depends only on mscorlib / System from .NET Framework 4.8, which ships with
    Windows 10/11 - no .NET SDK required.

    Compiler: Roslyn from Visual Studio / Build Tools if present, otherwise the
    C# 5 compiler that ships with .NET Framework. The sources are written in
    C# 5 syntax so both work.

    This file is intentionally ASCII-only: PowerShell 5.1 reads .ps1 files
    without a BOM as ANSI, which would corrupt non-ASCII characters.
#>
param(
    [string]$OutDir = (Join-Path $PSScriptRoot 'dist')
)

$ErrorActionPreference = 'Stop'

$frameworkDir = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$references = @(
    (Join-Path $frameworkDir 'mscorlib.dll')
    (Join-Path $frameworkDir 'System.dll')
)

function Find-Csc {
    $roslyn = Get-ChildItem 'C:\Program Files*\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\Roslyn\csc.exe' -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($roslyn) { return $roslyn.FullName }

    $framework = Join-Path $frameworkDir 'csc.exe'
    if (Test-Path $framework) { return $framework }

    throw 'csc.exe not found: install Visual Studio / Build Tools, or .NET Framework 4.x.'
}

$csc = Find-Csc
$sources = Get-ChildItem (Join-Path $PSScriptRoot 'src') -Filter '*.cs' | Sort-Object Name | ForEach-Object { $_.FullName }
if (-not $sources) { throw 'No source files found in src/.' }

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$exe = Join-Path $OutDir 'ForceDelete.exe'

# The app icon also feeds the context-menu entry: the installer writes the
# embedded icon next to the exe and points the menu's Icon value at that file.
# Regenerate the icon with tools\make-icon.ps1.
$icon = Join-Path $PSScriptRoot 'assets\icon.ico'
$iconArguments = @()
if (Test-Path $icon) {
    $iconArguments = @("/win32icon:$icon", "/resource:$icon,ForceDelete.icon.ico")
}

Write-Host "Compiler: $csc"
& $csc /nologo /nostdlib+ /target:winexe /platform:x64 /optimize+ /codepage:65001 /utf8output `
    "/r:$($references[0])" "/r:$($references[1])" "/out:$exe" $iconArguments $sources
if ($LASTEXITCODE -ne 0) { throw "Compilation failed (exit code $LASTEXITCODE)." }

Write-Host "Built: $exe"
