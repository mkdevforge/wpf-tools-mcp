# Helpers shared by the QA machine scripts. Dot-source this file; the functions
# that call vmrun use $vmware from Find-VMware in the caller's scope.
#
# A QA machine is one of these kinds (the "kind" value in vm.json):
# - vmware: a VM that New-WpfQaVm.ps1 created in VMware Workstation,
# - hyperv: a local Hyper-V VM, created with New-WpfQaHyperVVm.ps1 or registered
#   with Register-WpfQaMachine.ps1,
# - remote: any other Windows machine that the host reaches over the network,
#   registered with Register-WpfQaMachine.ps1.

function Write-Step([string] $Message) {
    Write-Host "[$(Get-Date -Format HH:mm:ss)] $Message"
}

function Get-QaVmStateDirectory([string] $VmName) {
    if ($VmName -notmatch '^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$') {
        throw "QA machine name '$VmName' is not valid. Use letters, digits, '-', '_', or '.' (starting with a letter or digit)."
    }

    Join-Path $env:LOCALAPPDATA "WpfToolsMcp\vms\$VmName"
}

function Assert-QaHostAddress([string] $Address) {
    if ([string]::IsNullOrWhiteSpace($Address) -or $Address.StartsWith('-') -or $Address -match '[\s\x00-\x1F]') {
        throw "Machine address '$Address' is not valid."
    }

    $parsedIp = $null
    if ([Net.IPAddress]::TryParse($Address.Trim('[', ']'), [ref]$parsedIp)) {
        return
    }

    if ($Address -notmatch '^[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*\.?$') {
        throw "Machine address '$Address' is not a valid IP address or host name."
    }
}

function Resolve-QaExecutableFromPath([string] $ExecutableName) {
    $pathEnv = $env:PATH
    if ($pathEnv) {
        foreach ($entry in ($pathEnv -split ';')) {
            $trimmed = $entry.Trim().Trim('"')
            if (-not $trimmed -or $trimmed -eq '.') { continue }
            $candidate = Join-Path $trimmed $ExecutableName
            if (Test-Path -LiteralPath $candidate -PathType Leaf) {
                return $candidate
            }
        }
    }

    throw "Required executable '$ExecutableName' was not found on PATH."
}

function Read-QaMachineInfo([string] $VmName) {
    $path = Join-Path (Get-QaVmStateDirectory $VmName) 'vm.json'
    if (-not (Test-Path -LiteralPath $path)) {
        throw "No QA machine named '$VmName' was found. Set up your own machine with ""wpf-tools-mcp vm setup"", create a VM with New-WpfQaVm.ps1 (VMware) or New-WpfQaHyperVVm.ps1 (Hyper-V), or register an existing Hyper-V VM or another machine with Register-WpfQaMachine.ps1."
    }

    $info = Get-Content -Raw -LiteralPath $path | ConvertFrom-Json
    if (-not $info.PSObject.Properties['kind']) {
        # vm.json files from before Hyper-V support describe VMware VMs.
        $info | Add-Member -NotePropertyName kind -NotePropertyValue 'vmware'
    }

    return $info
}

function Save-QaMachineInfo([pscustomobject] $Info) {
    $path = Join-Path (Get-QaVmStateDirectory $Info.vmName) 'vm.json'
    $Info | ConvertTo-Json | Set-Content -LiteralPath $path -Encoding utf8NoBOM
}

function Set-QaInfoValue([pscustomobject] $Info, [string] $Name, $Value) {
    $Info | Add-Member -NotePropertyName $Name -NotePropertyValue $Value -Force
}

function Get-QaInfoValue([pscustomobject] $Info, [string] $Name) {
    if ($Info.PSObject.Properties[$Name]) { return $Info.$Name }
    return $null
}

# Returns the vmLease of get_server_environment if another MCP client uses the machine, otherwise $null.
# Since preview.32, the server reports a free machine as "held: false". An older server leaves out
# vmLease when the machine is free, and its vmLease has no "held" value.
function Get-QaOtherLeaseHolder([pscustomobject] $Environment) {
    $lease = Get-QaInfoValue $Environment 'vmLease'
    if (-not $lease) { return $null }
    $held = if ($lease.PSObject.Properties['held']) { [bool] $lease.held } else { $true }
    if ($held -and -not [bool] (Get-QaInfoValue $lease 'heldByYou')) { return $lease }
    return $null
}

function Test-QaElevated {
    $principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# Returns the credential of the QA user: from -CredentialFile, from the
# environment, from an earlier setup, or from a prompt.
function Get-QaCredential([string] $File, [string] $SavedPath, [bool] $AskPassword, [string] $Message) {
    if ($File) {
        $credential = Import-Clixml -LiteralPath $File
        if ($credential -isnot [pscredential]) { throw "'$File' holds no credential. Create it with: Get-Credential | Export-Clixml <file>" }
        return $credential
    }

    if (-not $AskPassword) {
        if ($env:WPF_QA_USER -and $env:WPF_QA_PASSWORD) {
            return [pscredential]::new($env:WPF_QA_USER, (ConvertTo-SecureString $env:WPF_QA_PASSWORD -AsPlainText -Force))
        }
        if (Test-Path -LiteralPath $SavedPath) { return Import-Clixml -LiteralPath $SavedPath }
    }

    if ([Console]::IsInputRedirected -or -not [Environment]::UserInteractive) {
        throw 'Setup needs the user name and password of the QA user, and nobody can type them here. Run the command in a PowerShell window, set the environment variables WPF_QA_USER and WPF_QA_PASSWORD, or use --credential-file with a file from "Get-Credential | Export-Clixml <file>".'
    }

    $credential = Get-Credential -Message $Message
    if (-not $credential) { throw 'A credential for the QA user is required.' }
    return $credential
}

function Get-QaSshPublicKey([string] $KeyPath) {
    if (-not (Test-Path -LiteralPath $KeyPath)) {
        Write-Step "Creating SSH key $KeyPath"
        New-Item -ItemType Directory -Force -Path (Split-Path $KeyPath) | Out-Null
        & ssh-keygen -t ed25519 -f $KeyPath -N '' -C "wpf-tools-mcp-qa@$env:COMPUTERNAME" | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "ssh-keygen failed with exit code $LASTEXITCODE." }
    }

    $public = "$KeyPath.pub"
    if (-not (Test-Path -LiteralPath $public)) {
        throw "The public key '$public' was not found."
    }

    return (Get-Content -Raw -LiteralPath $public).Trim()
}

# Joins arguments into one command line with the quoting rules of the
# Microsoft C runtime, which ssh.exe and most Windows programs use.
function ConvertTo-QaCommandLine([string[]] $Arguments) {
    $quoted = foreach ($argument in $Arguments) {
        if ($argument -and $argument -notmatch '[\s"]') { $argument; continue }
        # Double the backslashes before a quote and before the closing quote.
        $escaped = [regex]::Replace($argument, '(\\*)"', { param($m) $m.Groups[1].Value * 2 + '\"' })
        $escaped = [regex]::Replace($escaped, '(\\+)$', { param($m) $m.Groups[1].Value * 2 })
        '"' + $escaped + '"'
    }
    return $quoted -join ' '
}

