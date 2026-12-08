# Test your WPF application on a VM

WPF Tools MCP can run on a separate Windows VM or spare Windows machine while your coding agent stays on your computer and connects over HTTP. Because the server drives mouse, keyboard, and screenshots on the VM desktop, test runs do not interrupt your own work. Application builds and output files move between both machines through an SMB shared folder.

Pick one of two ways to start:

- Paste the [one-prompt setup](#one-prompt-setup) into your coding agent if your application needs extra runtimes, services, fonts, or config files on the VM. The agent inspects your repository and drafts the setup script for your review.
- Follow [manual setup](#manual-setup) and run `wpf-tools-mcp vm setup --computer-name <address> --name my-vm` directly if you want to run the commands yourself.

## Requirements

### On the VM or spare Windows machine

- Windows 10 or 11 x64.
- Network reachability from your computer by IP address or host name.
- A dedicated QA user account in the local Administrators group.
- Internet access during setup if the machine does not yet have OpenSSH Server or the .NET 10 runtimes.
- Screen resolution and DPI scale configured inside the VM if your application needs specific values.

### On your computer

- Windows 10 or 11.
- The .NET 10 SDK or newer, and the `wpf-tools-mcp` global tool.
- PowerShell 7.3 or later (`pwsh`). Install it with `winget install Microsoft.PowerShell` if missing.
- The OpenSSH client (`ssh`, `scp`, and `ssh-keygen`).

## One-prompt setup

Paste this prompt into your coding agent, such as Claude Code:

```text
Set up a Windows QA VM for testing this WPF application with WPF Tools MCP.

1. Inspect this repository to find what the application needs on the VM:
   target frameworks, runtimes, packages, native or COM dependencies, fonts,
   databases, services, config files, licenses, hardware, language, screen size,
   and DPI needs. Note that "wpf-tools-mcp vm setup" installs the .NET 10 Desktop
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

1. Confirm that the VM meets the requirements above. If your application needs dependencies beyond the .NET 10 Desktop and ASP.NET Core x64 runtimes, write `qa-vm-setup.ps1` using the example below as a starting point.

2. Run setup in PowerShell 7.3 or later on your computer:

   ```powershell
   wpf-tools-mcp vm setup --computer-name <address> --name my-vm --app-setup .\qa-vm-setup.ps1
   ```

   Omit `--app-setup .\qa-vm-setup.ps1` if your application needs no extra setup. When prompted, enter the QA user as `COMPUTER\user` for a local account or `DOMAIN\user` for a domain account, then enter the password.

   Optional flags:

   | Flag | Effect |
   |---|---|
   | `--tool-profile diagnostics` | Installs the `diagnostics` profile with all tools instead of the default `core` profile. |
   | `--listen Loopback` | Accepts MCP clients only through an SSH tunnel. |
   | `--disable-automatic-updates` | Turns off Windows automatic updates on the VM. |
   | `--no-auto-logon` | Does not configure automatic logon for the QA user. |
   | `--ask-password` | Prompts for the QA user and password again instead of reusing the saved credential. |

3. If key-based SSH does not work yet, the command writes `%LOCALAPPDATA%\WpfToolsMcp\vms\my-vm\Prepare-QaMachine.ps1` and stops. Copy that file to the VM. It holds no password. Log on to the VM as the QA user, open Windows PowerShell as administrator, and run:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\Prepare-QaMachine.ps1
   ```

   Enter the QA user password if prompted for automatic logon, then run the same `wpf-tools-mcp vm setup` command on your computer again.

4. Setup checks that the machine is x64, installs missing .NET 10 runtimes, installs and starts the MCP server in the QA user's desktop session, creates the SMB share `\\<address>\wpf-qa`, runs `qa-vm-setup.ps1`, and verifies the machine with a test WPF application.

5. Add the MCP server to your MCP client using `%LOCALAPPDATA%\WpfToolsMcp\vms\my-vm\mcp-client.json`, which contains the access token. For Claude Code, run:

   ```powershell
   claude mcp add --transport http my-vm http://<address>:5765/mcp --header "Authorization: Bearer <token>"
   ```

   If you used `--listen Loopback`, point the client at `http://127.0.0.1:5765/mcp` and keep the SSH tunnel command printed by `vm setup` running while the client uses the server. Restart your MCP client.

6. Publish your application to the `apps` subfolder of the shared folder:

   ```powershell
   dotnet publish .\MyApp.csproj -c Release -o \\<address>\wpf-qa\apps\MyApp
   ```

7. Call `get_server_environment` through the MCP server. Launch `\\<address>\wpf-qa\apps\MyApp\MyApp.exe` with `launch_app`, take a screenshot with `take_screenshot` to confirm that it works, and close it with `close_app`.

8. Take a snapshot or checkpoint of the VM in your hypervisor so you can return to this clean state.

## Example `qa-vm-setup.ps1`

This example installs the x64 .NET 8 Desktop Runtime if missing and copies a non-secret config file from `C:\WpfQa\shared\setup`. Because .NET 8 reached end of support in November 2026, this runtime step is only for applications that still target it. Adapt the script to what your application needs.

```powershell
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$needsRestart = $false

if (-not (Test-Path -Path (Join-Path $env:ProgramFiles 'dotnet\shared\Microsoft.WindowsDesktop.App\8.*'))) {
    $url = 'https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe'
    $installer = Join-Path $PSScriptRoot 'windowsdesktop-runtime-8-win-x64.exe'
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

### Deploy a new build

Publish or copy updated binaries to `\\<address>\wpf-qa\apps\<app>` and pass that host path to `launch_app`.

### Check the VM

Verify the MCP server, unlocked desktop, shared folder, WPF agent inspection, mouse and keyboard input, and screenshots:

```powershell
wpf-tools-mcp vm check --name my-vm
```

### Restart the VM

Restart Windows on the VM and wait until the MCP server reports an available desktop. This requires automatic logon or a manual logon in the VM console:

```powershell
wpf-tools-mcp vm restart --name my-vm
```

### Revert to a snapshot

Restore your clean snapshot in your hypervisor when you want a clean OS state, then run `wpf-tools-mcp vm check --name my-vm` to confirm the server is ready.

### Update the server

Update the `wpf-tools-mcp` .NET global tool on your computer, then run `wpf-tools-mcp vm setup --computer-name <address> --name my-vm` again with the same flags you used before, such as `--tool-profile diagnostics`, `--listen Loopback`, or `--app-setup .\qa-vm-setup.ps1`. Setup keeps your existing access token and shared folder. Take a new snapshot afterwards.

## Working with the VM

### Shared folder and output paths

The server can only write screenshots, screenshot sequences, and traces to paths it can access. Save them under `\\<address>\wpf-qa`, where artifacts go to `\\<address>\wpf-qa\artifacts` by default. Paths outside the shared folder refer to paths on the VM, not on your computer.

### Console access and input

Use your hypervisor's basic console window to watch the VM. Closing Remote Desktop or a Hyper-V enhanced session locks or disconnects the QA desktop, and minimizing Remote Desktop can stop rendering. Do not click, type, or change window focus in the VM while tests run.

### Network security

HTTP has no encryption, so anyone who can read the network traffic can read the access token. Plain HTTP is acceptable on a trusted host-only or local VM network. On networks you do not trust, run `vm setup` with `--listen Loopback` and connect through the SSH tunnel command that setup prints.

## Changes made to the VM

Setup makes these changes on the VM and host:

- Installs and starts OpenSSH Server on the VM and authorizes your host SSH public key (`~/.ssh/wpf-tools-qa_ed25519.pub`).
- Adds inbound firewall rules for SSH on port 22, MCP HTTP on port 5765 unless `--listen Loopback` is set, and SMB on port 445, scoped to the local subnet or host IP. Setup also turns off firewall listen notifications. Windows's built-in SSH rule may still allow private networks.
- Enables automatic logon for the QA user with the password stored as an LSA secret, unless `--no-auto-logon` is set.
- Turns off sleep, display timeout, hibernate, lock screen, screen saver, and toast notifications for the QA user.
- Turns off Windows automatic updates if `--disable-automatic-updates` is set.
- Installs missing .NET 10 Desktop and ASP.NET Core x64 runtimes and runs your `--app-setup` script if provided.
- Shares `C:\WpfQa\shared` as `\\<address>\wpf-qa` over SMB and stores the SMB credential in Windows Credential Manager on your computer.
- Registers the scheduled task `\WpfToolsMcp\MCP server` to start the server headless in the QA user's desktop session at logon. Server logs go to `C:\ProgramData\WpfToolsMcp\server\logs\server.log`.

## Troubleshooting

| Symptom | Cause | Fix |
|---|---|---|
| `'wpf-tools-mcp vm' needs PowerShell 7.3 or later` | `pwsh` is not installed or not on `PATH`. | Install PowerShell 7 with `winget install Microsoft.PowerShell` and open a new terminal. |
| `vm setup` writes `Prepare-QaMachine.ps1` and stops | OpenSSH Server is not running on the VM, or the SSH key is not authorized yet. | Copy `Prepare-QaMachine.ps1` to the VM, run `powershell -ExecutionPolicy Bypass -File .\Prepare-QaMachine.ps1` in an elevated PowerShell as the QA user, then run `vm setup` again. |
| `OpenSSH Server could not be installed` or `OpenSSH.Server capability is not available` | WSUS, a policy, or the Windows image blocks Features on Demand. | Install OpenSSH Server on the VM from `https://github.com/PowerShell/Win32-OpenSSH/releases` and run the preparation script or `vm setup` again. |
| `IDENTIFICATION HAS CHANGED` or `Host key verification failed` | You rebuilt or replaced the VM at the same address. | Remove the machine's line from `%LOCALAPPDATA%\WpfToolsMcp\vms\<name>\known_hosts` and run `vm setup` again. |
| `The host cannot open \\<address>\wpf-qa` | Windows already holds an SMB connection to `<address>` with another user name, or a policy blocks NTLM. | Run `net use \\<address> /delete` and run `vm setup` again. If a policy blocks NTLM, use a domain-joined machine. |
| `The server reports that the desktop is not available` (`session_locked`, `session_disconnected`, `secure_desktop_active`, or `screensaver_running`) | The QA desktop is locked, disconnected after closing Remote Desktop or an enhanced session, or showing a UAC prompt. | Log on as the QA user in the hypervisor's basic console and unlock the desktop, or run `wpf-tools-mcp vm restart --name <name>`. |
| `The server runs in session 0` or waiting for a logged-on desktop times out | The QA user has no interactive desktop session, for example with `--no-auto-logon`. | Log on as the QA user in the VM console, or run `vm setup` without `--no-auto-logon`. |
| `The server did not start listening on port 5765` | The server exited on startup. | Check `C:\ProgramData\WpfToolsMcp\server\logs\server.log` on the VM, fix the error, and run `vm setup` again. |
| `The server command line has characters that code page ... cannot represent` | The address or shared path contains characters outside the VM's OEM code page or unsupported `cmd.exe` characters. | Use an IP address or an ASCII-only host name for `--computer-name`. |
| `<script.ps1> failed on the machine with exit code <n>` | `qa-vm-setup.ps1` failed in Windows PowerShell 5.1 session 0 or returned an exit code other than `0` or `3010`. | Read the printed script output, fix `qa-vm-setup.ps1`, and run `vm setup` again. |
| `The password for <user> is not correct` | Setup saved the wrong password, or the password changed. | Run `vm setup` again with `--ask-password`. |
| `The machine must be x64` | The VM does not run x64 Windows, such as an ARM64 image. | Use a Windows 10 or 11 x64 VM. |
