#Requires -Version 7.3
<#
.SYNOPSIS
Sets up your own VM or another Windows machine for QA with WPF Tools MCP.

.DESCRIPTION
"wpf-tools-mcp vm setup" runs this script. You provide the machine:
- Windows 10 or 11, x64, that this computer reaches over the network,
- a user for QA only, who is an administrator of the machine.

The script:
1. Prepares the machine with Register-WpfQaMachine.ps1: SSH with a key, and a
   desktop that is logged on and stays unlocked. If SSH does not work yet, it
   writes a preparation script for the machine, and stops.
2. Installs missing .NET 10 runtimes and the MCP server.
3. With -AppSetup, runs your script on the machine, as the QA user with
   administrator rights, in Windows PowerShell 5.1. Use it to install what your
   application needs. It can run more than once. Exit code 0 means success, and
   3010 means that Windows must restart. Files in the shared folder are in
   C:\WpfQa\shared on the machine.
4. Checks the machine with Test-WpfQaMachine.ps1.

Run the script again to update the server or to change the setup. Take a
snapshot of the VM afterwards. The script saves the credential of the QA user
for the current Windows user (DPAPI). Use -AskPassword to enter it again.

.EXAMPLE
wpf-tools-mcp vm setup --computer-name 192.168.56.10 --name my-vm --app-setup .\qa-vm-setup.ps1
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $ComputerName,
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$')] [string] $Name,
    [string] $AppSetup,
    [pscredential] $Credential,
    [ValidateSet('core', 'diagnostics')] [string] $ToolProfile = 'core',
    [ValidateSet('Network', 'Loopback')] [string] $Listen = 'Network',
    [switch] $DisableAutomaticUpdates,
    [switch] $NoAutoLogon,
    [switch] $AskPassword,
    [string] $ServerDirectory,
    [string] $ProbeDirectory
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandArgumentPassing = 'Standard'
. (Join-Path $PSScriptRoot 'WpfQaVm.Common.ps1')

if ($AppSetup) {
    $AppSetup = (Resolve-Path -LiteralPath $AppSetup).ProviderPath
}
if (-not $Name) { $Name = ($ComputerName -replace '[^A-Za-z0-9_.-]', '-').Trim('-') }

$credentialPath = Join-Path (Get-QaVmStateDirectory $Name) 'guest-credential.xml'
if (-not $Credential -and -not $AskPassword -and (Test-Path -LiteralPath $credentialPath)) {
    $Credential = Import-Clixml -LiteralPath $credentialPath
}

$register = @{
    ComputerName = $ComputerName
    Name = $Name
    AutoLogon = -not $NoAutoLogon
    DisableAutomaticUpdates = $DisableAutomaticUpdates
    NoSummary = $true
}
if ($Credential) { $register.Credential = $Credential }
$global:LASTEXITCODE = 0
& (Join-Path $PSScriptRoot 'Register-WpfQaMachine.ps1') @register
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$info = Read-QaMachineInfo $Name
$architecture = Invoke-GuestSsh $info $ComputerName '$env:PROCESSOR_ARCHITECTURE' | Select-Object -Last 1
if ($architecture.Trim() -ne 'AMD64') { throw "The machine must be x64. It is $architecture." }

# Copies a script to a folder that only administrators can change, runs it, and
# returns its exit code: 0, or 3010 if Windows must restart.
function Invoke-GuestScript([string] $Path) {
    $directory = 'C:\Program Files\WpfToolsMcp\setup'
    $null = Invoke-GuestSsh $info $ComputerName "Remove-Item -LiteralPath '$directory' -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory -Force -Path '$directory' | Out-Null; icacls.exe '$directory' /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null; if (`$LASTEXITCODE) { throw 'icacls failed on the setup folder.' }"
    Copy-ToGuest $info $ComputerName @($Path) $directory

    # The exit code goes to the output, because 3010 is not a failure.
    $file = Split-Path $Path -Leaf
    $output = Invoke-GuestSsh $info $ComputerName "& powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File '$directory\$($file.Replace("'", "''"))' 2>&1 | ForEach-Object { `"`$_`" }; `$code = `$LASTEXITCODE; Remove-Item -LiteralPath '$directory' -Recurse -Force -ErrorAction SilentlyContinue; `"exit:`$code`"; exit 0"
    $output | Where-Object { $_ -notmatch '^exit:-?\d+$' } | ForEach-Object { Write-Host "    $_" }
    $exitLine = $output | Where-Object { $_ -match '^exit:-?\d+$' } | Select-Object -Last 1
    if (-not $exitLine) { throw "$file did not report an exit code." }
    $code = [int]$exitLine.Substring(5)
    if ($code -notin 0, 3010) { throw "$file failed on the machine with exit code $code." }
    return $code
}

if ($ServerDirectory) {
    # The server in the package uses the .NET runtimes of the machine.
    Write-Step 'Checking the .NET 10 runtimes on the machine'
    $null = Invoke-GuestScript (Join-Path $PSScriptRoot 'guest\Install-Runtimes.ps1')
}

$desktops = Invoke-GuestSsh $info $ComputerName '@(Get-Process explorer -ErrorAction SilentlyContinue | Where-Object SessionId -ne 0).Count' | Select-Object -Last 1
if ([int]$desktops -eq 0 -and -not $NoAutoLogon) {
    Restart-QaGuest $info ([TimeSpan]::FromMinutes(15)) { $ComputerName }
}

$install = @{ VmName = $Name; ToolProfile = $ToolProfile; Listen = $Listen; NoSummary = $true }
if ($ServerDirectory) { $install.ServerDirectory = $ServerDirectory }
& (Join-Path $PSScriptRoot 'Install-WpfQaServer.ps1') @install

if ($AppSetup) {
    Write-Step "Running $(Split-Path $AppSetup -Leaf) on the machine"
    if ((Invoke-GuestScript $AppSetup) -eq 3010) {
        Restart-QaGuest $info ([TimeSpan]::FromMinutes(30)) { $ComputerName }
    }
}

Write-Step 'Checking the machine with a test application'
$test = @{ VmName = $Name; TimeoutMinutes = 10 }
if ($ProbeDirectory) { $test.ProbeDirectory = $ProbeDirectory }
& (Join-Path $PSScriptRoot 'Test-WpfQaMachine.ps1') @test

# The access token stays out of the output, because an agent can run this script.
$info = Read-QaMachineInfo $Name
Write-Host ''
Write-Host "  MCP server:     $($info.serverUrl)"
Write-Host "  Client config:  $(Join-Path (Get-QaVmStateDirectory $Name) 'mcp-client.json') (contains the access token)"
Write-Host "  Shared folder:  $($info.sharedFolder) (put builds of your application in apps)"
if ($Listen -eq 'Loopback') {
    $tunnel = (Get-SshArguments $info) + @('-N', '-L', "$($info.port):127.0.0.1:$($info.port)", $ComputerName)
    Write-Host "  SSH tunnel:     ssh $(ConvertTo-QaCommandLine $tunnel)"
}
Write-Host ''
Write-Host '  Take a snapshot of the VM now, so that you can return to this state.'
