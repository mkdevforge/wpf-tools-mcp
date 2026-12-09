#Requires -Version 7.3
<#
.SYNOPSIS
Calls one tool of the MCP server on a QA machine and writes its result as JSON.

.DESCRIPTION
"wpf-tools-mcp vm call" runs this script. Application sessions stay open
between calls.

.EXAMPLE
wpf-tools-mcp vm call --name my-vm --tool get_server_environment

.EXAMPLE
wpf-tools-mcp vm call --name my-vm --tool launch_app --arguments '{ "exePath": "C:\\Builds\\MyApp\\MyApp.exe" }'

.EXAMPLE
wpf-tools-mcp vm call --name my-vm --tool launch_app --arguments-file launch.json
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [Alias('Name')] [string] $VmName,
    [Parameter(Mandatory)] [string] $Tool,
    [string] $Arguments,
    [string] $ArgumentsFile,
    [string] $ServerDirectory
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandArgumentPassing = 'Standard'
. (Join-Path $PSScriptRoot 'WpfQaVm.Common.ps1')

if ($Arguments -and $ArgumentsFile) { throw 'Use --arguments or --arguments-file, not both.' }
$source = if ($ArgumentsFile) { '--arguments-file' } else { '--arguments' }
if ($ArgumentsFile) { $Arguments = Get-Content -LiteralPath $ArgumentsFile -Raw }
elseif (-not $Arguments) { $Arguments = '{}' }
try { $values = $Arguments | ConvertFrom-Json -AsHashtable -Depth 100 }
catch { throw "$source is not JSON: $($_.Exception.Message)$(if (-not $ArgumentsFile) { ' In PowerShell 7, put the JSON in single quotes and do not escape the double quotes.' })" }
if ($values -isnot [hashtable]) { throw "$source must be a JSON object." }

$server = Open-QaServer (Read-QaMachineInfo $VmName) $ServerDirectory
try {
    & $server.Call $Tool $values | ConvertTo-Json -Depth 100
}
finally {
    Close-QaServer $server
}
