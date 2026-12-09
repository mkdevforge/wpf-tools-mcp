#Requires -Version 7.3
<#
.SYNOPSIS
Sets up a Hyper-V VM on this computer for WPF Tools MCP, without a network.

.DESCRIPTION
"wpf-tools-mcp vm setup --hyper-v-vm <name>" runs this script. The VM needs no
IP address, internet connection, SSH, or shared folder: setup uses PowerShell
Direct, and MCP clients use a Hyper-V socket.

Run it the first time in PowerShell as administrator. Later runs need no
administrator rights if your account is in the group "Hyper-V Administrators".
MCP clients never need them. The script:
1. Registers the Hyper-V socket of the server on this computer.
2. Prepares the VM with guest/Initialize-QaMachine.ps1: a desktop that stays
   awake and unlocked, and automatic logon.
3. Installs the .NET 10 runtimes in the VM if they are missing. This computer
   downloads them.
4. Installs the MCP server, which starts with the desktop of the QA user.
5. Runs your -AppSetup script in the VM, with administrator rights. With exit
   code 3010, Windows restarts, and the script runs again. Setup saves the
   output in app-setup.log.
6. Checks the VM with a small WPF application.
7. Replaces the checkpoint "wpf-qa-clean". "wpf-tools-mcp vm reset" restores it.

Run the script again to update the server or to change the setup. The access
token stays the same.

To run setup without a prompt, set the environment variables WPF_QA_USER and
WPF_QA_PASSWORD, or use -CredentialFile with a file from
"Get-Credential | Export-Clixml <file>".

.EXAMPLE
wpf-tools-mcp vm setup --hyper-v-vm "QA Windows 11" --name my-vm
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $HyperVVm,
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$')] [string] $Name,
    [Parameter(Mandatory)] [string] $ServerDirectory,
    [string] $AppSetup,
    [pscredential] $Credential,
    [string] $CredentialFile,
    [ValidateSet('core', 'diagnostics')] [string] $ToolProfile = 'core',
    [switch] $DisableAutomaticUpdates,
    [switch] $NoAutoLogon,
    [switch] $NoCheckpoint,
    [switch] $AskPassword,
    [string] $ProbeDirectory
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandArgumentPassing = 'Standard'
. (Join-Path $PSScriptRoot 'WpfQaVm.Common.ps1')

$port = 5765
$guestShared = 'C:\WpfQa\shared'
$guestSetup = 'C:\Program Files\WpfToolsMcp\setup'

if ($AppSetup) { $AppSetup = (Resolve-Path -LiteralPath $AppSetup).ProviderPath }
if (-not $Name) { $Name = ($HyperVVm -replace '[^A-Za-z0-9_.-]', '-').Trim('-') }
$stateDir = Get-QaVmStateDirectory $Name
$infoPath = Join-Path $stateDir 'vm.json'
$credentialPath = Join-Path $stateDir 'guest-credential.xml'
$clientShared = Join-Path $stateDir 'shared'

Assert-HyperVAccess
Register-QaHyperVSocket $port
$vm = Get-VM -Name $HyperVVm -ErrorAction Stop

if (-not $Credential) {
    $Credential = Get-QaCredential $CredentialFile $credentialPath $AskPassword "The QA user in the VM '$HyperVVm' (an administrator)"
}

