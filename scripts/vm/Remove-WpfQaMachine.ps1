#Requires -Version 7.3
<#
.SYNOPSIS
Removes the WPF Tools MCP setup from a QA machine and from this computer.

.DESCRIPTION
"wpf-tools-mcp vm remove" runs this script. On the machine, it removes the
server, its scheduled task, firewall rules, network share, and SSH key, and
turns off the automatic logon of the QA user if setup turned it on. It does not
remove:
- C:\WpfQa, which holds builds and screenshots,
- OpenSSH Server and the .NET runtimes,
- the power, screen saver, and lock settings of the desktop.

On this computer, it removes the saved password and access token, the Windows
credential for the shared folder, and, for a Hyper-V VM, the checkpoint
"wpf-qa-clean" and the socket registration, which needs administrator rights.
The VM itself stays.

Use -LocalOnly if the machine no longer exists or does not start.

.EXAMPLE
wpf-tools-mcp vm remove --name my-vm
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [Alias('Name')] [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$')] [string] $VmName,
    [switch] $LocalOnly
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandArgumentPassing = 'Standard'
. (Join-Path $PSScriptRoot 'WpfQaVm.Common.ps1')

$info = Read-QaMachineInfo $VmName
$stateDir = Get-QaVmStateDirectory $VmName
if ($info.kind -eq 'vmware') {
    throw "New-WpfQaVm.ps1 created '$VmName'. Delete the VM in VMware Workstation, and then the folder $stateDir."
}

$hyperV = (Get-QaInfoValue $info 'listen') -eq 'HyperV'
$hasHyperV = [bool](Get-Command Get-VM -ErrorAction SilentlyContinue)
# With -LocalOnly, Hyper-V can be gone too.
if ($info.kind -eq 'hyperv' -and ($hasHyperV -or -not $LocalOnly)) { Assert-HyperVAccess }

$uninstall = Join-Path $PSScriptRoot 'guest\Uninstall-Server.ps1'
if (-not $LocalOnly) {
    Write-Step "Removing the setup from the machine of '$VmName'"
    try {
        if ($hyperV) {
            $setup = 'C:\Program Files\WpfToolsMcp\setup'
            Start-HyperVVm $info.hyperVVmName
            $credential = Import-Clixml -LiteralPath (Join-Path $stateDir 'guest-credential.xml')
            $session = New-QaDirectSession $info.hyperVVmName $credential ([TimeSpan]::FromMinutes(5))
            try {
                Reset-QaDirectFolder $session $setup
                $null = Invoke-QaDirectScript $session $uninstall $setup
                Invoke-Command -Session $session { param($path) Remove-Item -LiteralPath $path -Recurse -Force } -ArgumentList $setup
            }
            finally {
                Remove-PSSession $session
            }
        }
        else {
            $address = if ($info.kind -eq 'hyperv') { Get-HyperVGuestAddress $info } else { $info.fixedAddress }
            $setup = 'C:\Program Files\WpfToolsMcp\setup'
            $null = Invoke-GuestSsh $info $address "New-Item -ItemType Directory -Force -Path '$setup' | Out-Null; icacls.exe '$setup' /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null; if (`$LASTEXITCODE) { throw 'icacls failed on the setup folder.' }"
            Copy-ToGuest $info $address @($uninstall) $setup
            $publicKey = [System.Management.Automation.Language.CodeGeneration]::EscapeSingleQuotedStringContent((Get-QaSshPublicKey $info.sshKeyPath))
            Invoke-GuestSsh $info $address "`$ErrorActionPreference = 'Stop'; Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force; & '$setup\Uninstall-Server.ps1' -AuthorizedKey '$publicKey'; Remove-Item -LiteralPath '$setup' -Recurse -Force" |
                ForEach-Object { Write-Host "    $_" }
        }
    }
    catch {
        throw "$($_.Exception.Message) Nothing changed on this computer. If the machine no longer exists, run 'wpf-tools-mcp vm remove --name $VmName --local-only'."
    }
}

Write-Step 'Removing the setup from this computer'
if ($info.kind -eq 'hyperv') {
    if ($hasHyperV -and (Get-VM -Name $info.hyperVVmName -ErrorAction SilentlyContinue)) {
        Get-HyperVCheckpoint $info.hyperVVmName 'wpf-qa-clean' | Remove-VMCheckpoint -Confirm:$false
    }

    # Other VMs on this computer use the same socket registration.
    $others = @(Get-ChildItem -LiteralPath (Split-Path $stateDir) -Directory |
        Where-Object { $_.Name -ne $VmName -and (Test-Path -LiteralPath (Join-Path $_.FullName 'vm.json')) } |
        Where-Object { (Get-QaInfoValue (Read-QaMachineInfo $_.Name) 'listen') -eq 'HyperV' })
    if ($hyperV -and $others.Count -eq 0) { Unregister-QaHyperVSocket $info.port }
}

$shareAddress = Get-QaInfoValue $info 'address'
if ($shareAddress) { Remove-QaWindowsCredential $shareAddress }
Remove-Item -LiteralPath $stateDir -Recurse -Force

Write-Step "'$VmName' is removed. Remove it from your MCP client too, for example with: claude mcp remove $VmName"