function Wait-Until([scriptblock] $Condition, [TimeSpan] $Timeout, [string] $Description, [int] $IntervalSeconds = 15) {
    $deadline = (Get-Date) + $Timeout
    while (-not (& $Condition)) {
        if ((Get-Date) -gt $deadline) {
            $duration = if ($Timeout.TotalMinutes -ge 1) { "$([int]$Timeout.TotalMinutes) minutes" } else { "$([int]$Timeout.TotalSeconds) seconds" }
            throw "Timed out after $duration while waiting for $Description."
        }

        Start-Sleep -Seconds $IntervalSeconds
    }
}

# ---------------------------------------------------------------------------
# New VMs (New-WpfQaVm.ps1 and New-WpfQaHyperVVm.ps1)

function Get-DefaultInputLocale {
    $tip = Get-WinUserLanguageList |
        ForEach-Object { $_.InputMethodTips } |
        Where-Object { $_ -match '^[0-9A-Fa-f]{4}:[0-9A-Fa-f]{8}$' } |
        Select-Object -First 1
    if ($tip) { return $tip }
    return '0409:00000409'
}

function New-GuestPassword {
    $alphabet = [char[]]'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'
    do {
        $bytes = [Security.Cryptography.RandomNumberGenerator]::GetBytes(24)
        $password = -join ($bytes | ForEach-Object { $alphabet[$_ % $alphabet.Length] })
    } until ($password -cmatch '[A-Z]' -and $password -cmatch '[a-z]' -and $password -match '[0-9]')
    return $password
}

function Get-SdkInstaller {
    $cacheDir = Join-Path $env:LOCALAPPDATA 'WpfToolsMcp\vm-cache'
    $sdkUrl = 'https://aka.ms/dotnet/10.0/dotnet-sdk-win-x64.exe'
    New-Item -ItemType Directory -Force -Path $cacheDir | Out-Null
    $path = Join-Path $cacheDir 'dotnet-sdk-10-win-x64.exe'
    $maxAge = [TimeSpan]::FromDays(30)
    if (-not (Test-Path $path) -or ((Get-Date) - (Get-Item $path).LastWriteTime) -gt $maxAge) {
        Write-Step "Downloading the .NET 10 SDK installer from $sdkUrl"
        $partial = "$path.partial"
        Invoke-WebRequest -Uri $sdkUrl -OutFile $partial -UseBasicParsing
        Move-Item -Force $partial $path
    }

    $signature = Get-AuthenticodeSignature -FilePath $path
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') {
        Remove-Item -Force $path
        throw "The .NET SDK installer signature is not a valid Microsoft signature ($($signature.Status)). The download was removed."
    }

    return $path
}

function ConvertTo-XmlText([string] $Value) {
    return [Security.SecurityElement]::Escape($Value)
}

# ---------------------------------------------------------------------------
# VMware Workstation

function Find-VMware {
    $candidates = @(
        (Join-Path $env:ProgramFiles 'VMware\VMware Workstation'),
        (Join-Path ${env:ProgramFiles(x86)} 'VMware\VMware Workstation')
    )
    $dir = $candidates | Where-Object { Test-Path (Join-Path $_ 'vmrun.exe') } | Select-Object -First 1
    if (-not $dir) {
        throw 'VMware Workstation was not found. Install VMware Workstation Pro first.'
    }

    $tools = Join-Path $dir 'windows.iso'
    if (-not (Test-Path $tools)) {
        throw "The VMware Tools ISO '$tools' was not found. Repair the VMware Workstation installation."
    }

    [pscustomobject]@{
        VmRun = Join-Path $dir 'vmrun.exe'
        VmCli = Join-Path $dir 'vmcli.exe'
        VDiskManager = Join-Path $dir 'vmware-vdiskmanager.exe'
        ToolsIso = $tools
    }
}

function Invoke-Tool([string] $FilePath, [string[]] $Arguments, [switch] $AllowFailure) {
    $output = & $FilePath @Arguments 2>&1 | ForEach-Object { "$_" }
    if ($LASTEXITCODE -ne 0 -and -not $AllowFailure) {
        throw "$(Split-Path $FilePath -Leaf) $($Arguments[0..1] -join ' ') failed with exit code $LASTEXITCODE`: $($output -join ' ')"
    }

    [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = @($output) }
}

function Test-VmRunning([string] $Vmx) {
    $list = (Invoke-Tool $vmware.VmRun @('-T', 'ws', 'list')).Output
    $full = [IO.Path]::GetFullPath($Vmx)
    return [bool]($list | Where-Object { $_.Trim() -ieq $full })
}

function Invoke-GuestVmRun([string] $Vmx, [pscredential] $Credential, [string[]] $Arguments, [switch] $AllowFailure) {
    $prefix = @('-T', 'ws', '-gu', $Credential.UserName, '-gp', $Credential.GetNetworkCredential().Password)
    return Invoke-Tool $vmware.VmRun ($prefix + $Arguments) -AllowFailure:$AllowFailure
}

# "getGuestIPAddress -wait" fails at once while VMware Tools is not running yet,
# for example during a guest restart, so retry. After some snapshot reverts,
# VMware keeps reporting that Tools is not running although the guest runs
# normally. Then the last known address is used if SSH answers there with the
# host key that known_hosts holds for it, which proves that it is the same guest.
function Get-GuestIpAddress([string] $Vmx, [TimeSpan] $Timeout = [TimeSpan]::FromMinutes(10), [pscustomobject] $Info) {
    $found = @{}
    $started = [Diagnostics.Stopwatch]::StartNew()
    $known = if ($Info) { Get-QaInfoValue $Info 'address' }
    Wait-Until {
        $result = Invoke-Tool $vmware.VmRun @('-T', 'ws', 'getGuestIPAddress', $Vmx, '-wait') -AllowFailure
        if ($result.ExitCode -eq 0) {
            $found.Value = ($result.Output | Select-Object -Last 1).Trim()
        }
        elseif ($known -and $started.Elapsed.TotalSeconds -ge 60 -and (Test-GuestSsh $Info $known -KnownHostOnly)) {
            Write-Step "VMware Tools does not report the guest address; using the last known address $known, which answers over SSH"
            $found.Value = $known
        }
        [bool]$found.Value
    } $Timeout 'the guest IP address from VMware Tools' 5
    return $found.Value
}

# ---------------------------------------------------------------------------
# Hyper-V

function Assert-HyperVModule {
    if (-not (Get-Command Get-VM -ErrorAction SilentlyContinue)) {
        throw 'The Hyper-V PowerShell module was not found. Turn on "Hyper-V Module for Windows PowerShell" in Windows Features.'
    }
}

# Administrators and the members of "Hyper-V Administrators" can manage VMs. The
# members of that group need no elevated PowerShell.
function Assert-HyperVAccess {
    Assert-HyperVModule
    try { $null = Get-VMHost -ErrorAction Stop }
    catch {
        throw "Hyper-V does not let this process manage VMs. Open PowerShell as administrator and run the same command. To use the command without administrator rights, add your account to the group 'Hyper-V Administrators', and log on again. Hyper-V: $($_.Exception.Message)"
    }
}

