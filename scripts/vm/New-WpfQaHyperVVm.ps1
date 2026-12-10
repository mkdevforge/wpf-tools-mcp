#Requires -Version 7.3
<#
.SYNOPSIS
Creates a Hyper-V Windows 11 VM for remote WPF Tools MCP QA.

.DESCRIPTION
The script needs a Windows 11 ISO and an elevated PowerShell. It:

1. Creates a virtual disk and applies the Windows image from the ISO to it.
   Windows Setup does not run, so no key press and no setup media are needed.
2. Creates a generation 2 VM with Secure Boot on the Hyper-V Default Switch,
   with standard checkpoints, and starts it. An answer file creates the QA
   user and logs it on. The script deletes the answer file, which holds the
   password, from the VM after the first logon.
3. Installs the .NET 10 SDK over PowerShell Direct.
4. Runs Register-WpfQaMachine.ps1 with automatic logon and without automatic
   updates, and restarts the VM to log the QA user on.
5. Installs the MCP server with Install-WpfQaServer.ps1, which takes the
   checkpoint "wpf-qa-clean", unless -SkipServer is given.

If the script stops after it created the VM, run it again with -Resume.

The guest password is random. The script stores it as a PSCredential that only
the current Windows user can read (DPAPI), in
%LOCALAPPDATA%\WpfToolsMcp\vms\<VmName>.

