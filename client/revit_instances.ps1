# Running Revit with the MCP bridge (dot-sourced by revit_send.ps1).
# Each bridge writes %LOCALAPPDATA%\revit_mcp_bridge\instances\<pid>.json = { port, pid, revit, docs }.

<#
.SYNOPSIS
Reads the instance files of the Revit that are running the MCP bridge.
.PARAMETER InstancesDir
Folder with the <pid>.json files.
.PARAMETER ProcessNames
Process names accepted as alive (default Revit). A file whose pid is not running under one of these names
(left by a crashed Revit, or a pid reused by another program) is skipped.
.OUTPUTS
Array (possibly empty) of objects { port, pid, revit, docs }, sorted by port.
#>
function Get-RevitInstances([string]$InstancesDir, [string[]]$ProcessNames = @("Revit")) {
    $instances = @()
    if (-not (Test-Path $InstancesDir)) { return ,$instances }
    foreach ($instanceFile in Get-ChildItem $InstancesDir -Filter *.json) {
        try { $instance = [IO.File]::ReadAllText($instanceFile.FullName) | ConvertFrom-Json } catch { continue }
        $process = Get-Process -Id ([int]$instance.pid) -ErrorAction SilentlyContinue
        if (-not $process -or $ProcessNames -notcontains $process.ProcessName) { continue }
        $instances += $instance
    }
    return ,@($instances | Sort-Object { [int]$_.port })
}

<#
.SYNOPSIS
Formats the instances as a table: port, Revit version, open models.
.PARAMETER Instances
Output of Get-RevitInstances.
.OUTPUTS
Lines of text (header first).
#>
function Format-RevitInstances($Instances) {
    "port  revit  models"
    foreach ($instance in @($Instances)) { "{0}  {1}   {2}" -f $instance.port, $instance.revit, ((@($instance.docs)) -join " | ") }
}

<#
.SYNOPSIS
Picks exactly one Revit; never guesses.
.PARAMETER Instances
Output of Get-RevitInstances.
.PARAMETER ModelName
Part of an open model's title (case-insensitive, plain text: no wildcards). Empty = any.
.PARAMETER Version
Revit version, e.g. 2024. Empty = any.
.OUTPUTS
The one matching instance. Throws, with the instance table in the message, when none or several match.
#>
function Select-RevitInstance($Instances, [string]$ModelName, [string]$Version) {
    $candidates = @($Instances)
    if ($Version) { $candidates = @($candidates | Where-Object { "$($_.revit)" -eq $Version }) }
    if ($ModelName) {
        $candidates = @($candidates | Where-Object {
            @(@($_.docs) | Where-Object { "$_".IndexOf($ModelName, [StringComparison]::OrdinalIgnoreCase) -ge 0 }).Count -gt 0 })
    }
    if ($candidates.Count -eq 1) { return $candidates[0] }
    $reason = if ($candidates.Count -eq 0) { "No running Revit matches" } else { "$($candidates.Count) Revit match" }
    $selection = (@(@{ name = "-Revit"; value = $ModelName }, @{ name = "-Version"; value = $Version }) |
        Where-Object { $_.value } | ForEach-Object { "$($_.name) '$($_.value)'" }) -join " "
    if (-not $selection) { $reason = "Several Revit are running"; $selection = "(name one with -Revit / -Version / -Port)" }
    throw ("$reason $selection`n" + ((Format-RevitInstances $Instances) -join "`n"))
}