function Start-HyperVVm([string] $Name) {
    $vm = Get-VM -Name $Name -ErrorAction Stop
    switch ("$($vm.State)") {
        'Running' { return }
        'Paused' { Resume-VM -Name $Name -ErrorAction Stop }
        default { Start-VM -Name $Name -ErrorAction Stop }
    }
}

function Get-HyperVGuestIPv4([string] $Name, [TimeSpan] $Timeout = [TimeSpan]::FromMinutes(10)) {
    $found = @{}
    Wait-Until {
        $found.Value = Get-VMNetworkAdapter -VMName $Name -ErrorAction Stop |
            ForEach-Object { $_.IPAddresses } |
            Where-Object { $_ -match '^\d{1,3}(\.\d{1,3}){3}$' -and $_ -notlike '169.254.*' } |
            Select-Object -First 1
        [bool]$found.Value
    } $Timeout "an IPv4 address of the Hyper-V VM '$Name'. Check that its network adapter is connected and that the Key-Value Pair Exchange integration service runs" 5
    return $found.Value
}

# The address under which the host reaches the guest. On the Hyper-V Default
# Switch, the guest IP address can change when the host restarts; the name
# <computer>.mshome.net follows it, so it is used when it resolves to the guest.
function Get-HyperVGuestAddress([pscustomobject] $Info) {
    $fixed = Get-QaInfoValue $Info 'fixedAddress'
    if ($fixed) { return $fixed }

    $ip = Get-HyperVGuestIPv4 $Info.hyperVVmName
    $adapter = Get-VMNetworkAdapter -VMName $Info.hyperVVmName | Where-Object { $_.IPAddresses -contains $ip } | Select-Object -First 1
    $computerName = Get-QaInfoValue $Info 'computerName'
    if ($adapter -and $adapter.SwitchName -eq 'Default Switch' -and $computerName) {
        $name = "$computerName.mshome.net".ToLowerInvariant()
        try {
            $resolved = [Net.Dns]::GetHostAddresses($name) | ForEach-Object { $_.ToString() }
            if ($resolved -contains $ip) { return $name }
            Write-Warning "$name resolves to $($resolved -join ', '), not to the VM address $ip. Using $ip, which can change when the host restarts."
        }
        catch {
            Write-Warning "$name does not resolve ($($_.Exception.Message)). Using $ip, which can change when the host restarts."
        }
    }

    return $ip
}

