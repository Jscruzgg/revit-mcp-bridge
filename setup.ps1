# Maintainer script: builds dist\RevitMcpBridge-Setup.exe, one file to send to someone (ASCII only, PowerShell 5.1).
# It runs package.ps1 (lib\ + test compile + dist\RevitMcpBridge.zip), then compiles setup\Setup.cs with the .NET Framework csc,
# with that zip embedded as the resource "payload.zip" and ui\icons\mcp.png as the exe icon.
#   -RoslynDir  passed on to package.ps1.
param([string]$RoslynDir = "$env:APPDATA\pyRevit-Master\bin\netfx")
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$fw = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
& "$root\package.ps1" -RoslynDir $RoslynDir
$dist = "$root\dist"

# exe icon from the ribbon icon (32 px)
Add-Type -AssemblyName System.Drawing
$iconPath = "$dist\setup.ico"
$sourceImage = New-Object System.Drawing.Bitmap "$root\ui\icons\mcp.png"
$iconBitmap = New-Object System.Drawing.Bitmap $sourceImage, 32, 32
$icon = [System.Drawing.Icon]::FromHandle($iconBitmap.GetHicon())
$iconStream = [IO.File]::Create($iconPath)
try { $icon.Save($iconStream) } finally { $iconStream.Close(); $icon.Dispose(); $iconBitmap.Dispose(); $sourceImage.Dispose() }

$exe = "$dist\RevitMcpBridge-Setup.exe"
try {
    $compilerOutput = & "$fw\csc.exe" /nologo /codepage:65001 /target:winexe /optimize+ "/out:$exe" "/win32icon:$iconPath" "/resource:$dist\RevitMcpBridge.zip,payload.zip" `
        /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll "$root\setup\Setup.cs"
    if ($LASTEXITCODE -ne 0) { $compilerOutput | Write-Host; throw "Setup compile failed." }
}
finally { Remove-Item $iconPath -ErrorAction SilentlyContinue }
"Setup: $exe  ($([math]::Round((Get-Item $exe).Length / 1MB, 1)) MB)"
