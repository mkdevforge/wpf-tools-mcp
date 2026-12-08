# Test your WPF application on a VM

WPF Tools MCP runs on a separate Windows VM or spare Windows machine, while your coding agent stays on your computer and connects over HTTP. The server controls the VM desktop with mouse, keyboard, and screenshots, so test runs do not interrupt your own work. Application builds and output files move through a shared folder that both machines can read and write.

## Requirements

### On the VM or spare Windows machine

- Windows 10 or 11 (x64).
- Network access from your computer by IP address or host name.
- A dedicated QA user account that is an administrator of the machine.
- Internet access during setup if OpenSSH Server or the .NET 8 runtimes are not installed yet.
- Screen resolution and DPI scale set inside the VM if your application needs specific values.

### On your computer

- Windows 10 or 11.
- The `wpf-tools-mcp` .NET tool installed.
- PowerShell 7.3 or later (`pwsh`). If missing, install it with `winget install Microsoft.PowerShell`.
- The OpenSSH client (`ssh`, `scp`, and `ssh-keygen`).

## One-prompt setup

Paste this prompt into your coding agent (such as Claude Code):

```text
Set up a Windows QA VM for testing this WPF application with WPF Tools MCP.

1. Inspect this repository to find what the application needs on the VM:
   target frameworks, runtimes, packages, native or COM dependencies, fonts,
   databases, services, config files, licenses, hardware, language, screen size,
   and DPI needs. Note that "wpf-tools-mcp vm setup" installs the .NET 8 Desktop
   and ASP.NET Core x64 runtimes automatically.

2. Ask me only for information you cannot find in the repository:
   - the VM IP address or host name,
   - the QA user name,
   - licenses, test accounts, and test data the application needs.
   Never ask me for the QA user password, and never handle that password.

3. Write qa-vm-setup.ps1 for what the application needs on the VM:
   - Use Windows PowerShell 5.1 syntax only.
   - Design it to run non-interactively as administrator over SSH in session 0.
   - Make it safe to run more than once.
   - Exit with 0 for success, or 3010 if Windows must restart.
   - Put no secrets in the file.
   - Download installers only from official sources and verify their Authenticode
     signatures before running them.
   - Read local setup files from C:\WpfQa\shared if needed.
   - Screen resolution and DPI cannot be set reliably from session 0; if the
     application needs specific values, tell me to set them inside the VM.

4. Show me qa-vm-setup.ps1 and wait for my approval before proceeding.

5. After I approve, give me the exact "wpf-tools-mcp vm setup" command to run
   in my own terminal, because the first run prompts for the QA user password:
     wpf-tools-mcp vm setup --computer-name <address> --name <name> --app-setup .\qa-vm-setup.ps1
   Wait for me to run it and report the result.

6. If the command writes Prepare-QaMachine.ps1 and stops, tell me to:
   - copy Prepare-QaMachine.ps1 to the VM,
   - log on to the VM as the QA user, open PowerShell as administrator, and run:
     powershell -ExecutionPolicy Bypass -File .\Prepare-QaMachine.ps1
   - run the same "wpf-tools-mcp vm setup" command on my computer again.

7. After setup succeeds:
   - Tell me to add the MCP server to my MCP client using
     %LOCALAPPDATA%\WpfToolsMcp\vms\<name>\mcp-client.json and restart the client.
     Never print the access token from mcp-client.json.
   - If we used --listen Loopback, remind me to keep the printed SSH tunnel open.
   - Wait until I confirm the MCP server is connected.
   - Publish the application to the "apps" folder of the shared folder
     (\\<address>\wpf-qa\apps\<app>).
   - Launch the application through the MCP server, take a screenshot, confirm
     that it renders and works, and close the application.
   - Tell me to take a snapshot of the VM now.
```

## Manual setup

1. Confirm that the VM runs Windows 10 or 11 (x64), is reachable over the network, and has a dedicated QA administrator account. Set the screen resolution and DPI scale inside the VM if your application needs specific values.
2. If your application needs dependencies beyond the .NET 8 Desktop and ASP.NET Core x64 runtimes, write `qa-vm-setup.ps1` (see the example below).
3. Run setup in PowerShell 7.3 or later on your computer:

```powershell
wpf-tools-mcp vm setup --computer-name <address> --name my-vm --app-setup .\qa-vm-setup.ps1
```

Omit `--app-setup .\qa-vm-setup.ps1` if your application needs no extra setup. Optional flags:

- `--tool-profile diagnostics`: installs the full 60-tool surface instead of the default 36-tool `core` profile.
- `--listen Loopback`: accepts MCP clients only through an SSH tunnel.
- `--disable-automatic-updates`: turns Windows automatic updates off on the VM.
- `--no-auto-logon`: does not configure automatic logon for the QA user.
- `--ask-password`: asks for the QA user and password again. Setup saves them after the first run.