# Replaces the checkpoint so that a failure never leaves the VM without one:
# 1. take the new checkpoint as "<Name> (new)",
# 2. rename the old checkpoints to "<Name> (old)",
# 3. rename the new checkpoint to <Name>; if this fails, restore the old names,
# 4. remove the old checkpoints.
# Returns the checkpoint type of the VM: only "Standard" checkpoints keep the
# running desktop.
function Save-HyperVCheckpoint([string] $VmName, [string] $Name) {
    $temporary = "$Name (new)"
    $previous = "$Name (old)"
    Get-HyperVCheckpoint $VmName $temporary | Remove-VMCheckpoint -Confirm:$false
    Get-HyperVCheckpoint $VmName $previous | Remove-VMCheckpoint -Confirm:$false

    # Get-VMCheckpoint can list a new checkpoint only some seconds after
    # Checkpoint-VM returns. Wait for it, so that the list of old checkpoints
    # is current.
    $new = Checkpoint-VM -Name $VmName -SnapshotName $temporary -Passthru -ErrorAction Stop
    Wait-Until { @(Get-VMCheckpoint -VMName $VmName -ErrorAction Stop | Where-Object Id -eq $new.Id).Count -gt 0 } `
        ([TimeSpan]::FromMinutes(2)) "Hyper-V to list the new checkpoint of '$VmName'" 1

    $old = @(Get-HyperVCheckpoint $VmName $Name | Where-Object Id -ne $new.Id)
    $old | Rename-VMCheckpoint -NewName $previous -ErrorAction Stop
    try {
        $new | Rename-VMCheckpoint -NewName $Name -ErrorAction Stop
    }
    catch {
        $old | Rename-VMCheckpoint -NewName $Name -ErrorAction Continue
        $new | Remove-VMCheckpoint -Confirm:$false -ErrorAction Continue
        throw
    }

    $old | Remove-VMCheckpoint -Confirm:$false -ErrorAction Stop
    return "$((Get-VM -Name $VmName).CheckpointType)"
}

# Get-VMCheckpoint -Name throws a terminating error when no checkpoint matches,
# even with -ErrorAction SilentlyContinue, so filter the list instead.
function Get-HyperVCheckpoint([string] $VmName, [string] $Name) {
    Get-VMCheckpoint -VMName $VmName -ErrorAction Stop | Where-Object Name -eq $Name
}

function Restore-HyperVCheckpoint([string] $VmName, [string] $Name) {
    $checkpoint = Get-HyperVCheckpoint $VmName $Name | Sort-Object CreationTime -Descending | Select-Object -First 1
    if (-not $checkpoint) { throw "The Hyper-V VM '$VmName' has no checkpoint '$Name'. Run Install-WpfQaServer.ps1 again to take it." }
    $checkpoint | Restore-VMCheckpoint -Confirm:$false -ErrorAction Stop
    # A standard checkpoint comes back saved, a production checkpoint powered off.
    Start-HyperVVm $VmName
}

# Lets host users without administrator rights connect to the Hyper-V socket of
# the MCP server. The ID is the Hyper-V template for port numbers.
# Only an administrator can change it, so a repeated setup leaves it unchanged.
function Get-QaHyperVSocketKey([int] $Port) {
    return "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Virtualization\GuestCommunicationServices\$('{0:x8}' -f $Port)-facb-11e6-bd58-64006a7986d3"
}

function Register-QaHyperVSocket([int] $Port) {
    $key = Get-QaHyperVSocketKey $Port
    if ((Test-Path -LiteralPath $key) -and (Get-ItemProperty -LiteralPath $key).ElementName) { return }
    if (-not (Test-QaElevated)) {
        throw 'The first setup on this computer registers the Hyper-V socket of the server, which needs administrator rights. Open PowerShell as administrator and run the same command. Later commands do not need these rights if your account is in the group "Hyper-V Administrators".'
    }
    if (-not (Test-Path -LiteralPath $key)) { $null = New-Item -Path $key }
    Set-ItemProperty -LiteralPath $key -Name 'ElementName' -Value 'WPF Tools MCP'
}

function Unregister-QaHyperVSocket([int] $Port) {
    $key = Get-QaHyperVSocketKey $Port
    if (-not (Test-Path -LiteralPath $key)) { return }
    if (Test-QaElevated) { Remove-Item -LiteralPath $key }
    else { Write-Warning "The registration of the Hyper-V socket stays, because only an administrator can remove it. It gives no access without a server in a VM. To remove it, run as administrator: Remove-Item -LiteralPath '$key'" }
}

# Opens a PowerShell Direct session, and waits while the VM starts.
function New-QaDirectSession([string] $VmName, [pscredential] $Credential, [TimeSpan] $Timeout) {
    $state = @{ Session = $null; Problem = $null }
    try {
        Wait-Until {
            try {
                $state.Session = New-PSSession -VMName $VmName -Credential $Credential -ErrorAction Stop
                return $true
            }
            catch {
                $state.Problem = $_.Exception.Message
                # A wrong password does not become correct.
                if ($state.Problem -match 'credential') { throw "The VM '$VmName' does not accept the user name or password of $($Credential.UserName). Run the command again with --ask-password." }
                return $false
            }
        } $Timeout "PowerShell Direct in the VM '$VmName'" 5
    }
    catch {
        throw "$($_.Exception.Message)$(if ($state.Problem -and $state.Problem -notmatch 'credential') { " Last result: $($state.Problem)" })"
    }

    return $state.Session
}

# Creates an empty folder in the VM that only administrators can change.
function Reset-QaDirectFolder([System.Management.Automation.Runspaces.PSSession] $Session, [string] $Directory) {
    Invoke-Command -Session $Session {
        param($directory)
        $ErrorActionPreference = 'Stop'
        if (Test-Path -LiteralPath $directory) { Remove-Item -LiteralPath $directory -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $directory | Out-Null
        icacls.exe $directory /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null
        if ($LASTEXITCODE) { throw "icacls failed on '$directory'." }
    } -ArgumentList $Directory
}

# Copies a folder to the VM, file by file, so that an error names the file.
function Copy-QaDirectFolder([System.Management.Automation.Runspaces.PSSession] $Session, [string] $Source, [string] $Destination) {
    $files = @(Get-ChildItem -LiteralPath $Source -Recurse -File -Force | ForEach-Object {
        [pscustomobject]@{ Path = $_.FullName; Target = Join-Path $Destination ([IO.Path]::GetRelativePath($Source, $_.FullName)) }
    })
    Invoke-Command -Session $Session {
        param([string[]] $directories)
        $directories | ForEach-Object { New-Item -ItemType Directory -Force -Path $_ -ErrorAction Stop | Out-Null }
    } -ArgumentList (, @($files | ForEach-Object { Split-Path $_.Target } | Sort-Object -Unique))
    foreach ($file in $files) {
        try { Copy-Item -ToSession $Session -LiteralPath $file.Path -Destination $file.Target -Force }
        catch { throw "Windows could not copy '$($file.Path)' to the VM: $($_.Exception.Message) If an antivirus program blocked the file, allow it there." }
    }
}

# Runs the -AppSetup script until it needs no more restarts of Windows. $Run runs
# it once and returns the exit code, and $Restart restarts Windows.
function Invoke-QaAppSetup([string] $Path, [scriptblock] $Run, [scriptblock] $Restart) {
    $maxRestarts = 3
    $file = Split-Path $Path -Leaf
    for ($restarts = 0; ; $restarts++) {
        Write-Step "Running $file on the machine"
        if ((& $Run) -ne 3010) { return }
        if ($restarts -eq $maxRestarts) {
            throw "$file still asks for a restart (exit code 3010) after $maxRestarts restarts. It runs again after each restart, and must return 0 when nothing is left to do."
        }
        & $Restart
    }
}

# Runs a script file in the VM, shows its output, and returns its exit code: 0,
# or 3010 if Windows must restart. -LogPath also saves the output.
function Invoke-QaDirectScript([System.Management.Automation.Runspaces.PSSession] $Session, [string] $Path, [string] $Directory, [string] $LogPath) {
    $file = Split-Path $Path -Leaf
    Copy-Item -ToSession $Session -LiteralPath $Path -Destination "$Directory\$file" -Force
    Invoke-Command -Session $Session {
        param($path)
        & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $path 2>&1 | ForEach-Object { "$_" }
        $global:qaExitCode = $LASTEXITCODE
    } -ArgumentList "$Directory\$file" | ForEach-Object {
        Write-Host "    $_"
        if ($LogPath) { Add-Content -LiteralPath $LogPath -Value $_ -Encoding utf8NoBOM }
    }
    $code = Invoke-Command -Session $Session { $global:qaExitCode }
    if ($code -notin 0, 3010) { throw "$file failed in the VM with exit code $code." }
    return $code
}

# Restarts Windows in the VM and returns a new session. The boot time proves the
# restart.
function Restart-QaDirectGuest(
    [System.Management.Automation.Runspaces.PSSession] $Session,
    [string] $VmName,
    [pscredential] $Credential,
    [TimeSpan] $Timeout) {
    $bootTime = { (Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime().ToString('o') }
    $before = Invoke-Command -Session $Session $bootTime
    Write-Step "Restarting Windows in '$VmName'"
    Invoke-Command -Session $Session { shutdown.exe /r /t 2 /f /d p:4:1 /c 'WPF Tools MCP QA' }
    Remove-PSSession $Session
    $state = @{ Session = $null }
    Wait-Until {
        $state.Session = $null
        try {
            $state.Session = New-PSSession -VMName $VmName -Credential $Credential -ErrorAction Stop
            if ((Invoke-Command -Session $state.Session $bootTime -ErrorAction Stop) -ne $before) { return $true }
        }
        catch {
            Write-Verbose "PowerShell Direct: $($_.Exception.Message)"
        }

        if ($state.Session) { Remove-PSSession $state.Session }
        return $false
    } $Timeout "Windows in '$VmName' to restart" 3
    return $state.Session
}

# Downloads the installer of a .NET 10 runtime to this computer.
function Get-QaRuntimeInstaller([string] $Runtime) {
    $known = @{
        'Microsoft.WindowsDesktop.App' = 'windowsdesktop-runtime-win-x64.exe'
        'Microsoft.AspNetCore.App' = 'aspnetcore-runtime-win-x64.exe'
    }
    if (-not $known.ContainsKey($Runtime)) {
        throw "Unsupported .NET runtime '$Runtime'."
    }

    $file = $known[$Runtime]
    $cache = Join-Path $env:LOCALAPPDATA 'WpfToolsMcp\vm-cache'
    New-Item -ItemType Directory -Force -Path $cache | Out-Null
    $path = Join-Path $cache "10-$file"
    if (-not (Test-Path -LiteralPath $path) -or ((Get-Date) - (Get-Item -LiteralPath $path).LastWriteTime).TotalDays -gt 30) {
        Write-Step "Downloading $file"
        Invoke-WebRequest -Uri "https://aka.ms/dotnet/10.0/$file" -OutFile "$path.partial"
        $signature = Get-AuthenticodeSignature -FilePath "$path.partial"
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '(^|,\s*)O=Microsoft Corporation(,|$)') {
            Remove-Item -LiteralPath "$path.partial" -Force -ErrorAction SilentlyContinue
            throw "The downloaded $file installer has no valid Microsoft signature ($($signature.Status))."
        }

        Move-Item -LiteralPath "$path.partial" -Destination $path -Force
    }
    else {
        $signature = Get-AuthenticodeSignature -FilePath $path
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '(^|,\s*)O=Microsoft Corporation(,|$)') {
            Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
            throw "The cached $file installer failed Microsoft signature verification ($($signature.Status)) and was removed. Re-run setup to download a fresh copy."
        }
    }

    # guest/Install-Runtimes.ps1 also verifies the signature before it runs the file.
    return $path
}

# ---------------------------------------------------------------------------
# SSH

function Get-QaAccountName([pscustomobject] $Info) {
    $domain = Get-QaInfoValue $Info 'domain'
    if ($domain) { return "$domain\$($Info.userName)" }
    return $Info.userName
}

# Local accounts log on over SSH with the bare user name, domain accounts as DOMAIN\user.
function Get-QaSshUser([pscustomobject] $Info) {
    $domain = Get-QaInfoValue $Info 'domain'
    $computerName = Get-QaInfoValue $Info 'computerName'
    if ($domain -and $domain -ne $computerName) { return "$domain\$($Info.userName)" }
    return $Info.userName
}

# -KnownHostOnly accepts only a host key that known_hosts already holds for the
# address, which proves that the address belongs to the same machine.
# The ServerAlive options end a connection to a machine that restarted. Without
# them, ssh can wait for hours.
function Get-SshArguments([pscustomobject] $Info, [switch] $KnownHostOnly) {
    $hostKeyChecking = if ($KnownHostOnly) { 'yes' } else { 'accept-new' }
    @('-i', $Info.sshKeyPath, '-o', "UserKnownHostsFile=`"$($Info.knownHostsPath)`"", '-o', "StrictHostKeyChecking=$hostKeyChecking",
        '-o', 'BatchMode=yes', '-o', 'ConnectTimeout=15', '-o', 'ServerAliveInterval=10', '-o', 'ServerAliveCountMax=3', '-o', 'LogLevel=ERROR', '-o', "User=$(Get-QaSshUser $Info)")
}

