# Revit MCP Bridge - portable installer (ASCII only: PowerShell 5.1 reads files without BOM as ANSI).
# Finds the installed Revit versions (2022 or later), compiles the add-in for each one on this PC
# (up to 2024 with the .NET Framework csc that Windows has; from 2025, .NET 8/10, with Roslyn from lib\: see src\Build\compile.ps1)
# and installs it per user (no administrator rights) in
#   %APPDATA%\Autodesk\Revit\Addins\<Year>\RevitMcpBridge\   +   RevitMcpBridge.addin
# Usage: double-click Install.bat. Close Revit first (an open Revit keeps the add-in dll locked: that version is skipped).
#   -Uninstall    removes the add-in from every version.
#   -TestOnly     only compiles into a temp folder (to check the package).
#   -Quiet        no pause at the end.
param([switch]$Uninstall, [switch]$TestOnly, [switch]$Quiet)
$ErrorActionPreference = "Stop"
$here = $PSScriptRoot

<#
.SYNOPSIS
Waits for Enter before the window closes (double-click runs), unless -TestOnly or -Quiet.
.OUTPUTS
Nothing.
#>
function Wait-BeforeClose { if (-not $TestOnly -and -not $Quiet) { Write-Host ""; Read-Host "Press Enter to close" | Out-Null } }

<#
.SYNOPSIS
Whether a file is locked by another process (Revit running with the add-in loaded).
.PARAMETER Path
The file to check.
.OUTPUTS
$true when it exists and cannot be opened exclusively; $false otherwise.
#>
function Test-FileLocked([string]$Path) {
    if (-not (Test-Path $Path)) { return $false }
    try { [IO.File]::Open($Path, "Open", "ReadWrite", "None").Close(); return $false } catch { return $true }
}

if ($Uninstall) {
    # every Revit version that has the add-in, installed or not (Revit may have been removed before the add-in)
    $removeFailed = 0
    $removedOrTried = 0
    foreach ($addinsDir in Get-ChildItem "$env:APPDATA\Autodesk\Revit\Addins" -Directory -ErrorAction SilentlyContinue) {
        $manifest = "$($addinsDir.FullName)\RevitMcpBridge.addin"
        $addinFolder = "$($addinsDir.FullName)\RevitMcpBridge"
        if (-not (Test-Path $manifest) -and -not (Test-Path $addinFolder)) { continue }
        $removedOrTried++
        if (Test-FileLocked "$addinFolder\RevitMcpBridge.dll") { Write-Host "Revit $($addinsDir.Name) : FAILED - Revit is open; close it and run again" -ForegroundColor Red; $removeFailed++; continue }
        Remove-Item $manifest -ErrorAction SilentlyContinue
        if (Test-Path $addinFolder) { Remove-Item -Recurse -Force $addinFolder }
        Write-Host "Revit $($addinsDir.Name) : uninstalled" -ForegroundColor Green
    }
    if ($removedOrTried -eq 0) { Write-Host "Revit MCP Bridge is not installed in any Revit version." }
    Wait-BeforeClose
    if ($removeFailed -gt 0) { exit 1 }
    return
}

# Revit in its default install folder (C:\Program Files\Autodesk\Revit <year>)
$revits = Get-ChildItem "$env:ProgramFiles\Autodesk" -Directory -ErrorAction SilentlyContinue |
          Where-Object { $_.Name -match '^Revit (?<year>\d{4})$' -and [int]$Matches.year -ge 2022 -and (Test-Path "$($_.FullName)\RevitAPI.dll") }
if (-not $revits) { Write-Host "No Revit 2022 or later found in $env:ProgramFiles\Autodesk." -ForegroundColor Red; Wait-BeforeClose; exit 1 }
if (-not (Test-Path "$here\lib\Microsoft.CodeAnalysis.CSharp.dll")) {
    Write-Host "lib\ (Roslyn) is missing. Use the release zip, or run package.ps1 first (see README)." -ForegroundColor Red; Wait-BeforeClose; exit 1
}
. "$here\src\Build\compile.ps1"

Get-ChildItem $here -Recurse -File | Unblock-File      # files downloaded from the internet stay blocked otherwise

$installed = 0
$failed = 0
$testRoot = Join-Path $env:TEMP ("RevitMcpBridge_test\" + [guid]::NewGuid().ToString("N"))   # a new folder per run: an older test dll may be loaded somewhere
foreach ($revitFolder in $revits) {
    $year = [int]$revitFolder.Name.Substring($revitFolder.Name.Length - 4)
    $revitDir = $revitFolder.FullName
    $addinsDir = "$env:APPDATA\Autodesk\Revit\Addins\$year"
    $out = if ($TestOnly) { "$testRoot\$year" } else { "$addinsDir\RevitMcpBridge" }
    try {
        if (Test-FileLocked "$out\RevitMcpBridge.dll") { throw "Revit $year is open; close it and run the installer again" }
        New-Item -ItemType Directory -Force "$out\lib", "$out\ui\icons" | Out-Null
        Copy-Item "$here\lib\*.dll" "$out\lib" -Force
        Copy-Item "$here\ui\icons\*.png" "$out\ui\icons" -Force
        Compile-Bridge -Year $year -Revit $revitDir -Lib "$here\lib" -Out "$out\RevitMcpBridge.dll" -Sources (Get-ChildItem "$here\src\Host" -Recurse -Filter *.cs | Sort-Object FullName | ForEach-Object FullName)
        if (-not $TestOnly) {
            New-Item -ItemType Directory -Force $addinsDir | Out-Null
            Copy-Item "$here\RevitMcpBridge.addin" "$addinsDir\RevitMcpBridge.addin" -Force
        }
        Write-Host "Revit $year : installed in $out" -ForegroundColor Green
        $installed++
    }
    catch { Write-Host "Revit $year : FAILED - $($_.Exception.Message)" -ForegroundColor Red; $failed++ }
}
if ($installed -gt 0 -and -not $TestOnly) {
    Write-Host ""
    Write-Host "Done. Open Revit: tab Claude > MCP > MCP Bridge shows the port (first Revit = http://localhost:5248/mcp)."
    Write-Host "Connect Claude Code:  claude mcp add --transport http revit http://localhost:5248/mcp"
    Write-Host "Log: %LOCALAPPDATA%\revit_mcp_bridge\bridge.log"
}
if ($TestOnly) { Remove-Item -Recurse -Force $testRoot -ErrorAction SilentlyContinue }   # a test dll loaded somewhere stays; the rest goes
Wait-BeforeClose
if ($failed -gt 0) { exit 1 }
