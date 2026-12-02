# Calls the Revit MCP Bridge of one running Revit (2022+), picking the Revit for you.
# Every Revit with the add-in takes its own port (5248-5257, the first Revit opened keeps 5248) and lists itself in
# %LOCALAPPDATA%\revit_mcp_bridge\instances\<pid>.json. This script picks the Revit, then calls mcp_send.ps1 on its port.
# Examples:
#   .\revit_send.ps1 -List                                              (running Revit: port, version, open models)
#   .\revit_send.ps1 -Tool revit_read -Code 'Print(Doc.Title);'          (only one Revit running: that one)
#   .\revit_send.ps1 -Revit "Tower" -Tool revit_read -File script.cs    (the Revit that has a model whose name contains "Tower")
#   .\revit_send.ps1 -Revit "Tower" -Version 2023 ...  |  -Port 5249 ...
#   revit_write is a dry run; add -Execute to apply (only after reviewing the dry run)
# Several Revit running and no unique match: prints the list and exits 1 (never guesses).
param(
    [string]$Tool = "revit_read",
    [string]$Code,
    [string]$File,
    [string]$ArgsJson,
    [switch]$Execute,
    [string]$Revit,
    [string]$Version,
    [int]$Port,
    [switch]$List
)
. "$PSScriptRoot\revit_instances.ps1"
$instances = Get-RevitInstances "$env:LOCALAPPDATA\revit_mcp_bridge\instances"

if ($List) {
    if (@($instances).Count -eq 0) { "No running Revit with the MCP bridge." }
    else { Format-RevitInstances $instances }
    exit 0
}

if (-not $Port) {
    try { $Port = [int](Select-RevitInstance $instances -ModelName $Revit -Version $Version).port }
    catch { $_.Exception.Message; exit 1 }
}

# only the parameters the caller gave go on to mcp_send.ps1 (its own defaults stay)
$forwardedParams = @{ Port = $Port; Tool = $Tool }
foreach ($paramName in "Code", "File", "ArgsJson", "Execute") {
    if ($PSBoundParameters.ContainsKey($paramName)) { $forwardedParams[$paramName] = $PSBoundParameters[$paramName] }
}
& "$PSScriptRoot\mcp_send.ps1" @forwardedParams
exit $LASTEXITCODE