# Runs a PowerShell command in the guest. The command goes Base64-encoded to
# Windows PowerShell, so it works whatever the default shell of the guest's
# OpenSSH server is, and needs no quoting for cmd.exe.
# -InputText goes to the standard input of the command, for secrets that must
# not appear on a command line.
function Invoke-GuestSsh([pscustomobject] $Info, [string] $Address, [string] $Command, [switch] $KnownHostOnly, [string] $InputText) {
    Assert-QaHostAddress $Address
    $script = "`$ProgressPreference = 'SilentlyContinue'; $Command"
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($script))
    $sshArgs = (Get-SshArguments $Info -KnownHostOnly:$KnownHostOnly) + @('--', $Address, "powershell.exe -NoProfile -NonInteractive -EncodedCommand $encoded")
    $sshExe = Resolve-QaExecutableFromPath 'ssh.exe'
    $output = if ($PSBoundParameters.ContainsKey('InputText')) {
        $InputText | & $sshExe @sshArgs 2>&1 | ForEach-Object { "$_" }
    }
    else {
        & $sshExe @sshArgs 2>&1 | ForEach-Object { "$_" }
    }
    if ($LASTEXITCODE -ne 0) {
        throw "SSH command failed with exit code $LASTEXITCODE`: $($output -join [Environment]::NewLine)"
    }

    return $output
}

function Test-GuestSsh([pscustomobject] $Info, [string] $Address, [switch] $KnownHostOnly) {
    try {
        $null = Invoke-GuestSsh $Info $Address 'exit 0' -KnownHostOnly:$KnownHostOnly
        return $true
    }
    catch {
        return $false
    }
}

function Copy-ToGuest([pscustomobject] $Info, [string] $Address, [string[]] $Sources, [string] $GuestDirectory) {
    Assert-QaHostAddress $Address
    $scpExe = Resolve-QaExecutableFromPath 'scp.exe'
    $scpArgs = (Get-SshArguments $Info) + @('-r', '-q', '--') + $Sources + @("$Address`:$($GuestDirectory -replace '\\', '/')")
    $output = & $scpExe @scpArgs 2>&1 | ForEach-Object { "$_" }
    if ($LASTEXITCODE -ne 0) {
        throw "Copying to the guest failed with exit code $LASTEXITCODE`: $($output -join ' ')"
    }
}

# Waits until a user desktop (explorer.exe outside session 0) runs in the guest.
function Wait-GuestDesktop([pscustomobject] $Info, [string] $Address, [TimeSpan] $Timeout) {
    Wait-Until {
        try {
            $count = Invoke-GuestSsh $Info $Address '@(Get-Process explorer -ErrorAction SilentlyContinue | Where-Object SessionId -ne 0).Count'
            [int]($count | Select-Object -Last 1) -gt 0
        }
        catch {
            $false
        }
    } $Timeout "a logged-on desktop in $Address. Log on as $(Get-QaAccountName $Info) in the machine, or turn on automatic logon with Register-WpfQaMachine.ps1 -AutoLogon" 5
}

function Get-GuestBootTime([pscustomobject] $Info, [string] $Address) {
    $value = Invoke-GuestSsh $Info $Address '(Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime().ToString("o")'
    return ($value | Select-Object -Last 1).Trim()
}

# Restarts Windows and waits until it has started again. The boot time proves
# the restart, so that the readiness check never sees the server of the old boot.
# $GetAddress returns the current address, which can change with the restart.
function Restart-QaGuest([pscustomobject] $Info, [TimeSpan] $RestartTimeout, [scriptblock] $GetAddress) {
    $address = & $GetAddress
    Wait-Until { Test-GuestSsh $Info $address } $RestartTimeout "SSH on $address" 3
    $before = Get-GuestBootTime $Info $address
    Write-Step "Restarting Windows on $address"
    try {
        $null = Invoke-GuestSsh $Info $address 'shutdown.exe /r /t 0 /f /d p:4:1 /c "WPF Tools MCP QA reset"'
    }
    catch {
        # The SSH connection can drop before shutdown.exe reports success; the
        # boot time below shows whether the restart happened.
        Write-Verbose "shutdown.exe over SSH: $($_.Exception.Message)"
    }

    Wait-Until {
        try {
            $current = Get-GuestBootTime $Info (& $GetAddress)
            $current -and $current -ne $before
        }
        catch {
            $false
        }
    } $RestartTimeout "Windows on $address to restart" 5
}