When prompted, enter the QA user as `COMPUTER\user` (local account) or `DOMAIN\user` (domain account) and enter the password.

4. If SSH with the key does not work yet, the command writes `%LOCALAPPDATA%\WpfToolsMcp\vms\my-vm\Prepare-QaMachine.ps1` and stops. Copy that file to the VM. It holds no password. On the VM, log on as the QA user, open Windows PowerShell as administrator, and run:

```powershell
powershell -ExecutionPolicy Bypass -File .\Prepare-QaMachine.ps1
```

Enter the QA user password if prompted for automatic logon. Then run the same `wpf-tools-mcp vm setup` command on your computer again.

5. Setup checks the architecture, installs missing .NET 8 runtimes, installs and starts the MCP server in the QA user desktop session, creates the SMB share `\\<address>\wpf-qa`, runs `qa-vm-setup.ps1`, and checks the machine with a test WPF application.
6. Add the MCP server to your MCP client from `%LOCALAPPDATA%\WpfToolsMcp\vms\my-vm\mcp-client.json` (this file contains the access token). For Claude Code, you can run:

```powershell
claude mcp add --transport http my-vm http://<address>:5765/mcp --header "Authorization: Bearer <token>"
```

If you used `--listen Loopback`, use `http://127.0.0.1:5765/mcp` and keep the SSH tunnel command printed by `vm setup` running while the client uses the server. Restart your MCP client.

7. Publish your application to the `apps` subfolder of the shared folder:

```powershell
dotnet publish .\MyApp.csproj -c Release -o \\<address>\wpf-qa\apps\MyApp
```

8. Call `get_server_environment` through the MCP server. Launch `\\<address>\wpf-qa\apps\MyApp\MyApp.exe` with `launch_app`, take a screenshot with `take_screenshot`, confirm that the application works, and close it with `close_app`.
9. Take a snapshot (or checkpoint) of the VM in your hypervisor so you can return to this clean state.

## Example `qa-vm-setup.ps1`

This example installs the .NET 9 Desktop Runtime (x64) if missing and copies a non-secret config file from `C:\WpfQa\shared\setup`. Adapt it for what your application needs.

```powershell
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$needsRestart = $false

if (-not (Test-Path -Path (Join-Path $env:ProgramFiles 'dotnet\shared\Microsoft.WindowsDesktop.App\9.*'))) {
    $url = 'https://aka.ms/dotnet/9.0/windowsdesktop-runtime-win-x64.exe'
    $installer = Join-Path $PSScriptRoot 'windowsdesktop-runtime-9-win-x64.exe'
    Invoke-WebRequest -Uri $url -OutFile $installer -UseBasicParsing

    $signature = Get-AuthenticodeSignature -FilePath $installer
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') {
        throw "Invalid Microsoft signature on $url ($($signature.Status))."
    }

    $process = Start-Process -FilePath $installer -ArgumentList '/install /quiet /norestart' -Wait -PassThru
    if ($process.ExitCode -eq 3010) { $needsRestart = $true }
    elseif ($process.ExitCode -ne 0) { throw "Installer exited with code $($process.ExitCode)." }
}

$sourceConfig = 'C:\WpfQa\shared\setup\test-config.json'
if (Test-Path -LiteralPath $sourceConfig) {
    $targetDir = Join-Path $env:ProgramData 'MyApp'
    New-Item -ItemType Directory -Force -Path $targetDir | Out-Null
    Copy-Item -LiteralPath $sourceConfig -Destination (Join-Path $targetDir 'config.json') -Force
}

if ($needsRestart) { exit 3010 }
exit 0
```

## Daily use

- **Copy a new build**: publish or copy your updated binaries to `\\<address>\wpf-qa\apps\<app>` and pass that host path to `launch_app`.
- **Check the VM**: verify the MCP server, unlocked desktop, shared folder, WPF visual tree inspection, mouse, keyboard, and screenshots:

```powershell
wpf-tools-mcp vm check --name my-vm
```

- **Restart Windows on the VM**: restart the guest OS and wait until the MCP server reports an available desktop (requires automatic logon or a manual logon):

```powershell
wpf-tools-mcp vm restart --name my-vm
```

- **Return to the snapshot**: revert the VM to your clean snapshot in your hypervisor when you want a clean OS state, then run `wpf-tools-mcp vm check --name my-vm` to confirm the server is ready.
- **Update the server**: update the `wpf-tools-mcp` .NET tool on your computer, then run `wpf-tools-mcp vm setup --computer-name <address> --name my-vm` again with the same flags you used before (such as `--tool-profile diagnostics`, `--listen Loopback`, or `--app-setup .\qa-vm-setup.ps1`). Setup keeps your existing access token and shared folder. Take a new snapshot afterwards.

## Good to know