Write-Step "Connecting to '$HyperVVm' with PowerShell Direct"
Start-HyperVVm $HyperVVm
$session = New-QaDirectSession $HyperVVm $Credential ([TimeSpan]::FromMinutes(10))
try {
    $architecture = Invoke-Command -Session $session { $env:PROCESSOR_ARCHITECTURE }
    if ($architecture -ne 'AMD64') { throw "The VM must be x64. It is $architecture." }

    Write-Step 'Preparing the VM'
    $password = if ($NoAutoLogon) { $null } else { $Credential.Password }
    $facts = Invoke-QaMachineInitialization $session $null $password $DisableAutomaticUpdates.IsPresent

    New-Item -ItemType Directory -Force -Path $stateDir, $clientShared | Out-Null
    $Credential | Export-Clixml -LiteralPath $credentialPath
    $info = if (Test-Path -LiteralPath $infoPath) { Read-QaMachineInfo $Name } else {
        [pscustomobject][ordered]@{ vmName = $Name; createdAtUtc = (Get-Date).ToUniversalTime().ToString('o'); snapshot = $null }
    }
    Set-QaInfoValue $info 'kind' 'hyperv'
    Set-QaInfoValue $info 'hyperVVmName' $HyperVVm
    Set-QaInfoValue $info 'hyperVVmId' "$($vm.Id)"
    Set-QaInfoValue $info 'userName' $facts.userName
    Set-QaInfoValue $info 'domain' $facts.domain
    Set-QaInfoValue $info 'computerName' $facts.computerName

    Write-Step 'Checking the .NET 10 runtimes in the VM'
    Reset-QaDirectFolder $session $guestSetup
    $missing = @(Invoke-Command -Session $session {
        'Microsoft.WindowsDesktop.App', 'Microsoft.AspNetCore.App' |
            Where-Object { -not (Test-Path -Path (Join-Path $env:ProgramFiles "dotnet\shared\$_\10.*")) }
    })
    foreach ($runtime in $missing) {
        Copy-Item -ToSession $session -LiteralPath (Get-QaRuntimeInstaller $runtime) -Destination "$guestSetup\$runtime.exe"
    }
    $null = Invoke-QaDirectScript $session (Join-Path $PSScriptRoot 'guest\Install-Runtimes.ps1') $guestSetup

    $desktops = Invoke-Command -Session $session { @(Get-Process explorer -ErrorAction SilentlyContinue | Where-Object SessionId -ne 0).Count }
    if ($desktops -eq 0) {
        if ($NoAutoLogon) { throw "Log on as $(Get-QaAccountName $info) in the VM, and run the same command again." }
        $session = Restart-QaDirectGuest $session $HyperVVm $Credential ([TimeSpan]::FromMinutes(15))
        Wait-Until {
            (Invoke-Command -Session $session { @(Get-Process explorer -ErrorAction SilentlyContinue | Where-Object SessionId -ne 0).Count }) -gt 0
        } ([TimeSpan]::FromMinutes(10)) "the automatic logon of $(Get-QaAccountName $info)" 3
    }

    # Send the files from the tool folder. A copy on this computer can make an
    # antivirus program quarantine the injector.
    Write-Step 'Installing the MCP server in the VM'
    $tokenPath = Join-Path $stateDir 'http-token.xml'
    $plainTokenPath = Join-Path $stateDir 'http-token.txt'
    if (Test-Path -LiteralPath $plainTokenPath) {
        $plainToken = "$(Get-Content -LiteralPath $plainTokenPath -Raw)".Trim()
        if ($plainToken -and -not (Test-Path -LiteralPath $tokenPath)) { Save-QaAccessToken $tokenPath $plainToken }
        Remove-Item -LiteralPath $plainTokenPath
    }
    if (-not (Test-Path -LiteralPath $tokenPath)) {
        $bytes = [Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
        $token = [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
        Save-QaAccessToken $tokenPath $token
    }
    Reset-QaDirectFolder $session $guestSetup
    Copy-QaDirectFolder $session $ServerDirectory "$guestSetup\app"
    Copy-Item -ToSession $session -LiteralPath (Join-Path $PSScriptRoot 'guest\Install-Server.ps1') -Destination "$guestSetup\Install-Server.ps1"
    $config = [ordered]@{
        transport = 'hyperv'
        userAccount = Get-QaAccountName $info
        port = $port
        toolProfile = $ToolProfile
        serverSharedPath = $guestShared
        clientSharedPath = $clientShared
    } | ConvertTo-Json
    $output = Invoke-Command -Session $session {
        param($directory, $config, $token)
        Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force
        [IO.File]::WriteAllText("$directory\config.json", $config)
        [IO.File]::WriteAllText("$directory\http-token.txt", $token)
        & "$directory\Install-Server.ps1" -ConfigPath "$directory\config.json"
    } -ArgumentList $guestSetup, $config, (Get-QaAccessToken $tokenPath)
    $install = ($output | Select-Object -Last 1) | ConvertFrom-Json
    if (-not $install.listening) {
        throw "The server did not start within $($install.startSeconds) seconds. Server log:$([Environment]::NewLine)$($install.logTail -join [Environment]::NewLine)"
    }

    Set-QaInfoValue $info 'address' $null
    Set-QaInfoValue $info 'serverUrl' $null
    Set-QaInfoValue $info 'sharedFolder' $clientShared
    Set-QaInfoValue $info 'port' $port
    Set-QaInfoValue $info 'listen' 'HyperV'
    Save-QaMachineInfo $info

    if ($AppSetup) {
        $appSetupLog = Join-Path $stateDir 'app-setup.log'
        Set-Content -LiteralPath $appSetupLog -Value @()
        # The script blocks run in a child scope, so they change a member instead of $session.
        $direct = @{ Session = $session }
        try {
            Invoke-QaAppSetup $AppSetup {
                Reset-QaDirectFolder $direct.Session $guestSetup
                Invoke-QaDirectScript $direct.Session $AppSetup $guestSetup $appSetupLog
            } {
                $direct.Session = Restart-QaDirectGuest $direct.Session $HyperVVm $Credential ([TimeSpan]::FromMinutes(30))
            }
        }
        finally {
            $session = $direct.Session
        }
    }
}
finally {
    if ($session) { Remove-PSSession $session }
}

Write-Step 'Checking the VM with a test application'
$test = @{ VmName = $Name; ServerDirectory = $ServerDirectory; TimeoutSeconds = 600 }
if ($ProbeDirectory) { $test.ProbeDirectory = $ProbeDirectory }
& (Join-Path $PSScriptRoot 'Test-WpfQaMachine.ps1') @test

if (-not $NoCheckpoint) {
    Write-Step 'Replacing the checkpoint "wpf-qa-clean"'
    try {
        $null = Save-HyperVCheckpoint $HyperVVm 'wpf-qa-clean'
        Set-QaInfoValue $info 'snapshot' 'wpf-qa-clean'
    }
    catch {
        # The VM works without it. Hyper-V refuses checkpoints for some VMs with a GPU.
        Write-Warning "Hyper-V did not replace the checkpoint: $($_.Exception.Message)"
        Set-QaInfoValue $info 'snapshot' $(if (Get-HyperVCheckpoint $HyperVVm 'wpf-qa-clean') { 'wpf-qa-clean' } else { $null })
    }
    Save-QaMachineInfo $info
}

$clientConfigPath = Join-Path $stateDir 'mcp-client.json'
[ordered]@{
    mcpServers = [ordered]@{ $Name = [ordered]@{ command = 'wpf-tools-mcp'; args = @('vm', 'connect', '--name', $Name) } }
} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $clientConfigPath -Encoding utf8NoBOM

Write-Host ''
Write-Host "  Claude Code:    claude mcp add $Name -- wpf-tools-mcp vm connect --name $Name"
Write-Host "  Other clients:  $clientConfigPath"
Write-Host '  Use the paths of your builds on this computer. launch_app copies the folder of the application to the VM.'
if ($info.snapshot) { Write-Host "  Reset the VM:   wpf-tools-mcp vm reset --name $Name" }
