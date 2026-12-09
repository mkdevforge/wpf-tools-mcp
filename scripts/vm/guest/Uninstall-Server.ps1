<#
.SYNOPSIS
Removes what Install-Server.ps1 and Initialize-QaMachine.ps1 added to this machine.

.DESCRIPTION
Remove-WpfQaMachine.ps1 on the host runs this script, in Windows PowerShell 5.1
as the QA user, who is an administrator. -AuthorizedKey is the SSH key of the
host, which the script removes.
#>
param([string] $AuthorizedKey)

$ErrorActionPreference = 'Stop'

$taskPath = '\WpfToolsMcp\'
$root = Join-Path $env:ProgramData 'WpfToolsMcp\server'
if (Get-ScheduledTask -TaskPath $taskPath -TaskName 'MCP server' -ErrorAction SilentlyContinue) {
    Stop-ScheduledTask -TaskPath $taskPath -TaskName 'MCP server'
    Unregister-ScheduledTask -TaskPath $taskPath -TaskName 'MCP server' -Confirm:$false
}
Get-CimInstance Win32_Process -Filter "Name = 'cmd.exe'" |
    Where-Object { $_.CommandLine -like '*start-server.cmd*' } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
$running = @(Get-Process -Name 'WpfToolsMcp.McpServer' -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith("$root\", [StringComparison]::OrdinalIgnoreCase) })
$running | Stop-Process -Force -ErrorAction SilentlyContinue
$running | ForEach-Object { $_.WaitForExit(10000) | Out-Null }
if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
'Removed the MCP server and its scheduled task.'

# A Hyper-V VM has no share and no firewall rules.
$removed = @()
if (Get-SmbShare -Name 'wpf-qa' -ErrorAction SilentlyContinue) {
    Remove-SmbShare -Name 'wpf-qa' -Force
    $removed += 'the network share'
}
$rules = @(Get-NetFirewallRule -Name 'WpfToolsMcp-Server-In-TCP', 'WpfToolsMcp-SMB-In-TCP' -ErrorAction SilentlyContinue)
if ($rules.Count -gt 0) {
    $rules | Remove-NetFirewallRule
    $removed += 'the firewall rules of the server'
}
if ($removed.Count -gt 0) { "Removed $($removed -join ' and ')." }
# Windows 10 and 11 notify by default.
Set-NetFirewallProfile -All -NotifyOnListen True

$winlogon = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'
$userName = [Security.Principal.WindowsIdentity]::GetCurrent().Name.Split('\', 2)[1]
$logon = Get-ItemProperty -LiteralPath $winlogon
$settings = 'HKLM:\SOFTWARE\WpfToolsMcp'
if ((Get-ItemProperty -Path $settings -ErrorAction SilentlyContinue).AutoLogonExisted) {
    'The automatic logon stays, because it was on before the first setup.'
}
elseif ($logon.AutoAdminLogon -eq '1' -and $logon.DefaultUserName -eq $userName) {
    Set-ItemProperty -LiteralPath $winlogon -Name AutoAdminLogon -Value '0'
    # Winlogon reads the password from this LSA secret.
    Add-Type -Namespace WpfQa -Name Lsa -MemberDefinition @'
[StructLayout(LayoutKind.Sequential)] public struct Text { public ushort Length; public ushort MaximumLength; public IntPtr Buffer; }
[StructLayout(LayoutKind.Sequential)] public struct Attributes { public int Length; public IntPtr Root; public IntPtr Name; public uint Flags; public IntPtr Security; public IntPtr Quality; }
[DllImport("advapi32.dll")] static extern uint LsaOpenPolicy(IntPtr system, ref Attributes attributes, uint access, out IntPtr policy);
[DllImport("advapi32.dll")] static extern uint LsaStorePrivateData(IntPtr policy, ref Text key, IntPtr data);
[DllImport("advapi32.dll")] static extern uint LsaClose(IntPtr policy);
public static uint Delete(string name)
{
    var attributes = new Attributes { Length = Marshal.SizeOf(typeof(Attributes)) };
    IntPtr policy;
    var status = LsaOpenPolicy(IntPtr.Zero, ref attributes, 0x20, out policy);
    if (status != 0) return status;
    var key = new Text { Buffer = Marshal.StringToHGlobalUni(name), Length = (ushort)(name.Length * 2), MaximumLength = (ushort)(name.Length * 2 + 2) };
    try { return LsaStorePrivateData(policy, ref key, IntPtr.Zero); }
    finally { Marshal.FreeHGlobal(key.Buffer); LsaClose(policy); }
}
'@
    $status = [WpfQa.Lsa]::Delete('DefaultPassword')
    # 0xC0000034: the secret does not exist.
    if ($status -notin 0, 3221225524) { throw "Windows did not delete the automatic logon password (status $status)." }
    "Turned off the automatic logon of $userName and deleted its password."
}

if (Test-Path -LiteralPath $settings) {
    if ((Get-ItemProperty -LiteralPath $settings).AutomaticUpdatesDisabled) {
        Remove-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU' -Name NoAutoUpdate, NoAutoRebootWithLoggedOnUsers -ErrorAction SilentlyContinue
        'Turned on automatic Windows updates.'
    }
    Remove-Item -LiteralPath $settings -Recurse
}

$keys = Join-Path $env:ProgramData 'ssh\administrators_authorized_keys'
if ($AuthorizedKey -and (Test-Path -LiteralPath $keys)) {
    $other = @(Get-Content -LiteralPath $keys | Where-Object { $_.Trim() -and $_.Trim() -ne $AuthorizedKey })
    # The file stays, also without keys, because it has special permissions.
    [IO.File]::WriteAllLines($keys, [string[]]$other)
    'Removed the SSH key of the host.'
}

# Windows closes the SSH connection of the host when its firewall rule goes. So
# another process, which does not belong to the connection, removes the rules
# after this script ends.
if (Get-NetFirewallRule -Name 'WpfToolsMcp-SSH-*' -ErrorAction SilentlyContinue) {
    $command = "Start-Sleep -Seconds 5; Get-NetFirewallRule -Name 'WpfToolsMcp-SSH-*' | Remove-NetFirewallRule"
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
    $started = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{
        CommandLine = "powershell.exe -NoProfile -NonInteractive -EncodedCommand $encoded"
    }
    if ($started.ReturnValue -ne 0) { throw "Windows did not start the process that removes the firewall rules for SSH (code $($started.ReturnValue))." }
    'The firewall rules for SSH go in 5 seconds.'
}