# Opens a connection to the server. A server that listens only on the guest
# loopback address is reached through an SSH tunnel; stop it with
# Close-QaServerConnection.
function Open-QaServerConnection([pscustomobject] $Info, [string] $Address, [int] $Port, [string] $Listen) {
    if ($Listen -ne 'Loopback') {
        return [pscustomobject]@{ Url = [Uri]"http://$($Address):$Port/mcp"; Tunnel = $null }
    }

    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $localPort = $listener.LocalEndpoint.Port
    $listener.Stop()

    Assert-QaHostAddress $Address
    $sshExe = Resolve-QaExecutableFromPath 'ssh.exe'
    $sshArgs = (Get-SshArguments $Info -KnownHostOnly) + @('-N', '-o', 'ExitOnForwardFailure=yes', '-L', "$($localPort):127.0.0.1:$Port", '--', $Address)
    # Start-Process joins an argument array without quotes, so quote it here.
    $tunnel = Start-Process $sshExe -ArgumentList (ConvertTo-QaCommandLine $sshArgs) -NoNewWindow -PassThru
    $connection = [pscustomobject]@{ Url = [Uri]"http://127.0.0.1:$localPort/mcp"; Tunnel = $tunnel }
    try {
        Wait-Until {
            if ($tunnel.HasExited) { throw "The SSH tunnel to $Address exited with code $($tunnel.ExitCode)." }
            $client = [Net.Sockets.TcpClient]::new()
            try { $client.Connect('127.0.0.1', $localPort); $true } catch { $false } finally { $client.Dispose() }
        } ([TimeSpan]::FromSeconds(30)) "the SSH tunnel to $Address" 1
    }
    catch {
        Close-QaServerConnection $connection
        throw
    }

    return $connection
}

function Close-QaServerConnection($Connection) {
    if ($Connection -and $Connection.Tunnel -and -not $Connection.Tunnel.HasExited) {
        $Connection.Tunnel.Kill()
        $Connection.Tunnel.WaitForExit(5000) | Out-Null
    }
}

# Runs guest/Initialize-QaMachine.ps1 on the machine of a PowerShell session
# (PowerShell Direct for Hyper-V) and returns its result.
function Invoke-QaMachineInitialization(
    [System.Management.Automation.Runspaces.PSSession] $Session,
    [string] $PublicKey,
    [securestring] $AutoLogonPassword,
    [bool] $DisableAutomaticUpdates) {
    # Only administrators can write to Program Files, so no other user can
    # replace a script that runs with administrator rights.
    $guestDirectory = 'C:\Program Files\WpfToolsMcp\initialize'
    Invoke-Command -Session $Session -ScriptBlock {
        param($directory)
        New-Item -ItemType Directory -Force -Path $directory | Out-Null
    } -ArgumentList $guestDirectory
    foreach ($file in @('QaMachine.ps1', 'Initialize-QaMachine.ps1')) {
        Copy-Item -ToSession $Session -LiteralPath (Join-Path $PSScriptRoot "guest\$file") -Destination "$guestDirectory\$file" -Force
    }

    $output = Invoke-Command -Session $Session -ScriptBlock {
        param($directory, $key, $password, $disableUpdates)
        Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force
        $arguments = @{ DisableAutomaticUpdates = $disableUpdates }
        if ($key) { $arguments.AuthorizedKey = $key }
        if ($password) { $arguments.AutoLogonPassword = $password }
        try {
            & (Join-Path $directory 'Initialize-QaMachine.ps1') @arguments
        }
        finally {
            Remove-Item -LiteralPath $directory -Recurse -Force -ErrorAction SilentlyContinue
        }
    } -ArgumentList $guestDirectory, $PublicKey, $AutoLogonPassword, $DisableAutomaticUpdates

    return ($output | Select-Object -Last 1) | ConvertFrom-Json
}

# The address that this computer uses to reach the machine. A UDP socket sends
# nothing when it connects; it only selects the network adapter.
function Get-QaHostAddress([string] $ComputerName) {
    try {
        $target = [Net.Dns]::GetHostAddresses($ComputerName) | Where-Object AddressFamily -eq 'InterNetwork' | Select-Object -First 1
        if (-not $target) { throw "$ComputerName has no IPv4 address." }
        $socket = [Net.Sockets.Socket]::new('InterNetwork', 'Dgram', 'Udp')
        try {
            $socket.Connect($target, 22)
            return $socket.LocalEndPoint.Address.ToString()
        }
        finally {
            $socket.Dispose()
        }
    }
    catch {
        Write-Warning "The address of this computer on the network of $ComputerName is unknown ($($_.Exception.Message)). The preparation adds no firewall rule for it."
        return $null
    }
}

# Returns one script with the text of the guest scripts, so that the user can
# read what it does. Initialize-QaMachine.ps1 becomes a function.
function New-QaPreparationScript([string] $PublicKey, [string] $HostAddress, [bool] $AutoLogon, [bool] $DisableAutomaticUpdates) {
    $initialize = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'guest\Initialize-QaMachine.ps1') |
        Where-Object { $_ -ne ". (Join-Path `$PSScriptRoot 'QaMachine.ps1')" }
    @(
        '# Prepares this machine for QA runs with WPF Tools MCP. Run it once, as the QA'
        '# user, in an elevated Windows PowerShell.'
        'param([securestring] $AutoLogonPassword)'
        ''
        "`$ErrorActionPreference = 'Stop'"
        "`$arguments = @{ AuthorizedKey = '$($PublicKey.Replace("'", "''"))'; DisableAutomaticUpdates = `$$DisableAutomaticUpdates }"
        if ($HostAddress) { "`$arguments.AllowSshFrom = '$HostAddress'" }
        if ($AutoLogon) {
            'if (-not $AutoLogonPassword -and $env:WPF_QA_PASSWORD) { $AutoLogonPassword = ConvertTo-SecureString $env:WPF_QA_PASSWORD -AsPlainText -Force }'
            'if (-not $AutoLogonPassword) {'
            '    if ($Host.Name -eq ''ServerRemoteHost'' -or [Console]::IsInputRedirected -or -not [Environment]::UserInteractive) {'
            '        throw ''The automatic logon needs the password of the QA user, and nobody can type it here. Use -AutoLogonPassword, or set the environment variable WPF_QA_PASSWORD.'''
            '    }'
            '    $AutoLogonPassword = Read-Host -AsSecureString "Password of $env:USERNAME, for the automatic logon"'
            '}'
            '$arguments.AutoLogonPassword = $AutoLogonPassword'
        }
        ''
        Get-Content -LiteralPath (Join-Path $PSScriptRoot 'guest\QaMachine.ps1')
        ''
        'function Initialize-QaMachine {'
        $initialize
        '}'
        ''
        'Initialize-QaMachine @arguments'
        "Write-Host 'This machine is ready. Run the setup command on the host again.'"
    )
}

