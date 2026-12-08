#Requires -Version 7.3
<#
.SYNOPSIS
Returns a QA machine to its clean state and waits until the MCP server is ready.

.DESCRIPTION
- VMware: reverts to the snapshot "clean" and starts the VM.
- Hyper-V: restores the checkpoint "wpf-qa-clean" and starts the VM. If the
  VM has no checkpoint (Hyper-V refuses checkpoints for some VMs with an
  assigned GPU), the script restarts Windows in the VM instead.
- Remote machines: restarts Windows.
Use -Restart to restart Windows instead of a revert.

The script then waits until the server answers get_server_environment with an
available desktop. A restart needs automatic logon (Register-WpfQaMachine.ps1
-AutoLogon), or someone who logs on.

.EXAMPLE
./scripts/vm/Reset-WpfQaVm.ps1
#>
[CmdletBinding()]
param(
    [Alias('Name')] [string] $VmName = 'wpf-tools-qa',
    [switch] $Restart,
    [string] $ServerDirectory,
    [ValidateRange(1, 60)] [int] $TimeoutMinutes = 10
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandArgumentPassing = 'Standard'
. (Join-Path $PSScriptRoot 'WpfQaVm.Common.ps1')

$info = Read-QaMachineInfo $VmName
$stateDir = Get-QaVmStateDirectory $VmName
$port = (Get-QaInfoValue $info 'port') ?? 5765
$listen = (Get-QaInfoValue $info 'listen') ?? 'Network'
$snapshot = Get-QaInfoValue $info 'snapshot'
$timeout = [TimeSpan]::FromMinutes($TimeoutMinutes)
$started = [Diagnostics.Stopwatch]::StartNew()

if ($listen -eq 'HyperV') {
    Assert-HyperVModule
    if (-not (Test-QaElevated)) { throw 'This command needs administrator rights. Open PowerShell as administrator and run it again.' }
    if ($Restart -or -not $snapshot) {
        Start-HyperVVm $info.hyperVVmName
        $credential = Import-Clixml -LiteralPath (Join-Path $stateDir 'guest-credential.xml')
        $session = New-QaDirectSession $info.hyperVVmName $credential $timeout
        Remove-PSSession (Restart-QaDirectGuest $session $info.hyperVVmName $credential $timeout)
    }
    else {
        Write-Step "Restoring the checkpoint '$snapshot'"
        Restore-HyperVCheckpoint $info.hyperVVmName $snapshot
    }

    $bridge = Open-QaBridge $info $ServerDirectory
    try {
        $call = $bridge.Call
        $environment = Wait-QaDesktopReady { & $call 'get_server_environment' @{} } ($timeout - $started.Elapsed) "the MCP server in '$VmName'"
    }
    finally {
        Close-QaBridge $bridge
    }

    Write-Step "The server is ready after $([int]$started.Elapsed.TotalSeconds) seconds."
    return
}

$token = Get-QaAccessToken (Join-Path $stateDir 'http-token.xml')
switch ($info.kind) {
    'vmware' {
        $vmware = Find-VMware
        if ($Restart -or -not $snapshot) {
            Restart-QaGuest $info $timeout { Get-GuestIpAddress $info.vmx -Info $info }
        }
        else {
            Write-Step "Reverting to the snapshot '$snapshot'"
            $null = Invoke-Tool $vmware.VmRun @('-T', 'ws', 'revertToSnapshot', $info.vmx, $snapshot)
            if (-not (Test-VmRunning $info.vmx)) {
                $null = Invoke-Tool $vmware.VmRun @('-T', 'ws', 'start', $info.vmx, 'nogui')
            }
        }
        $address = Get-GuestIpAddress $info.vmx -Info $info
    }
    'hyperv' {
        Assert-HyperVModule
        if ($Restart -or -not $snapshot) {
            Start-HyperVVm $info.hyperVVmName
            Restart-QaGuest $info $timeout { Get-HyperVGuestAddress $info }
        }
        else {
            Write-Step "Restoring the checkpoint '$snapshot'"
            Restore-HyperVCheckpoint $info.hyperVVmName $snapshot
        }
        $address = Get-HyperVGuestAddress $info
    }
    'remote' {
        $address = $info.fixedAddress
        Restart-QaGuest $info $timeout { $info.fixedAddress }
    }
    default { throw "Unknown QA machine kind '$($info.kind)' in vm.json." }
}

$recorded = Get-QaInfoValue $info 'address'
if ($recorded -and $recorded -ne $address) {
    Write-Warning "The machine address changed from $recorded to $address. MCP clients configured with $recorded cannot reach the server. Run Install-WpfQaServer.ps1 -VmName $VmName again to update the client configuration."
}

if ($listen -eq 'Loopback') {
    Write-Step 'Waiting for SSH'
    Wait-Until { Test-GuestSsh $info $address } $timeout "SSH on $address" 3
}

$connection = Open-QaServerConnection $info $address $port $listen
try {
    Write-Step "Waiting for the MCP server at $($connection.Url)"
    $environment = Wait-QaServerReady $connection.Url $token ($timeout - $started.Elapsed)
}
finally {
    Close-QaServerConnection $connection
}

Write-Step "The server is ready after $([int]$started.Elapsed.TotalSeconds) seconds: session $($environment.interactiveDesktop.sessionId), WPF render tier $($environment.rendering.wpfRenderTier)."
