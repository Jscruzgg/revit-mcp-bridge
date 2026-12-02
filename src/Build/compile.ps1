# Compile step of Install.ps1. ASCII only (PowerShell 5.1 reads files without BOM as ANSI).
# Revit 2022-2024 (.NET Framework 4.8): the csc of the .NET Framework that Windows has (C# 5).
# Revit 2025+ (.NET 8/10, read from <Revit>\RevitAPI.runtimeconfig.json): BridgeCompile.exe (Roslyn from lib\), references =
#   the installed .NET runtime of that version (Microsoft.NETCore.App + Microsoft.WindowsDesktop.App, both come with Revit).
# Revit 2026+: /define:REVIT2026_OR_GREATER.
# Usage: . "<src>\Build\compile.ps1"; Compile-Bridge -Year 2026 -Revit <dir> -Lib <Roslyn dir> -Out <dll> -Sources <files>
$script:bridgeFw = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$script:bridgeBuildDir = $PSScriptRoot
$script:bridgeCompiler = $null

<#
.SYNOPSIS
.NET major version a Revit runs on.
.PARAMETER RevitDir
Revit install folder (the one with RevitAPI.dll).
.OUTPUTS
8, 10, ... ; 0 = .NET Framework (no RevitAPI.runtimeconfig.json before Revit 2025). Throws on an unknown target framework.
#>
function Get-BridgeNetMajor([string]$RevitDir) {
    $runtimeConfig = "$RevitDir\RevitAPI.runtimeconfig.json"
    if (-not (Test-Path $runtimeConfig)) { return 0 }
    $targetFramework = (Get-Content $runtimeConfig -Raw | ConvertFrom-Json).runtimeOptions.tfm
    if ($targetFramework -match '^net(?<major>\d+)\.') { return [int]$Matches.major }
    throw "Unknown target framework '$targetFramework' in $runtimeConfig"
}

<#
.SYNOPSIS
Managed dlls of the newest installed .NET runtime of one major version (NETCore + WindowsDesktop).
.PARAMETER Major
.NET major version (8, 10, ...).
.OUTPUTS
Full paths of the reference dlls. Throws when that runtime is not installed.
#>
function Get-BridgeNetRefs([int]$Major) {
    $sharedRoot = "$env:ProgramFiles\dotnet\shared"
    $references = @()
    foreach ($runtimeName in "Microsoft.NETCore.App", "Microsoft.WindowsDesktop.App") {
        $runtimeDir = Get-ChildItem "$sharedRoot\$runtimeName" -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -match "^$Major\.\d+\.\d+$" } |
                      Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
        if (-not $runtimeDir) { throw ".NET $Major ($runtimeName) is not installed in $sharedRoot (Revit installs it)" }
        $references += Get-ChildItem "$($runtimeDir.FullName)\*.dll" | Where-Object { try { [void][Reflection.AssemblyName]::GetAssemblyName($_.FullName); $true } catch { $false } } | ForEach-Object FullName
    }
    return $references
}

<#
.SYNOPSIS
Builds BridgeCompile.exe once per run in %TEMP% with the .NET Framework csc.
.PARAMETER Lib
Folder with the Roslyn dlls.
.OUTPUTS
Path of BridgeCompile.exe. Throws when the build fails.
#>
function Get-BridgeCompiler([string]$Lib) {
    if ($script:bridgeCompiler) { return $script:bridgeCompiler }
    $fw = $script:bridgeFw
    $compilerDir = Join-Path $env:TEMP ("RevitMcpBridgeCompile\" + [guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force $compilerDir | Out-Null
    $exe = "$compilerDir\BridgeCompile.exe"
    $log = & "$fw\csc.exe" /nologo /codepage:65001 /optimize+ "/out:$exe" "/r:$Lib\Microsoft.CodeAnalysis.dll" "/r:$Lib\Microsoft.CodeAnalysis.CSharp.dll" `
             "/r:$Lib\System.Collections.Immutable.dll" "/r:$fw\System.Runtime.dll" "/r:$fw\netstandard.dll" "$script:bridgeBuildDir\BridgeCompile.cs"
    if ($LASTEXITCODE -ne 0) { $log | Write-Host; throw "BridgeCompile build failed" }
    $script:bridgeCompiler = $exe
    return $exe
}

<#
.SYNOPSIS
Compiles the add-in dll for one Revit version.
.PARAMETER Year
Revit version (2022, 2023, ...).
.PARAMETER Revit
Revit install folder.
.PARAMETER Lib
Folder with the Roslyn dlls (referenced by the add-in).
.PARAMETER Out
Output dll path.
.PARAMETER Sources
The .cs files to compile.
.OUTPUTS
Nothing. Throws with the compiler messages when the build fails.
#>
function Compile-Bridge([int]$Year, [string]$Revit, [string]$Lib, [string]$Out, [string[]]$Sources) {
    $fw = $script:bridgeFw
    $major = Get-BridgeNetMajor $Revit
    if ($major -eq 0) {
        $references = "$Revit\RevitAPI.dll", "$Revit\RevitAPIUI.dll", "$Lib\Microsoft.CodeAnalysis.dll", "$Lib\Microsoft.CodeAnalysis.CSharp.dll",
                      "$Lib\System.Collections.Immutable.dll", "$Lib\System.Reflection.Metadata.dll", "$fw\System.Runtime.dll", "$fw\netstandard.dll",
                      "$fw\System.Windows.Forms.dll", "$fw\System.Drawing.dll", "$fw\WPF\PresentationCore.dll", "$fw\WPF\WindowsBase.dll", "$fw\System.Xaml.dll"
        $log = & "$fw\csc.exe" /nologo /codepage:65001 /target:library /optimize+ /nowarn:1701,1702,618 "/out:$Out" ($references | ForEach-Object { "/r:$_" }) $Sources
        if ($LASTEXITCODE -ne 0) { $log | Write-Host; throw "Compile failed (Revit $Year)" }
        return
    }
    $references = @("$Revit\RevitAPI.dll", "$Revit\RevitAPIUI.dll") + (Get-BridgeNetRefs $major) + @("$Lib\Microsoft.CodeAnalysis.dll", "$Lib\Microsoft.CodeAnalysis.CSharp.dll")
    $defines = if ($Year -ge 2026) { "REVIT2026_OR_GREATER" } else { "-" }
    $exe = Get-BridgeCompiler $Lib
    $listsDir = Join-Path $env:TEMP ("RevitMcpBridgeCompile\" + [guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force $listsDir | Out-Null
    $references | Set-Content -Encoding UTF8 "$listsDir\refs.txt"
    $Sources | Set-Content -Encoding UTF8 "$listsDir\sources.txt"
    $log = & $exe $Lib $Out "$listsDir\refs.txt" "$listsDir\sources.txt" $defines 0
    $exitCode = $LASTEXITCODE
    Remove-Item -Recurse -Force $listsDir -ErrorAction SilentlyContinue
    if ($exitCode -ne 0) { $log | Write-Host; throw "Compile failed (Revit $Year, .NET $major)" }
}
