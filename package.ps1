# Maintainer script: fills lib\ with Roslyn, test-compiles for every Revit 2022+ on this PC and writes dist\RevitMcpBridge.zip
# (the file to attach to a GitHub release). ASCII only (PowerShell 5.1).
#   -RoslynDir  folder with Microsoft.CodeAnalysis(.CSharp).dll and its .NET Framework dependencies
#               (default: pyRevit's netfx folder, which ships them; any folder with the same dlls works).
param([string]$RoslynDir = "$env:APPDATA\pyRevit-Master\bin\netfx")
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$roslynDlls = "Microsoft.CodeAnalysis", "Microsoft.CodeAnalysis.CSharp", "System.Collections.Immutable", "System.Reflection.Metadata",
              "System.Memory", "System.Runtime.CompilerServices.Unsafe", "System.Numerics.Vectors", "System.Threading.Tasks.Extensions",
              "System.Text.Encoding.CodePages", "System.Buffers"
New-Item -ItemType Directory -Force "$root\lib" | Out-Null
foreach ($dllName in $roslynDlls) {
    # pyRevit keeps System.Buffers under engines\IPY342
    $source = @("$RoslynDir\$dllName.dll", "$RoslynDir\engines\IPY342\$dllName.dll") | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $source) { throw "$dllName.dll not found in $RoslynDir" }
    Copy-Item $source "$root\lib" -Force
}
# .ps1 / .bat / .addin must stay ASCII (PowerShell 5.1 reads files without BOM as ANSI)
foreach ($scriptFile in Get-ChildItem $root -File -Recurse -Include *.ps1, *.bat, *.addin | Where-Object { $_.FullName -notlike "$root\dist\*" }) {
    if ([IO.File]::ReadAllBytes($scriptFile.FullName) | Where-Object { $_ -gt 127 } | Select-Object -First 1) { throw "Non-ASCII characters in $($scriptFile.Name)" }
}
& "$root\Install.ps1" -TestOnly
if ($LASTEXITCODE -ne 0) { throw "Test compile failed for at least one Revit version (see above)." }
$dist = "$root\dist"
New-Item -ItemType Directory -Force $dist | Out-Null
$zip = "$dist\RevitMcpBridge.zip"
if (Test-Path $zip) { Remove-Item $zip }
$packageItems = "Install.ps1", "Install.bat", "Uninstall.bat", "RevitMcpBridge.addin", "README.md", "LICENSE", "THIRD-PARTY-NOTICES.txt", "src", "lib", "ui", "client" |
                ForEach-Object { "$root\$_" }
Compress-Archive -Path $packageItems -DestinationPath $zip
"Zip: $zip  ($([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB)"
