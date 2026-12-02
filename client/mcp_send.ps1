# Calls one tool of the Revit MCP Bridge on a known port (revit_send.ps1 picks the port for you).
# Examples:
#   .\mcp_send.ps1 -Tool revit_read -Code 'Print(Doc.Title);'
#   .\mcp_send.ps1 -Tool revit_read -File script.cs -Port 5249
#   .\mcp_send.ps1 -Tool revit_write -File script.cs            (dry run)   ... -Execute   (commit, only after reviewing the dry run)
param(
    [string]$Tool = "revit_read",
    [string]$Code,
    [string]$File,
    [string]$ArgsJson,
    [switch]$Execute,
    [int]$Port = 5248
)
$url = "http://localhost:$Port/mcp"
$headers = @{ Accept = "application/json, text/event-stream" }

<#
.SYNOPSIS
Posts one JSON-RPC message to the bridge.
.PARAMETER Body
The message (hashtable), serialized as JSON.
.OUTPUTS
The web response. Throws when the bridge does not answer.
#>
function Send-McpMessage($Body) {
    $bytes = [Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Depth 20 -Compress))
    Invoke-WebRequest -Uri $url -Method Post -ContentType "application/json; charset=utf-8" -Headers $headers -Body $bytes -UseBasicParsing -TimeoutSec 3700
}

$init = Send-McpMessage @{ jsonrpc = "2.0"; id = 1; method = "initialize"; params = @{ protocolVersion = "2025-03-26"; capabilities = @{}; clientInfo = @{ name = "mcp_send.ps1"; version = "1" } } }
$sessionId = $init.Headers["Mcp-Session-Id"]
if ($sessionId) { $headers["Mcp-Session-Id"] = $sessionId }

if ($File) { $Code = Get-Content -Raw -Encoding UTF8 $File }
$arguments = @{}
if ($ArgsJson) { ($ArgsJson | ConvertFrom-Json).PSObject.Properties | ForEach-Object { $arguments[$_.Name] = $_.Value } }
if ($Code) { $arguments["code"] = $Code }
if ($Execute) { $arguments["execute"] = $true }

$response = Send-McpMessage @{ jsonrpc = "2.0"; id = 2; method = "tools/call"; params = @{ name = $Tool; arguments = $arguments } }
$content = [Text.Encoding]::UTF8.GetString($response.RawContentStream.ToArray())
if ($content -match '^\s*(event:|data:)') {
    $content = ($content -split "`n" | Where-Object { $_ -like 'data:*' } | ForEach-Object { $_.Substring(5) }) -join ""
}
$reply = $content | ConvertFrom-Json
if ($reply.error) { "ERROR: $($reply.error.message)"; exit 1 }
if ($reply.result.isError) { "[isError]" }
$reply.result.content | ForEach-Object { if ($_.type -eq "text") { $_.text } else { "[$($_.type)]" } }
if ($reply.result.isError) { exit 1 }