.EXAMPLE
./scripts/vm/New-WpfQaHyperVVm.ps1 -IsoPath D:\iso\Win11_Enterprise_Eval.iso -VmDirectory D:\VMs\wpf-qa-hv
#>
[CmdletBinding()]
param(
    [string] $IsoPath,
    [ValidateRange(1, 99)] [int] $ImageIndex = 1,
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$')] [string] $VmName = 'wpf-qa-hv',
    [string] $VmDirectory,
    [string] $SwitchName = 'Default Switch',
    [ValidateRange(2, 64)] [int] $CpuCount = 4,
    [ValidateRange(4096, 262144)] [int] $MemoryMB = 8192,
    [ValidateRange(64, 2048)] [int] $DiskGB = 80,
    [ValidatePattern('^[A-Za-z][A-Za-z0-9_-]{0,19}$')] [string] $UserName = 'qa',
    [ValidatePattern('^[A-Za-z0-9-]{1,15}$')] [string] $ComputerName = 'WPF-QA-HV',
    [string] $UILanguage = 'en-US',
    [string] $InputLocale,
    [string] $UserLocale,
    [string] $TimeZone,
    [ValidateRange(800, 7680)] [int] $ScreenWidth = 1920,
    [ValidateRange(600, 4320)] [int] $ScreenHeight = 1080,
    [string] $SshKeyPath = (Join-Path $HOME '.ssh\wpf-tools-qa_ed25519'),
    [ValidateRange(5, 240)] [int] $InstallTimeoutMinutes = 60,
    [string] $ServerDirectory,
    [switch] $SkipServer,
    [switch] $Resume
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandArgumentPassing = 'Standard'
. (Join-Path $PSScriptRoot 'WpfQaVm.Common.ps1')

$stateDir = Get-QaVmStateDirectory $VmName
$credentialPath = Join-Path $stateDir 'guest-credential.xml'

function New-UnattendXml([string] $Password) {
    $e = @{
        UILanguage = ConvertTo-XmlText $UILanguage
        InputLocale = ConvertTo-XmlText $InputLocale
        UserLocale = ConvertTo-XmlText $UserLocale
        TimeZone = ConvertTo-XmlText $TimeZone
        ComputerName = ConvertTo-XmlText $ComputerName
        UserName = ConvertTo-XmlText $UserName
        Password = ConvertTo-XmlText $Password
    }
    $component = 'processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS"'

    return @"
<?xml version="1.0" encoding="utf-8"?>
<unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
  <settings pass="specialize">
    <component name="Microsoft-Windows-Shell-Setup" $component>
      <ComputerName>$($e.ComputerName)</ComputerName>
      <TimeZone>$($e.TimeZone)</TimeZone>
    </component>
  </settings>
  <settings pass="oobeSystem">
    <component name="Microsoft-Windows-International-Core" $component>
      <InputLocale>$($e.InputLocale)</InputLocale>
      <SystemLocale>$($e.UILanguage)</SystemLocale>
      <UILanguage>$($e.UILanguage)</UILanguage>
      <UserLocale>$($e.UserLocale)</UserLocale>
    </component>
    <component name="Microsoft-Windows-Shell-Setup" $component>
      <OOBE>
        <HideEULAPage>true</HideEULAPage>
        <HideOEMRegistrationScreen>true</HideOEMRegistrationScreen>
        <HideOnlineAccountScreens>true</HideOnlineAccountScreens>
        <HideLocalAccountScreen>true</HideLocalAccountScreen>
        <HideWirelessSetupInOOBE>true</HideWirelessSetupInOOBE>
        <ProtectYourPC>3</ProtectYourPC>
      </OOBE>
      <UserAccounts>
        <LocalAccounts>
          <LocalAccount wcm:action="add">
            <Name>$($e.UserName)</Name>
            <Group>Administrators</Group>
            <Password><Value>$($e.Password)</Value><PlainText>true</PlainText></Password>
          </LocalAccount>
        </LocalAccounts>
      </UserAccounts>
      <AutoLogon>
        <Username>$($e.UserName)</Username>
        <Enabled>true</Enabled>
        <LogonCount>5</LogonCount>
        <Password><Value>$($e.Password)</Value><PlainText>true</PlainText></Password>
      </AutoLogon>
    </component>
  </settings>
</unattend>
"@
}

# Creates a bootable UEFI disk from the Windows image in the ISO. Removes the
# disk file again if a step fails.
function New-WindowsDisk([string] $VhdPath, [string] $Unattend) {
    $isoMounted = $false
    $vhdCreated = $false
    $complete = $false
    try {
        $iso = Mount-DiskImage -ImagePath $IsoPath -Access ReadOnly -PassThru
        $isoMounted = $true
        $sources = "$(($iso | Get-Volume).DriveLetter):\sources"
        $wim = @('install.wim', 'install.esd') | ForEach-Object { Join-Path $sources $_ } |
            Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        if (-not $wim) { throw "The ISO '$IsoPath' has no sources\install.wim or install.esd." }
        $images = @(Get-WindowsImage -ImagePath $wim)
        $image = $images | Where-Object ImageIndex -eq $ImageIndex
        if (-not $image) {
            throw "The ISO has no image $ImageIndex. Images: $(($images | ForEach-Object { "$($_.ImageIndex) = $($_.ImageName)" }) -join ', ')."
        }

        $null = New-VHD -Path $VhdPath -Dynamic -SizeBytes ($DiskGB * 1GB)
        $vhdCreated = $true
        $disk = Get-Disk -Number (Mount-VHD -Path $VhdPath -Passthru).DiskNumber
        # The next steps erase the disk, so make sure that it is the new one.
        if ($disk.PartitionStyle -ne 'RAW' -or $disk.Location -ne $VhdPath) {
            throw "Disk $($disk.Number) ($($disk.Location)) is not the new virtual disk '$VhdPath'."
        }

        # Format each partition before it gets a drive letter; otherwise
        # Explorer asks to format it.
        $null = Initialize-Disk -Number $disk.Number -PartitionStyle GPT -PassThru
        $system = New-Partition -DiskNumber $disk.Number -Size 260MB
        $null = $system | Format-Volume -FileSystem FAT32 -NewFileSystemLabel 'System' -Confirm:$false
        $system | Set-Partition -GptType '{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}'
        $system | Add-PartitionAccessPath -AssignDriveLetter
        $windows = New-Partition -DiskNumber $disk.Number -UseMaximumSize
        $null = $windows | Format-Volume -FileSystem NTFS -NewFileSystemLabel 'Windows' -Confirm:$false
        $windows | Add-PartitionAccessPath -AssignDriveLetter
        $systemLetter = (Get-Partition -DiskNumber $disk.Number -PartitionNumber $system.PartitionNumber).DriveLetter
        $windowsLetter = (Get-Partition -DiskNumber $disk.Number -PartitionNumber $windows.PartitionNumber).DriveLetter
        if (-not $systemLetter -or -not $windowsLetter) { throw 'The partitions of the virtual disk got no drive letters.' }

        Write-Step "Applying '$($image.ImageName)' to the virtual disk. This takes some minutes"
        $null = Expand-WindowsImage -ImagePath $wim -Index $ImageIndex -ApplyPath "$($windowsLetter):\"
        # Use bcdboot.exe of the host: code integrity on the host can block the one
        # in the image, because the host does not have the catalogs of its files.
        $null = Invoke-Tool (Join-Path $env:SystemRoot 'System32\bcdboot.exe') @("$($windowsLetter):\Windows", '/s', "$($systemLetter):", '/f', 'UEFI')

        $panther = "$($windowsLetter):\Windows\Panther"
        New-Item -ItemType Directory -Force -Path $panther | Out-Null
        Set-Content -LiteralPath (Join-Path $panther 'unattend.xml') -Value $Unattend -Encoding utf8NoBOM
        $complete = $true
    }
    finally {
        if ($vhdCreated) {
            if ((Get-VHD -Path $VhdPath).Attached) { Dismount-VHD -Path $VhdPath }
            if (-not $complete) { Remove-Item -LiteralPath $VhdPath -Force }
        }
        if ($isoMounted) { $null = Dismount-DiskImage -ImagePath $IsoPath }
    }
}

# Waits for the desktop of the QA user, which the answer file logs on. The setup
# state in the registry is not enough: it reports a complete setup while the
# first-run experience still installs updates, after which it restarts Windows.
# Windows restarts during its first start, so connection errors are normal here.
function Wait-FirstDesktop([pscredential] $Credential) {
    $state = @{ Problem = 'no answer yet' }
    try {
        Wait-Until {
            try {
                $owners = @(Invoke-Command -VMName $VmName -Credential $Credential -ErrorAction Stop -ScriptBlock {
                    Get-Process -Name explorer -IncludeUserName -ErrorAction SilentlyContinue | ForEach-Object { $_.UserName }
                })
                $state.Problem = "desktops of: $($owners -join ', ')"
                $owners -contains $Credential.UserName
            }
            catch {
                $state.Problem = $_.Exception.Message
                $false
            }
        } ([TimeSpan]::FromMinutes($InstallTimeoutMinutes)) "the first logon of the QA user in the VM '$VmName'" 10
    }
    catch {
        throw "$($_.Exception.Message) Last result: $($state.Problem)"
    }
}

# ---------------------------------------------------------------------------

Assert-HyperVModule
if (-not (Test-QaElevated)) { throw 'Run this script in an elevated PowerShell. It creates a virtual disk and uses PowerShell Direct.' }

$snoopLauncher = if ($ServerDirectory) { Join-Path $ServerDirectory 'snoop\Snoop.InjectorLauncher.x64.exe' }
    else { Join-Path $PSScriptRoot '..\..\references\snoopwpf\bin\Release\Snoop.InjectorLauncher.x64.exe' }
if (-not $SkipServer -and -not (Test-Path -LiteralPath $snoopLauncher)) {
    throw 'The MCP server for the VM needs the Snoop injector. Run scripts/build-snoop.ps1 -Configuration Release first, or use -SkipServer.'
}

# Get-VM -Name throws when no VM matches, so filter the list instead.
$existing = Get-VM | Where-Object Name -eq $VmName
if (-not $Resume) {
    if (-not $IsoPath) { throw 'Specify -IsoPath, the path to a Windows 11 ISO.' }
    $IsoPath = [IO.Path]::GetFullPath($IsoPath)
    if (-not (Test-Path -LiteralPath $IsoPath)) { throw "The ISO '$IsoPath' was not found." }
    if ($existing) { throw "A Hyper-V VM named '$VmName' exists already. Choose another -VmName, delete the VM, or use -Resume." }
    if (Test-Path -LiteralPath (Join-Path $stateDir 'vm.json')) { throw "A QA machine named '$VmName' is registered already. Choose another -VmName, or delete '$stateDir'." }
    $null = Get-VMSwitch -Name $SwitchName

    if (-not $VmDirectory) { $VmDirectory = Join-Path (Get-VMHost).VirtualMachinePath $VmName }
    $VmDirectory = [IO.Path]::GetFullPath($VmDirectory)
    if ((Test-Path -LiteralPath $VmDirectory) -and (Get-ChildItem -LiteralPath $VmDirectory -Force | Select-Object -First 1)) {
        throw "The VM directory '$VmDirectory' is not empty. Choose another -VmDirectory, or delete the old VM."
    }

    if (-not $InputLocale) { $InputLocale = Get-DefaultInputLocale }
    if (-not $UserLocale) { $UserLocale = (Get-Culture).Name }
    if (-not $TimeZone) { $TimeZone = (Get-TimeZone).Id }

    $password = New-GuestPassword
    $credential = [pscredential]::new("$ComputerName\$UserName", (ConvertTo-SecureString $password -AsPlainText -Force))
    New-Item -ItemType Directory -Force -Path $stateDir, $VmDirectory | Out-Null
    $credential | Export-Clixml -LiteralPath $credentialPath

    Write-Step "Creating the virtual disk in $VmDirectory"
    $vhdPath = Join-Path $VmDirectory "$VmName.vhdx"
    New-WindowsDisk $vhdPath (New-UnattendXml $password)

    Write-Step "Creating the VM '$VmName'"
    $null = New-VM -Name $VmName -Generation 2 -MemoryStartupBytes ($MemoryMB * 1MB) -VHDPath $vhdPath -SwitchName $SwitchName -Path $VmDirectory
    Set-VM -Name $VmName -ProcessorCount $CpuCount -StaticMemory -CheckpointType Standard -AutomaticCheckpointsEnabled $false
    Set-VMVideo -VMName $VmName -ResolutionType Single -HorizontalResolution $ScreenWidth -VerticalResolution $ScreenHeight
}
else {
    if (-not $existing) { throw "No Hyper-V VM named '$VmName' was found." }
    if (-not (Test-Path -LiteralPath $credentialPath)) { throw "The guest credential '$credentialPath' was not found." }
    $credential = Import-Clixml -LiteralPath $credentialPath
}

Start-HyperVVm $VmName
Write-Step 'Waiting for the first start of Windows to finish. Windows can install updates first, which takes 10 minutes or more'
Wait-FirstDesktop $credential

$sdk = Get-SdkInstaller
$session = New-PSSession -VMName $VmName -Credential $credential
try {
    Invoke-Command -Session $session -ScriptBlock {
        Remove-Item -LiteralPath "$env:SystemRoot\Panther\unattend.xml" -Force -ErrorAction SilentlyContinue
        if (Test-Path -LiteralPath "$env:SystemRoot\Panther\unattend.xml") { throw 'The answer file with the password could not be deleted.' }
    }

    $hasSdk = Invoke-Command -Session $session -ScriptBlock { Test-Path -Path "$env:ProgramFiles\dotnet\sdk\10.*" }
    if (-not $hasSdk) {
        Write-Step 'Installing the .NET 10 SDK in the VM'
        $setupDir = 'C:\Program Files\WpfToolsMcp\setup'
        Reset-QaDirectFolder $session $setupDir
        $guestInstaller = Join-Path $setupDir 'dotnet-sdk-win-x64.exe'
        Copy-Item -ToSession $session -LiteralPath $sdk -Destination $guestInstaller -Force
        Invoke-Command -Session $session -ArgumentList $guestInstaller, $setupDir -ScriptBlock {
            param($path, $dir)
            try {
                $signature = Get-AuthenticodeSignature -FilePath $path
                if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '(^|,\s*)O=Microsoft Corporation(,|$)') {
                    throw "The .NET SDK installer failed Microsoft signature verification ($($signature.Status))."
                }

                $process = Start-Process -FilePath $path -ArgumentList '/install /quiet /norestart' -Wait -PassThru
                if ($process.ExitCode -notin 0, 3010) { throw "The .NET SDK installer exited with code $($process.ExitCode)." }
            }
            finally {
                Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
    }
}
finally {
    Remove-PSSession $session
}

& (Join-Path $PSScriptRoot 'Register-WpfQaMachine.ps1') -HyperVVmName $VmName -Name $VmName -Credential $credential `
    -SshKeyPath $SshKeyPath -AutoLogon -DisableAutomaticUpdates

Write-Step 'Restarting the VM to log the QA user on'
Restart-VM -Name $VmName -Type Reboot -Force -Wait -For Heartbeat -Timeout 600

if (-not $SkipServer) {
    $serverArguments = @{ VmName = $VmName }
    if ($ServerDirectory) { $serverArguments.ServerDirectory = $ServerDirectory }
    & (Join-Path $PSScriptRoot 'Install-WpfQaServer.ps1') @serverArguments
}

Write-Step "The Hyper-V QA VM '$VmName' is ready."
Write-Host "  Password:   (Import-Clixml '$credentialPath').GetNetworkCredential().Password"
Write-Host "  Watch:      vmconnect.exe localhost $VmName (use a basic session)"
