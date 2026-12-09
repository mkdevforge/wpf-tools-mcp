# Test your WPF application on a VM

WPF Tools MCP runs on a separate Windows VM or spare Windows machine while your coding agent stays on your computer. The server drives mouse, keyboard, and screenshots on the VM desktop, so test runs do not interrupt your work.

Choose your path:

- **Hyper-V VM on this computer (recommended)**: Follow [Hyper-V setup](#hyper-v-setup). The VM needs no IP address, internet, SSH, or shared folder.
- **VMware, VirtualBox, remote VM, or physical machine**: Follow [SSH setup](#ssh-setup). Connects over SSH, HTTP, and an SMB shared folder.
- **Agent-assisted setup**: Use [One-prompt setup](#one-prompt-setup) (covers both paths) if your application needs extra runtimes, services, fonts, or config files on the VM.

## Commands with `dnx`

The commands in this guide are for the global tool, which installs `wpf-tools-mcp`. If you run WPF Tools MCP with `dnx`, that command does not exist. Replace `wpf-tools-mcp` with `dotnet dnx MkDevForge.WpfToolsMcp --prerelease --yes` in every command:

| Task | Global tool | `dnx` |
|---|---|---|
| Set up or update the VM | `wpf-tools-mcp vm setup --hyper-v-vm "<VM name>" --name my-vm` | `dotnet dnx MkDevForge.WpfToolsMcp --prerelease --yes vm setup --hyper-v-vm "<VM name>" --name my-vm` |
| Add a Hyper-V VM to Claude Code | `claude mcp add my-vm -- wpf-tools-mcp vm connect --name my-vm` | `claude mcp add my-vm -- dotnet dnx MkDevForge.WpfToolsMcp --prerelease --yes vm connect --name my-vm` |
| Check the VM | `wpf-tools-mcp vm check --name my-vm` | `dotnet dnx MkDevForge.WpfToolsMcp --prerelease --yes vm check --name my-vm` |

- The commands that setup prints, and the `mcp-client.json` file of a Hyper-V VM, also use `wpf-tools-mcp`. Change them in the same way.
- `dnx` gets new versions by itself, but only on your computer. Run `vm setup` again to update the server in the VM.

## Hyper-V setup

Setup uses PowerShell Direct. MCP clients use a Hyper-V socket.

### Requirements

- **VM**: A Hyper-V VM on this computer with Windows 10 or 11 x64, and a QA user in its local Administrators group.
- **Your computer**: Windows 10 or 11, the .NET 10 SDK or newer, the `wpf-tools-mcp` global tool or [`dnx`](#commands-with-dnx), PowerShell 7.3 or later (`pwsh`), the Hyper-V PowerShell module, and internet if the VM lacks the .NET 10 runtimes (your computer downloads them for the VM).

### Set up the VM

1. If your application needs dependencies beyond the .NET 10 Desktop and ASP.NET Core x64 runtimes, write `qa-vm-setup.ps1` using [Example `qa-vm-setup.ps1`](#example-qa-vm-setupps1).

2. Run setup in PowerShell 7.3 or later, the first time as administrator:

   ```powershell
   wpf-tools-mcp vm setup --hyper-v-vm "<VM name>" --name my-vm
   ```

   Add `--app-setup .\qa-vm-setup.ps1` if you wrote a setup script. See [Setup flags](#setup-flags) for optional flags.

3. On the first run, setup asks for the QA user name and password of the VM and saves them encrypted for your Windows user.

4. Setup prepares the desktop, installs the runtimes and the MCP server, runs `--app-setup`, checks the VM with a test application, and replaces the checkpoint `wpf-qa-clean`. This took about 90 seconds in our test.

### Connect your MCP client

MCP clients need no administrator rights and no Hyper-V rights.

- **Claude Code**:

  ```powershell
  claude mcp add my-vm -- wpf-tools-mcp vm connect --name my-vm
  ```

- **Other clients**: Add the server from `%LOCALAPPDATA%\WpfToolsMcp\vms\my-vm\mcp-client.json` (this file has no token for this path). Restart your client.

### Run apps and collect output

- Pass the normal path of a build on your computer to `launch_app`. `workingDirectory` must be in that folder.
- The connection copies the folder that holds the `.exe` to the VM, including any config files with secrets in it, and skips the copy if nothing changed.
- It refuses drive roots, the user profile, Desktop, Documents, Downloads, the temp folder itself, and folders over 4 GB.
- The VM starts its own copy of a program in the Windows and Program Files folders, and of a program whose path does not exist on your computer. Use the path in the VM for an application that is installed there.
- Each changed build goes into a new folder in the VM, so files that the application writes next to its `.exe` do not carry over to the next build.
- Screenshots, sequences, and traces come back as files on your computer, at `outputPath` if given.
- If the server in the VM restarts, the connection recovers by itself. Application sessions do not survive: use `attach_to_app` to reconnect to an application that still runs.

### Daily commands

`vm reset`, `vm restart`, `vm setup`, and `vm remove` need rights to manage Hyper-V: an elevated PowerShell, or an account in the group "Hyper-V Administrators". With the group, an agent can reset the VM between tests without a UAC prompt. `vm check` and `vm call` need neither.

- **Check the VM**:

  ```powershell
  wpf-tools-mcp vm check --name my-vm
  ```

- **Restore the `wpf-qa-clean` checkpoint**:

  ```powershell
  wpf-tools-mcp vm reset --name my-vm
  ```

- **Restart Windows and wait for the desktop** (needs automatic logon or a manual logon in the VM console):

  ```powershell
  wpf-tools-mcp vm restart --name my-vm
  ```

- **Update the server**: Update `wpf-tools-mcp` on your computer, then run `wpf-tools-mcp vm setup --hyper-v-vm "<VM name>" --name my-vm` again with the same flags. Setup keeps the access token, so your MCP client needs no change.
- **Remove the setup**:

  ```powershell
  wpf-tools-mcp vm remove --name my-vm
  ```

  This removes the server, its settings, and the automatic logon from the machine, and the saved password and token from your computer. The VM itself stays, and so do `C:\WpfQa`, the .NET runtimes, and the power and lock settings. An automatic logon that was on before the first setup stays too. Only an administrator can remove the socket registration; without these rights, the command leaves it and tells you. If the machine no longer exists, add `--local-only`.

## SSH setup

Use this path for VMware, VirtualBox, remote VMs, and physical Windows machines.

### Requirements

- **VM or spare machine**: Windows 10 or 11 x64, reachable from your computer by IP address or host name, a dedicated QA user in the local Administrators group, and internet during setup if OpenSSH Server or the .NET 10 runtimes are missing.
- **Your computer**: Windows 10 or 11, the .NET 10 SDK or newer, the `wpf-tools-mcp` global tool or [`dnx`](#commands-with-dnx), PowerShell 7.3 or later (`pwsh`), and the OpenSSH client (`ssh`, `scp`, and `ssh-keygen`).

### Set up the VM

1. If your application needs dependencies beyond the .NET 10 Desktop and ASP.NET Core x64 runtimes, write `qa-vm-setup.ps1` using [Example `qa-vm-setup.ps1`](#example-qa-vm-setupps1).

2. Run setup in PowerShell 7.3 or later on your computer:

   ```powershell
   wpf-tools-mcp vm setup --computer-name <address> --name my-vm --app-setup .\qa-vm-setup.ps1
   ```

   Omit `--app-setup .\qa-vm-setup.ps1` if your application needs no extra setup. See [Setup flags](#setup-flags) for optional flags. When prompted, enter the QA user and password. For a domain account, use `DOMAIN\user`.

3. If key-based SSH does not work yet, setup writes `%LOCALAPPDATA%\WpfToolsMcp\vms\my-vm\Prepare-QaMachine.ps1` (plain text, without a password) and stops. Copy it to the VM, log on as the QA user, open Windows PowerShell as administrator, and run:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\Prepare-QaMachine.ps1
   ```

   Enter the QA user password if prompted for automatic logon, then run the same `wpf-tools-mcp vm setup` command on your computer again.

4. Setup checks that the machine is x64, installs missing .NET 10 runtimes, installs and starts the MCP server in the QA user's desktop session, creates the SMB share `\\<address>\wpf-qa`, runs `qa-vm-setup.ps1`, and checks the machine with a test WPF application.

### Connect your MCP client

- **Claude Code**:

  ```powershell
  claude mcp add --transport http my-vm http://<address>:5765/mcp --header "Authorization: Bearer <token>"
  ```

- **Other clients**: Add the server from `%LOCALAPPDATA%\WpfToolsMcp\vms\my-vm\mcp-client.json`, which contains the access token.

If you used `--listen Loopback`, point the client at `http://127.0.0.1:5765/mcp` and keep the SSH tunnel command printed by `vm setup` running while the client uses the server. Restart your MCP client.

### Run apps and collect output

1. Publish your application to the `apps` subfolder of the shared folder:

   ```powershell
   dotnet publish .\MyApp.csproj -c Release -o \\<address>\wpf-qa\apps\MyApp
   ```

2. Call `get_server_environment` through the MCP server. Launch `\\<address>\wpf-qa\apps\MyApp\MyApp.exe` with `launch_app`, confirm it works with `take_screenshot`, and close it with `close_app`.

3. Take a snapshot or checkpoint in your hypervisor so you can return to this clean state.

- To deploy a new build, publish or copy updated binaries to `\\<address>\wpf-qa\apps\<app>` and pass that path to `launch_app`.
- The server can only write screenshots, sequences, and traces to paths it can access. Save them under `\\<address>\wpf-qa` (`\\<address>\wpf-qa\artifacts` by default). Paths outside the shared folder refer to paths on the VM, not on your computer.

### Daily commands

- **Check the VM** (MCP server, unlocked desktop, shared folder, WPF inspection, mouse and keyboard input, and screenshots):

  ```powershell
  wpf-tools-mcp vm check --name my-vm
  ```

- **Restart Windows and wait for the desktop** (needs automatic logon or a manual logon in the VM console):

  ```powershell
  wpf-tools-mcp vm restart --name my-vm
  ```

- **Revert to a snapshot**: Restore your clean snapshot in your hypervisor, then run `wpf-tools-mcp vm check --name my-vm`.
- **Update the server**: Update `wpf-tools-mcp` on your computer, then run `wpf-tools-mcp vm setup --computer-name <address> --name my-vm` again with the same flags. Setup keeps your existing access token and shared folder. Take a new snapshot afterwards.
- **Remove the setup**:

  ```powershell
  wpf-tools-mcp vm remove --name my-vm
  ```

  This removes the server, its settings, and the automatic logon from the machine, and the saved password and token from your computer. The VM itself stays, and so do `C:\WpfQa`, the .NET runtimes, the power and lock settings, and OpenSSH Server. An automatic logon that was on before the first setup stays too. If the machine no longer exists, add `--local-only`.

### Network security

HTTP has no encryption, so anyone who can read the network traffic can read the access token. Plain HTTP is acceptable on a trusted host-only or local VM network. On untrusted networks, run `vm setup` with `--listen Loopback` and connect through the SSH tunnel command that setup prints.

## One-prompt setup

Paste this prompt into your coding agent, such as Claude Code:

```text
Set up a Windows QA VM for testing this WPF application with WPF Tools MCP.

1. First ask me whether the VM is a Hyper-V VM on this computer, and whether I
   installed the global tool wpf-tools-mcp or use dnx. With dnx, replace
   "wpf-tools-mcp" with "dotnet dnx MkDevForge.WpfToolsMcp --prerelease --yes"
   in every command below, and also in mcp-client.json for a Hyper-V VM.

2. Inspect this repository to find what the application needs on the VM:
   target frameworks, runtimes, packages, native or COM dependencies, fonts,
   databases, services, config files, licenses, hardware, language, screen size,
   and DPI needs. Note that "wpf-tools-mcp vm setup" installs the .NET 10 Desktop
   and ASP.NET Core x64 runtimes automatically.

3. Ask me only for information you cannot find in the repository:
   - for a Hyper-V VM on this computer: the VM name,
   - for any other VM or machine: the IP address or host name and the QA user name,
   - licenses, test accounts, and test data the application needs.
   Never ask me for the QA user password, and never handle that password.

4. Write qa-vm-setup.ps1 for what the application needs on the VM:
   - Use Windows PowerShell 5.1 syntax only.
   - Design it to run non-interactively as administrator in session 0.
   - Make it safe to run more than once.
   - Exit with 0 when nothing is left to do, or 3010 if Windows must restart.
     After the restart, setup runs the script again.
   - Put no secrets in the file.
   - Download installers only from official sources and verify their Authenticode
     signatures before running them. Note: without internet in the VM, the script
     cannot download installers.
   - On the SSH path, read local setup files from C:\WpfQa\shared if needed.
   - Screen resolution and DPI cannot be set reliably from session 0; if the
     application needs specific values, tell me to set them inside the VM.

5. Show me qa-vm-setup.ps1 and wait for my approval before proceeding.

6. After I approve, give me the exact "wpf-tools-mcp vm setup" command to run
   in my own terminal, because the first run prompts for the QA user password:
   - Hyper-V (run in PowerShell 7.3+ as administrator):
     wpf-tools-mcp vm setup --hyper-v-vm "<VM name>" --name <name> --app-setup .\qa-vm-setup.ps1
   - SSH (run in PowerShell 7.3+):
     wpf-tools-mcp vm setup --computer-name <address> --name <name> --app-setup .\qa-vm-setup.ps1
   Wait for me to run it and report the result.

7. SSH path only: if the command writes Prepare-QaMachine.ps1 and stops, tell me to:
   - copy Prepare-QaMachine.ps1 to the VM,
   - log on to the VM as the QA user, open PowerShell as administrator, and run:
     powershell -ExecutionPolicy Bypass -File .\Prepare-QaMachine.ps1
   - run the same "wpf-tools-mcp vm setup" command on my computer again.

8. After setup succeeds:
   - Hyper-V: tell me to add the server to Claude Code with
     "claude mcp add <name> -- wpf-tools-mcp vm connect --name <name>"
     (or configure another client from %LOCALAPPDATA%\WpfToolsMcp\vms\<name>\mcp-client.json)
     and restart the client.
   - SSH: tell me to add the server from
     %LOCALAPPDATA%\WpfToolsMcp\vms\<name>\mcp-client.json and restart the client.
     Never print the access token from mcp-client.json. If we used
     --listen Loopback, remind me to keep the printed SSH tunnel open.
   - Wait until I confirm the MCP server is connected.
   - Hyper-V: build the application and launch it through the MCP server from
     its normal build path on my computer.
   - SSH: publish the application to \\<address>\wpf-qa\apps\<app> and launch
     it from that path through the MCP server.
   - Take a screenshot, confirm that the application renders and works, and
     close it.
   - SSH path only: tell me to take a snapshot of the VM now.
```

## Setup flags

| Flag | Path | Effect |
|---|---|---|
| `--name <name>` | Both | Name of the settings folder (`%LOCALAPPDATA%\WpfToolsMcp\vms\<name>`) and of the MCP server in your client. |
| `--app-setup <path>` | Both | Runs a script on the VM for app dependencies. If it returns `3010`, setup restarts Windows and runs the script again, up to three times. The output goes to `app-setup.log` in the settings folder. |
| `--tool-profile diagnostics` | Both | Installs the `diagnostics` profile with all tools instead of the default `core` profile. |
| `--disable-automatic-updates` | Both | Turns off Windows automatic updates on the VM. |
| `--no-auto-logon` | Both | Does not configure automatic logon for the QA user. |
| `--ask-password` | Both | Prompts for the QA user and password again instead of reusing the saved credential. |
| `--credential-file <path>` | Both | Reads the QA user and password from a file instead of a prompt. See [Setup without a prompt](#setup-without-a-prompt). |
| `--no-checkpoint` | Hyper-V | Skips replacing the `wpf-qa-clean` checkpoint. |
| `--listen Loopback` | SSH | Accepts MCP clients only through an SSH tunnel. Does not apply to Hyper-V. |
| `--accept-new-host-key` | SSH | Accepts a new SSH host key. Use it after you reinstall the machine or return it to a state from before the setup. |

### Setup without a prompt

For a script or an agent, give setup the QA user in one of these ways:

- Set the environment variables `WPF_QA_USER` and `WPF_QA_PASSWORD`. `Prepare-QaMachine.ps1` reads `WPF_QA_PASSWORD` too.
- Run `Get-Credential | Export-Clixml qa-user.xml` once, and pass `--credential-file qa-user.xml`. Windows encrypts the password for your user on this computer.

Without them, setup stops with an error if nobody can type.

## Example `qa-vm-setup.ps1`

This example installs the x64 .NET 8 Desktop Runtime if missing (needs internet in the VM) and, on the SSH path, copies a non-secret config file from `C:\WpfQa\shared\setup`. Because .NET 8 reached end of support in November 2026, this runtime step is only for applications that still target it. Adapt the script to what your application needs.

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

## Working with the VM

- **One agent per VM**: A VM has one desktop, one mouse, and one keyboard, so one MCP client at a time can use it. The first tool call takes the VM. Other clients get the error `vm_busy`, which names the client and its last call. The VM is free again when the client disconnects, calls `vm_lease` with `release`, or makes no call for 5 minutes. To take the VM from a client that is stuck, tell your agent to call `vm_lease` with `takeOver`. `get_server_environment` and `vm check` show who uses the VM.
- **Scripts**: `wpf-tools-mcp vm call --name my-vm --tool <tool> --arguments '<JSON>'` calls one tool and writes the result as JSON. In PowerShell 7, put the JSON in single quotes without backslashes: `--arguments '{ "sessionId": "..." }'`. For long JSON, use `--arguments-file <file>`.
- **Old files**: The server and the connection delete screenshots, sequences, and traces in their `artifacts` folders after 14 days.
- **No elevated applications**: The server in the VM runs without administrator rights, so it cannot test an application that runs as administrator.
- **Inline screenshots**: `take_screenshot` with `includeImage=true` returns the picture to the agent directly.
- **Display and console**: Set screen resolution and DPI scale inside the VM if your application needs specific values. Use your hypervisor's basic console window to watch the VM. Closing Remote Desktop or a Hyper-V enhanced session locks or disconnects the QA desktop, and minimizing Remote Desktop can stop rendering. Do not click, type, or change window focus in the VM while tests run.

## Changes made by setup

### In the VM (both paths)

- Enables automatic logon for the QA user with the password stored as an LSA secret, unless `--no-auto-logon` is set.
- Turns off sleep, display timeout, hibernate, lock screen, screen saver, and toast notifications for the QA user.
- Turns off firewall listen notifications.
- Turns off Windows automatic updates if `--disable-automatic-updates` is set.
- Installs missing .NET 10 Desktop and ASP.NET Core x64 runtimes and runs your `--app-setup` script if provided.
- Registers the scheduled task `\WpfToolsMcp\MCP server` to start the server headless in the QA user's desktop session at logon. Server logs go to `C:\ProgramData\WpfToolsMcp\server\logs\server.log`.

### Hyper-V path

- **On your computer**: Adds one registry key under `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Virtualization\GuestCommunicationServices` that registers the socket, and creates `%LOCALAPPDATA%\WpfToolsMcp\vms\my-vm`. The socket needs the access token, which is stored in that folder and encrypted for your Windows user.
- **In the VM**: No SSH, no SMB share, and no firewall rules.

### SSH path

- **In the VM**: Installs and starts OpenSSH Server and authorizes your host SSH public key (`~/.ssh/wpf-tools-qa_ed25519.pub`).
- **In the VM**: Adds inbound firewall rules for SSH on port 22, MCP HTTP on port 5765 unless `--listen Loopback` is set, and SMB on port 445, scoped to the local subnet or host IP. Windows's built-in SSH rule may still allow private networks.
- **In the VM and on your computer**: Shares `C:\WpfQa\shared` as `\\<address>\wpf-qa` over SMB and stores the SMB credential in Windows Credential Manager on your computer.

## Troubleshooting

| Symptom | Cause | Fix |
|---|---|---|
| `'wpf-tools-mcp vm' needs PowerShell 7.3 or later` | `pwsh` is not installed or not on `PATH`. | Install PowerShell 7 with `winget install Microsoft.PowerShell` and open a new terminal. |
| Antivirus flags or blocks `server\snoop\Snoop.InjectorLauncher.x64.exe` | Some antivirus programs flag the Snoop injector as a false positive. | Allow `server\snoop\Snoop.InjectorLauncher.x64.exe` in your antivirus software. On a managed computer, ask IT to allow it. |
| `vm setup` writes `Prepare-QaMachine.ps1` and stops | OpenSSH Server is not running on the VM, or the SSH key is not authorized yet. | Copy `Prepare-QaMachine.ps1` to the VM, run `powershell -ExecutionPolicy Bypass -File .\Prepare-QaMachine.ps1` in an elevated PowerShell as the QA user, then run `vm setup` again. |
| `OpenSSH Server could not be installed` or `OpenSSH.Server capability is not available` | WSUS, a policy, or the Windows image blocks Features on Demand. | Install OpenSSH Server on the VM from `https://github.com/PowerShell/Win32-OpenSSH/releases` and run the preparation script or `vm setup` again. |
| `The SSH host key of <address> changed` | You rebuilt the VM, returned it to a state from before the setup, or another machine uses the address. | If you expect the change, run `vm setup` again with `--accept-new-host-key`. |
| `Nothing answers at <address>:5765` | The machine is off, has another address, or lost its setup after a reset. | Start the machine and check its address, or run `vm setup` again. |
| `Hyper-V does not let this process manage VMs` | PowerShell is not elevated, and your account is not in the group "Hyper-V Administrators". | Open PowerShell as administrator, or add your account to the group and log on again. |
| `vm_busy` | Another MCP client uses the VM. | Wait, close that client, or tell your agent to take the VM over. |
| `The host cannot open \\<address>\wpf-qa` | Windows already holds an SMB connection to `<address>` with another user name, or a policy blocks NTLM. | Run `net use \\<address> /delete` and run `vm setup` again. If a policy blocks NTLM, use a domain-joined machine. |
| `The server reports that the desktop is not available` (`session_locked`, `session_disconnected`, `secure_desktop_active`, or `screensaver_running`) | The QA desktop is locked, disconnected after closing Remote Desktop or an enhanced session, or showing a UAC prompt. | Log on as the QA user in the hypervisor's basic console and unlock the desktop, or run `wpf-tools-mcp vm restart --name <name>`. |
| `The server runs in session 0` or waiting for a logged-on desktop times out | The QA user has no interactive desktop session, for example with `--no-auto-logon`. | Log on as the QA user in the VM console, or run `vm setup` without `--no-auto-logon`. |
| `The server did not start listening on port 5765` | The server exited on startup. | Check `C:\ProgramData\WpfToolsMcp\server\logs\server.log` on the VM, fix the error, and run `vm setup` again. |
| `The server command line has characters that code page ... cannot represent` | The address or shared path contains characters outside the VM's OEM code page or unsupported `cmd.exe` characters. | Use an IP address or an ASCII-only host name for `--computer-name`. |
| `<script.ps1> failed on the machine with exit code <n>` | `qa-vm-setup.ps1` failed in Windows PowerShell 5.1 session 0 or returned an exit code other than `0` or `3010`. | Read the printed script output, fix `qa-vm-setup.ps1`, and run `vm setup` again. |
| `The password for <user> is not correct` | Setup saved the wrong password, or the password changed. | Run `vm setup` again with `--ask-password`. |
| `The machine must be x64` | The VM does not run x64 Windows, such as an ARM64 image. | Use a Windows 10 or 11 x64 VM. |