# Runs guest/Initialize-QaMachine.ps1 over SSH, on a machine where SSH with the
# key works already. The automatic logon password goes to the standard input.
function Invoke-QaMachineInitializationOverSsh(
    [pscustomobject] $Info,
    [string] $Address,
    [string] $PublicKey,
    [securestring] $AutoLogonPassword,
    [bool] $DisableAutomaticUpdates) {
    # Only administrators can write to Program Files, so no other user can
    # replace a script that runs with administrator rights.
    $guestDirectory = 'C:\Program Files\WpfToolsMcp\initialize'
    $null = Invoke-GuestSsh $Info $Address "New-Item -ItemType Directory -Force -Path '$guestDirectory' | Out-Null"
    Copy-ToGuest $Info $Address @((Join-Path $PSScriptRoot 'guest\QaMachine.ps1'), (Join-Path $PSScriptRoot 'guest\Initialize-QaMachine.ps1')) $guestDirectory

    $escapedPublicKey = [System.Management.Automation.Language.CodeGeneration]::EscapeSingleQuotedStringContent($PublicKey)
    $command = @"
`$ErrorActionPreference = 'Stop'
`$password = [Console]::In.ReadLine()
`$arguments = @{ AuthorizedKey = '$escapedPublicKey'; DisableAutomaticUpdates = `$$DisableAutomaticUpdates }
if (`$password) { `$arguments.AutoLogonPassword = ConvertTo-SecureString `$password -AsPlainText -Force }
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force
try { & '$guestDirectory\Initialize-QaMachine.ps1' @arguments }
finally { Remove-Item -LiteralPath '$guestDirectory' -Recurse -Force -ErrorAction SilentlyContinue }
"@
    $password = if ($AutoLogonPassword) { [pscredential]::new('x', $AutoLogonPassword).GetNetworkCredential().Password } else { '' }
    $output = Invoke-GuestSsh $Info $Address $command -InputText $password
    return ($output | Select-Object -Last 1) | ConvertFrom-Json
}

# ---------------------------------------------------------------------------
# Shared folder over SMB (Hyper-V and remote machines)

# Saves a Windows credential for a server in the Credential Manager, as
# "cmdkey /add" does, but without the password on a command line.
function Save-QaWindowsCredential([string] $Target, [string] $UserName, [securestring] $Password) {
    if (-not ('WpfQaCredentialStore' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

public static class WpfQaCredentialStore
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string TargetAlias;
        public string UserName;
    }

    private const int CRED_TYPE_DOMAIN_PASSWORD = 2;
    private const int CRED_PERSIST_LOCAL_MACHINE = 2;

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref CREDENTIAL credential, int flags);

    public static void Write(string target, string userName, IntPtr password, int passwordBytes)
    {
        var credential = new CREDENTIAL
        {
            Type = CRED_TYPE_DOMAIN_PASSWORD,
            TargetName = target,
            UserName = userName,
            CredentialBlob = password,
            CredentialBlobSize = passwordBytes,
            Persist = CRED_PERSIST_LOCAL_MACHINE
        };
        if (!CredWrite(ref credential, 0))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }
}
'@
    }

    $pointer = [Runtime.InteropServices.Marshal]::SecureStringToGlobalAllocUnicode($Password)
    try {
        [WpfQaCredentialStore]::Write($Target, $UserName, $pointer, $Password.Length * 2)
    }
    finally {
        [Runtime.InteropServices.Marshal]::ZeroFreeGlobalAllocUnicode($pointer)
    }
}

function Remove-QaWindowsCredential([string] $Target) {
    # cmdkey also fails if the credential does not exist, which is the goal.
    $null = & cmdkey.exe "/delete:$Target" 2>&1
}

# Saves the guest credential for the SMB server in the Windows Credential
# Manager, so that the host (and the MCP client) opens \\<address>\<share>
# without a prompt.
function Connect-QaShare([string] $Address, [string] $ShareName, [string] $Account, [pscredential] $Credential) {
    $unc = "\\$Address\$ShareName"
    Save-QaWindowsCredential $Address $Account $Credential.Password

    try {
        Wait-Until { Test-Path -LiteralPath (Join-Path $unc 'artifacts') } ([TimeSpan]::FromMinutes(1)) "the shared folder $unc" 3
    }
    catch {
        throw "The host cannot open $unc. If Windows reports that multiple connections to a server with different user names are not allowed, run 'net use \\$Address /delete' and try again. If a policy blocks NTLM to other machines, use a machine in your domain. ($($_.Exception.Message))"
    }

    return $unc
}

# ---------------------------------------------------------------------------
# MCP server checks

# Returns the token file of a Hyper-V VM. Version 0.1.0-preview.30 saved the token
# as plain text. Only setup replaces it, because other commands can run in parallel.
function Get-QaHyperVTokenPath([string] $VmName) {
    $stateDir = Get-QaVmStateDirectory $VmName
    $path = Join-Path $stateDir 'http-token.xml'
    $plainPath = Join-Path $stateDir 'http-token.txt'
    if ((Test-Path -LiteralPath $plainPath) -and -not (Test-Path -LiteralPath $path)) { return $plainPath }
    return $path
}

# Export-Clixml encrypts the token with DPAPI, so only this Windows user can read it.
function Save-QaAccessToken([string] $TokenPath, [string] $Token) {
    [pscredential]::new('mcp', (ConvertTo-SecureString $Token -AsPlainText -Force)) | Export-Clixml -LiteralPath $TokenPath
}

function Get-QaAccessToken([string] $TokenPath) {
    if (-not (Test-Path -LiteralPath $TokenPath)) {
        throw "No access token was found at '$TokenPath'. Run Install-WpfQaServer.ps1 first."
    }

    return (Import-Clixml -LiteralPath $TokenPath).GetNetworkCredential().Password
}

function Invoke-McpRequest([Uri] $Url, [string] $Token, [string] $SessionId, [hashtable] $Message) {
    $headers = @{ Authorization = "Bearer $Token"; Accept = 'application/json, text/event-stream' }
    if ($SessionId) { $headers['Mcp-Session-Id'] = $SessionId }
    $response = Invoke-WebRequest -Method Post -Uri $Url -Headers $headers -ContentType 'application/json' `
        -Body ($Message | ConvertTo-Json -Depth 10 -Compress) -SkipHttpErrorCheck -TimeoutSec 60
    if ($response.StatusCode -ge 300) {
        throw "The MCP server answered $($response.StatusCode): $($response.Content)"
    }

    $body = if ($response.Content -is [byte[]]) { [Text.Encoding]::UTF8.GetString($response.Content) } else { $response.Content }
    $json = if ("$($response.Headers['Content-Type'])" -like 'text/event-stream*') {
        ($body -split "`n" | Where-Object { $_ -like 'data:*' } | Select-Object -Last 1) -replace '^data:\s*', ''
    } else { $body }

    [pscustomobject]@{
        SessionId = "$($response.Headers['Mcp-Session-Id'])"
        Message = if ($json) { $json | ConvertFrom-Json -Depth 100 } else { $null }
    }
}

function Get-QaServerEnvironment([Uri] $Url, [string] $Token) {
    $call = New-QaToolCaller $Url $Token
    return & $call 'get_server_environment' @{}
}

# Opens an MCP session and returns a script block that calls a tool:
# & $call <name> <arguments>. A tool error throws.
function New-QaToolCaller([Uri] $Url, [string] $Token) {
    $init = Invoke-McpRequest $Url $Token $null @{
        jsonrpc = '2.0'; id = 1; method = 'initialize'
        params = @{ protocolVersion = '2025-06-18'; capabilities = @{}; clientInfo = @{ name = 'wpf-tools-mcp-qa-scripts'; version = '1' } }
    }
    $sessionId = $init.SessionId
    $null = Invoke-McpRequest $Url $Token $sessionId @{ jsonrpc = '2.0'; method = 'notifications/initialized' }
    # A closure does not see functions of the calling script, so pass this one.
    $request = ${function:Invoke-McpRequest}
    return {
        param([string] $Name, [hashtable] $Arguments)
        $message = (& $request $Url $Token $sessionId @{
            jsonrpc = '2.0'; id = 2; method = 'tools/call'; params = @{ name = $Name; arguments = $Arguments }
        }).Message
        if ($message.error) { throw "$Name failed: $($message.error.message)" }
        $result = $message.result
        if ($result.isError) { throw "$Name failed: $($result.structuredContent.error.code): $($result.structuredContent.error.detail)" }
        return $result.structuredContent
    }.GetNewClosure()
}