- **Save output files in the shared folder**: screenshots, screenshot sequences, and traces can be saved only where the server can write. Use `\\<address>\wpf-qa` (by default, artifacts go to `\\<address>\wpf-qa\artifacts`). Paths outside the shared folder refer to paths on the VM, not on your computer.
- **Do not use Remote Desktop or a Hyper-V enhanced session**: closing Remote Desktop or a Hyper-V enhanced session locks or disconnects the QA desktop, and minimizing Remote Desktop can stop rendering. Use your hypervisor's basic console window to watch the VM.
- **Do not touch the VM while tests run**: mouse input, keyboard input, or window focus changes on the VM disrupt running tests.
- **Changes made to the VM**: setup installs and starts OpenSSH Server with your host SSH key (`~/.ssh/wpf-tools-qa_ed25519.pub`); adds inbound firewall rules for SSH (port 22), MCP HTTP (port 5765, unless `--listen Loopback` is set), and SMB (port 445) scoped to the local subnet or host IP (the SSH rule of Windows itself can also allow private networks), and turns off firewall listen notifications; enables automatic logon (password stored as an LSA secret, unless `--no-auto-logon` is set); turns off sleep, display timeout, hibernate, lock screen, screen saver, and toast notifications for the QA user; shares `C:\WpfQa\shared` as `\\<address>\wpf-qa` over SMB and stores the credential in Windows Credential Manager on your computer; and registers the scheduled task `\WpfToolsMcp\MCP server` to run the server headless in the QA user desktop session at logon (logs are in `C:\ProgramData\WpfToolsMcp\server\logs\server.log`).
- **Network security**: HTTP has no encryption, so anyone who can read the network traffic can read the access token. Plain HTTP is acceptable on a trusted host-only or local VM network. On networks you do not trust, run `vm setup` with `--listen Loopback` and connect through the SSH tunnel command that setup prints.

## Troubleshooting

| Symptom | Cause | Fix |
|---|---|---|
| `'wpf-tools-mcp vm' needs PowerShell 7.3 or later` | `pwsh` is not installed or not on `PATH`. | Install PowerShell 7 with `winget install Microsoft.PowerShell` and open a new terminal. |
| `vm setup` writes `Prepare-QaMachine.ps1` and stops | OpenSSH Server is not running on the VM, or the SSH key is not authorized yet. | Copy `Prepare-QaMachine.ps1` to the VM, run `powershell -ExecutionPolicy Bypass -File .\Prepare-QaMachine.ps1` in an elevated PowerShell as the QA user, then run `vm setup` again. |
| `OpenSSH Server could not be installed` or `OpenSSH.Server capability is not available` | WSUS, a policy, or the Windows image blocks Features on Demand. | Install OpenSSH Server on the VM from `https://github.com/PowerShell/Win32-OpenSSH/releases` and run the preparation or `vm setup` again. |
| `IDENTIFICATION HAS CHANGED` or `Host key verification failed` | The VM was rebuilt or replaced at the same address. | Remove the machine's line from `%LOCALAPPDATA%\WpfToolsMcp\vms\<name>\known_hosts` and run `vm setup` again. |
| `The host cannot open \\<address>\wpf-qa` | Windows already holds an SMB connection to `<address>` with another user name, or a policy blocks NTLM. | Run `net use \\<address> /delete` and run `vm setup` again. If a policy blocks NTLM, use a domain-joined machine. |
| `The server reports that the desktop is not available` (`session_locked`, `session_disconnected`, `secure_desktop_active`, or `screensaver_running`) | The QA desktop is locked, disconnected after closing Remote Desktop or an enhanced session, or showing a UAC prompt. | Log on as the QA user in the hypervisor basic console and unlock the desktop, or run `wpf-tools-mcp vm restart --name <name>`. |
| `The server runs in session 0` or wait for a logged-on desktop times out | The QA user has no interactive desktop session (for example with `--no-auto-logon`). | Log on as the QA user in the VM console, or run `vm setup` without `--no-auto-logon`. |
| `The server did not start listening on port 5765` | The server exited on startup. | Check `C:\ProgramData\WpfToolsMcp\server\logs\server.log` on the VM, fix the error, and run `vm setup` again. |
| `The server command line has characters that code page ... cannot represent` | The address or shared path contains characters outside the VM OEM code page or unsupported `cmd.exe` characters. | Use an address and machine name with ASCII characters only. |
| `<script.ps1> failed on the machine with exit code <n>` | `qa-vm-setup.ps1` failed in Windows PowerShell 5.1 session 0 or returned an exit code other than `0` or `3010`. | Read the printed script output, fix `qa-vm-setup.ps1`, and run `vm setup` again. |
| `The password for <user> is not correct` | Setup saved a wrong password, or the password changed. | Run `vm setup` again with `--ask-password`. |
| `The machine must be x64` | The VM does not run x64 Windows (for example ARM64). | Use a Windows 10 or 11 x64 VM. |
