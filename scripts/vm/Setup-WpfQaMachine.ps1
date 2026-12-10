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
   application needs. Exit code 0 means success. With exit code 3010, Windows
   restarts, and the script runs again. Setup saves the output in
   app-setup.log. Files in the shared folder are in C:\WpfQa\shared on the
   machine.
4. Checks the machine with Test-WpfQaMachine.ps1.

Run the script again to update the server or to change the setup. Take a
snapshot of the VM afterwards. The script saves the credential of the QA user
for the current Windows user (DPAPI). Use -AskPassword to enter it again.

To run setup without a prompt, set the environment variables WPF_QA_USER and
WPF_QA_PASSWORD, or use -CredentialFile with a file from
"Get-Credential | Export-Clixml <file>".

.EXAMPLE
wpf-tools-mcp vm setup --computer-name 192.168.56.10 --name my-vm --app-setup .\qa-vm-setup.ps1
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $ComputerName,
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$')] [string] $Name,
    [string] $AppSetup,
    [pscredential] $Credential,
    [string] $CredentialFile,
    [ValidateSet('core', 'diagnostics')] [string] $ToolProfile = 'core',
    [ValidateSet('Network', 'Loopback')] [string] $Listen = 'Network',
    [switch] $DisableAutomaticUpdates,
    [switch] $NoAutoLogon,
    [switch] $AskPassword,
    [switch] $AcceptNewHostKey,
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

$stateDir = Get-QaVmStateDirectory $Name
if (-not $Credential) {
    $Credential = Get-QaCredential $CredentialFile (Join-Path $stateDir 'guest-credential.xml') $AskPassword "The QA user of $ComputerName (an administrator). For a domain account, use DOMAIN\user."
}
if ($AcceptNewHostKey) { Remove-Item -LiteralPath (Join-Path $stateDir 'known_hosts') -ErrorAction SilentlyContinue }

$register = @{
    ComputerName = $ComputerName
    Name = $Name
    Credential = $Credential
    AutoLogon = -not $NoAutoLogon
    DisableAutomaticUpdates = $DisableAutomaticUpdates
    NoSummary = $true
}
$global:LASTEXITCODE = 0
& (Join-Path $PSScriptRoot 'Register-WpfQaMachine.ps1') @register
if ($LASTEXITCODE -ne 0) { throw 'The machine is not prepared yet. Follow the steps above.' }

$info = Read-QaMachineInfo $Name
$architecture = Invoke-GuestSsh $info $ComputerName '$env:PROCESSOR_ARCHITECTURE' | Select-Object -Last 1
if ($architecture.Trim() -ne 'AMD64') { throw "The machine must be x64. It is $architecture." }

# Copies a script to a folder that only administrators can change, runs it, and
# returns its exit code: 0, or 3010 if Windows must restart.
function Invoke-GuestScript([string] $Path, [string] $LogPath) {
    $directory = 'C:\Program Files\WpfToolsMcp\setup'
    $null = Invoke-GuestSsh $info $ComputerName "Remove-Item -LiteralPath '$directory' -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory -Force -Path '$directory' | Out-Null; icacls.exe '$directory' /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null; if (`$LASTEXITCODE) { throw 'icacls failed on the setup folder.' }"
    Copy-ToGuest $info $ComputerName @($Path) $directory

    # The exit code goes to the output, because 3010 is not a failure.
    $file = Split-Path $Path -Leaf
    $escapedFile = [System.Management.Automation.Language.CodeGeneration]::EscapeSingleQuotedStringContent($file)
    $output = Invoke-GuestSsh $info $ComputerName "& powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File '$directory\$escapedFile' 2>&1 | ForEach-Object { `"`$_`" }; `$code = `$LASTEXITCODE; Remove-Item -LiteralPath '$directory' -Recurse -Force -ErrorAction SilentlyContinue; `"exit:`$code`"; exit 0"
    $text = @($output | Where-Object { $_ -notmatch '^exit:-?\d+$' })
    $text | ForEach-Object { Write-Host "    $_" }
    if ($LogPath) { Add-Content -LiteralPath $LogPath -Value $text -Encoding utf8NoBOM }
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
    $appSetupLog = Join-Path $stateDir 'app-setup.log'
    Set-Content -LiteralPath $appSetupLog -Value @()
    Invoke-QaAppSetup $AppSetup { Invoke-GuestScript $AppSetup $appSetupLog } {
        Restart-QaGuest $info ([TimeSpan]::FromMinutes(30)) { $ComputerName }
    }
}

Write-Step 'Checking the machine with a test application'
$test = @{ VmName = $Name; TimeoutSeconds = 600 }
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