# Connects to a Hyper-V VM in the same way as an MCP client: through the stdio
# bridge. Returns an object with Call, which works like New-QaToolCaller, and
# Process, which Close-QaBridge stops.
function Open-QaBridge([pscustomobject] $Info, [string] $ServerDirectory) {
    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $ServerDirectory 'WpfToolsMcp.McpServer.exe'))
    foreach ($argument in @('--connect-hyperv-vm', $Info.hyperVVmId, '--hyperv-port', "$($Info.port)",
            '--http-token-file', (Get-QaHyperVTokenPath $Info.vmName), '--shared-folder', $Info.sharedFolder)) {
        $start.ArgumentList.Add($argument)
    }
    $start.UseShellExecute = $false
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardInputEncoding = $start.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
    $process = [Diagnostics.Process]::Start($start)
    $null = $process.StandardError.ReadToEndAsync()

    $send = {
        param([string] $Method, [hashtable] $Parameters, [bool] $IsRequest = $true)
        $message = @{ jsonrpc = '2.0'; method = $Method; params = $Parameters }
        if ($IsRequest) { $message.id = 1 }
        $process.StandardInput.WriteLine(($message | ConvertTo-Json -Depth 10 -Compress))
        $process.StandardInput.Flush()
        while ($IsRequest) {
            $line = $process.StandardOutput.ReadLine()
            if ($null -eq $line) { throw 'The connection to the VM ended.' }
            $answer = $line | ConvertFrom-Json -Depth 100
            if ($answer.id -ne 1) { continue }
            if ($answer.error) { throw $answer.error.message }
            return $answer.result
        }
    }.GetNewClosure()
    $state = @{ Initialized = $false }
    $call = {
        param([string] $Name, [hashtable] $Arguments)
        if (-not $state.Initialized) {
            $null = & $send 'initialize' @{ protocolVersion = '2025-06-18'; capabilities = @{}; clientInfo = @{ name = 'wpf-tools-mcp-qa-scripts'; version = '1' } }
            & $send 'notifications/initialized' @{} $false
            $state.Initialized = $true
        }
        $result = & $send 'tools/call' @{ name = $Name; arguments = $Arguments }
        if ($result.isError) { throw "$Name failed: $($result.structuredContent.error.code): $($result.structuredContent.error.detail)" }
        return $result.structuredContent
    }.GetNewClosure()
    return [pscustomobject]@{ Call = $call; Process = $process }
}

function Close-QaBridge($Bridge) {
    if ($Bridge -and -not $Bridge.Process.HasExited) {
        $Bridge.Process.StandardInput.Close()
        if (-not $Bridge.Process.WaitForExit(5000)) { $Bridge.Process.Kill() }
    }
}

# Waits until the server answers and reports an available desktop. $GetEnvironment
# calls get_server_environment.
function Wait-QaDesktopReady([scriptblock] $GetEnvironment, [TimeSpan] $Timeout, [string] $Description) {
    # A lock does not end by itself. Windows can report one for a moment during a logon.
    $lockLimit = [TimeSpan]::FromSeconds(10)
    $state = @{ Environment = $null; Problem = 'No answer yet.'; Locked = $null }
    try {
        Wait-Until {
            try {
                $environment = & $GetEnvironment
                $desktop = $environment.interactiveDesktop
                if ($desktop.available) {
                    $state.Environment = $environment
                    return $true
                }

                $state.Problem = "The desktop is not available: $($desktop.unavailableReason). $($desktop.detail)"
                if ($desktop.unavailableReason -notin 'session_locked', 'session_disconnected') { $state.Locked = $null }
                elseif (-not $state.Locked) { $state.Locked = [Diagnostics.Stopwatch]::StartNew() }
            }
            catch {
                $state.Locked = $null
                $state.Problem = $_.Exception.Message
            }

            if ($state.Locked -and $state.Locked.Elapsed -ge $lockLimit) { throw 'The QA user must be logged on, with an unlocked desktop.' }
            return $false
        } $Timeout $Description 3
    }
    catch {
        throw "$($_.Exception.Message) $($state.Problem) To restart Windows on the machine, run 'wpf-tools-mcp vm restart'."
    }

    return $state.Environment
}

# Waits until the server answers and reports an available desktop.
function Wait-QaServerReady([Uri] $Url, [string] $Token, [TimeSpan] $Timeout) {
    $getEnvironment = {
        # Without this check, a request to an address that does not answer takes 20 seconds.
        $client = [Net.Sockets.TcpClient]::new()
        try {
            if (-not $client.ConnectAsync($Url.Host, $Url.Port).Wait(3000)) { throw 'no answer' }
        }
        catch {
            throw "Nothing answers at $($Url.Host):$($Url.Port). Check that the machine runs and still has this address. If you returned it to a state from before the setup, run 'wpf-tools-mcp vm setup' again."
        }
        finally {
            $client.Dispose()
        }
        Get-QaServerEnvironment $Url $Token
    }
    return Wait-QaDesktopReady $getEnvironment $Timeout "the MCP server at $Url"
}

# Connects to the server of a QA machine. Returns an object with Call, a script
# block that calls a tool: & $server.Call <name> <arguments>. Close it with
# Close-QaServer, which also lets other MCP clients use the machine.
function Open-QaServer([pscustomobject] $Info, [string] $ServerDirectory) {
    $listen = Get-QaInfoValue $Info 'listen'
    if (-not $listen) { throw "The MCP server is not installed on '$($Info.vmName)' yet." }
    if ($listen -eq 'HyperV') {
        $bridge = Open-QaBridge $Info $ServerDirectory
        return [pscustomobject]@{ Call = $bridge.Call; Bridge = $bridge; Connection = $null }
    }

    $token = Get-QaAccessToken (Join-Path (Get-QaVmStateDirectory $Info.vmName) 'http-token.xml')
    $connection = Open-QaServerConnection $Info $Info.address $Info.port $listen
    try {
        return [pscustomobject]@{ Call = New-QaToolCaller $connection.Url $token; Bridge = $null; Connection = $connection }
    }
    catch {
        Close-QaServerConnection $connection
        throw
    }
}

function Close-QaServer($Server) {
    if (-not $Server) { return }
    if ($Server.Bridge) {
        # The server sees that the bridge disconnects.
        Close-QaBridge $Server.Bridge
        return
    }

    try { $null = & $Server.Call 'vm_lease' @{ action = 'release' } }
    catch { Write-Verbose "vm_lease: $($_.Exception.Message)" }
    Close-QaServerConnection $Server.Connection
}
