#Requires -Version 7.3
<#
.SYNOPSIS
Proves that WPF Tools MCP can test applications on a QA machine.

.DESCRIPTION
"wpf-tools-mcp vm check" runs this script. It copies a small WPF application to
the shared folder of the machine and uses it through the MCP server: it starts
the application, reads its visual tree, double-clicks a button with the mouse,
presses a key, and takes a screenshot. Then it closes the application and
deletes it. Do not use the machine while the check runs.

.EXAMPLE
wpf-tools-mcp vm check --name my-vm
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [Alias('Name')] [string] $VmName,
    [string] $ProbeDirectory,
    [string] $ServerDirectory,
    [ValidateRange(1, 3600)] [int] $TimeoutSeconds = 25
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandArgumentPassing = 'Standard'
. (Join-Path $PSScriptRoot 'WpfQaVm.Common.ps1')

$probeName = 'WpfToolsMcp.TestApp.Minimal'
$info = Read-QaMachineInfo $VmName
$address = Get-QaInfoValue $info 'address'
$sharedFolder = Get-QaInfoValue $info 'sharedFolder'
$hyperV = (Get-QaInfoValue $info 'listen') -eq 'HyperV'
if ((-not $address -and -not $hyperV) -or -not $sharedFolder) { throw "The MCP server is not installed on '$VmName' yet." }
$timeout = [TimeSpan]::FromSeconds($TimeoutSeconds)

$published = $null
if (-not $ProbeDirectory) {
    $ProbeDirectory = $published = Join-Path ([IO.Path]::GetTempPath()) "wpf-qa-probe-$([guid]::NewGuid().ToString('N'))"
    $project = Join-Path $PSScriptRoot "..\..\src\$probeName\$probeName.csproj"
    $output = & dotnet publish $project -c Release -o $published -nologo -v q 2>&1
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed: $($output -join [Environment]::NewLine)" }
}

$hostProbe = $null
$server = $null
$call = $null
$session = $null
try {
    if ($hyperV) {
        $server = Open-QaServer $info $ServerDirectory
        $call = $server.Call
        $environment = Wait-QaDesktopReady { & $call 'get_server_environment' @{} } $timeout "the MCP server in '$VmName'"
    }
    else {
        $token = Get-QaAccessToken (Join-Path (Get-QaVmStateDirectory $VmName) 'http-token.xml')
        $connection = Open-QaServerConnection $info $address $info.port $info.listen
        try { $environment = Wait-QaServerReady $connection.Url $token $timeout }
        finally { Close-QaServerConnection $connection }
    }
    Write-Step "Check: MCP server and unlocked desktop: ok (WPF render tier $($environment.rendering.wpfRenderTier))"

    $lease = Get-QaOtherLeaseHolder $environment
    if ($lease) {
        throw "An MCP client ($($lease.clientName)) uses '$VmName' since $($lease.sinceUtc.ToUniversalTime().ToString('yyyy-MM-dd HH:mm:ss', [cultureinfo]::InvariantCulture)) UTC, so the check did not test the mouse, keyboard, and screenshots. The last call of the client was at $($lease.lastCallUtc.ToUniversalTime().ToString('yyyy-MM-dd HH:mm:ss', [cultureinfo]::InvariantCulture)) UTC. Run the check again when the client is done."
    }

    if (-not $hyperV) {
        $hostProbe = Join-Path $sharedFolder "apps\wpf-tools-mcp-check-$([guid]::NewGuid().ToString('N'))"
        Copy-Item -LiteralPath $ProbeDirectory -Destination $hostProbe -Recurse
        Write-Step 'Check: shared folder: ok'
        $server = Open-QaServer $info $ServerDirectory
        $call = $server.Call
    }

    # With a Hyper-V socket, launch_app copies the application to the VM.
    $session = (& $call 'launch_app' @{ exePath = Join-Path ($hostProbe ?? $ProbeDirectory) "$probeName.exe" }).sessionId
    # This tool works only with the WPF agent, in both tool profiles.
    $null = & $call 'get_computed_properties' @{ sessionId = $session; locator = @{ xpath = '/Window' }; propertyNames = @('Width') }
    Write-Step 'Check: start and inspect a WPF application: ok'

    $panel = '/Window/Border/AdornerDecorator/ContentPresenter/Grid/StackPanel'
    $button = @{ xpath = "$panel/StackPanel/Button[1]" }
    $click = & $call 'click_element' @{ sessionId = $session; locator = $button; clickType = 'double' }
    if (-not $click.effects.mouseInput) { throw 'The double-click did not use the mouse.' }
    $null = & $call 'send_keys' @{ sessionId = $session; locator = $button; sequence = @(@{ key = 'Space' }) }
    # Two clicks come from the mouse, and one from the key.
    Wait-Until {
        $status = & $call 'get_element_properties' @{ sessionId = $session; locator = @{ xpath = "$panel/TextBlock[2]" } }
        ($status | ConvertTo-Json -Depth 20) -match '"Clicks: 3"'
    } ([TimeSpan]::FromSeconds(10)) 'the application to receive the mouse and keyboard input' 1
    Write-Step 'Check: mouse and keyboard: ok'

    $screenshot = (& $call 'take_screenshot' @{ sessionId = $session }).path
    # The path comes from the other machine, and this script deletes the file.
    if (-not [IO.Path]::GetFullPath($screenshot).StartsWith("$([IO.Path]::GetFullPath($sharedFolder).TrimEnd('\'))\", [StringComparison]::OrdinalIgnoreCase)) {
        throw "The screenshot '$screenshot' is not in the shared folder '$sharedFolder'."
    }
    if (-not (Test-Path -LiteralPath $screenshot)) { throw "This computer cannot open the screenshot '$screenshot'." }
    Remove-Item -LiteralPath $screenshot -Force
    Write-Step 'Check: screenshot: ok'
}
finally {
    if ($session) {
        try { $null = & $call 'close_app' @{ sessionId = $session } }
        catch { Write-Warning "The test application did not close: $($_.Exception.Message)" }
    }
    Close-QaServer $server
    if ($hostProbe) { Remove-Item -LiteralPath $hostProbe -Recurse -Force -ErrorAction SilentlyContinue }
    if ($published) { Remove-Item -LiteralPath $published -Recurse -Force -ErrorAction SilentlyContinue }
}

Write-Step "'$VmName' meets the requirements of WPF Tools MCP."
