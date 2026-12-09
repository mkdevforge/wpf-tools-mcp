# QA machines

Run physical-input QA tests on a separate machine so the agent does not take
over your desktop. The MCP server runs inside the QA machine's desktop session
while your agent stays on the host and connects over HTTP. See
[ADR 0003](decisions/0003-remote-qa-in-a-virtual-machine.md) for the design.

To set up a VM with the installed global tool, or a Hyper-V VM without a network,
see
[Test your WPF application on a VM](vm-setup-guide.md). This page covers the
provisioning scripts in `scripts/vm`.

The scripts support three kinds of QA machine:

| Kind | Create or register | Shared folder | Reset |
|---|---|---|---|
| VMware VM | `New-WpfQaVm.ps1` creates it | VMware shared folder on the host | Snapshot `clean` |
| Hyper-V VM | `New-WpfQaHyperVVm.ps1` creates it, or `Register-WpfQaMachine.ps1 -HyperVVmName` | SMB share on the VM | Checkpoint `wpf-qa-clean`, or a restart |
| Remote machine | `Register-WpfQaMachine.ps1 -ComputerName` | SMB share on the machine | A restart |

All scripts require PowerShell 7.3 or later on the host and a Release build of
the Snoop injector:

```powershell
./scripts/build-snoop.ps1 -Configuration Release
```

Each machine's state lives under `%LOCALAPPDATA%\WpfToolsMcp\vms\<Name>`. The
default name is `wpf-tools-qa`. Pass `-VmName <Name>` to
`Install-WpfQaServer.ps1` and `Reset-WpfQaVm.ps1` for other machines.

## Create a VMware VM

This requires VMware Workstation Pro and a Windows 11 ISO, such as Windows 11
Enterprise Evaluation from the Microsoft Evaluation Center.

```powershell
./scripts/vm/New-WpfQaVm.ps1 -IsoPath D:\iso\Win11_Enterprise_Eval.iso -VmDirectory D:\VMs\wpf-tools-qa
```

The script runs unattended for about 20 to 40 minutes:

1. Downloads the .NET 10 SDK installer and checks its Microsoft signature.
2. Creates an SSH key at `~/.ssh/wpf-tools-qa_ed25519` if none exists.
3. Creates the VM with legacy BIOS, 4 vCPUs, 8 GB RAM, an 80 GB NVMe disk, NAT
   networking, and 3D acceleration.
4. Starts the VM headless and installs Windows from a generated
   `autounattend.xml` that skips Windows Setup's TPM and Secure Boot checks.
   VMware requires VM encryption for a virtual TPM, and UEFI boot from the
   Windows ISO waits for a keypress that VMware has no working command to send
   to the guest. BIOS boot starts Setup from a blank disk without prompting and
   makes no difference for WPF testing.
5. Runs `scripts/vm/guest/Setup-Guest.ps1` at first logon to install VMware
   Tools, the .NET 10 SDK, and OpenSSH Server, keep the session logged on,
   unlocked, and awake, and turn off the screen saver, notifications, and
   automatic updates. It also disables the Windows Time service so only VMware
   Tools manages the clock. Otherwise Windows Time resets the clock to the
   snapshot time after a revert.
6. Removes the setup media and deletes the setup ISO, which holds the guest
   password.
7. Starts the VM, checks the guest setup result, sets the display resolution to
   1920x1080, and verifies SSH access.
8. Installs the MCP server with `Install-WpfQaServer.ps1` and takes the `clean`
   snapshot of the running desktop. Pass `-SkipServer` to create the VM without
   the server.

The VM inherits your keyboard layout, regional format, and time zone. Use
`-InputLocale`, `-UserLocale`, `-TimeZone`, `-ScreenWidth`, and `-ScreenHeight`
to override them, and `-CpuCount`, `-MemoryMB`, and `-DiskGB` to change VM size.

If the script stops while waiting, run it again with the same `-VmDirectory`
and `-Resume`.

## Create a Hyper-V VM

This requires Windows Pro, Enterprise, or Education with Hyper-V enabled and a
Windows 11 ISO. Run the script in an elevated PowerShell:

```powershell
./scripts/vm/New-WpfQaHyperVVm.ps1 -IsoPath D:\iso\Win11_Enterprise_Eval.iso -VmDirectory D:\VMs\wpf-qa-hv
```

The default name is `wpf-qa-hv`. The script runs unattended:

1. Creates a virtual disk and applies the Windows image from the ISO directly
   without running Windows Setup.
2. Creates a generation 2 VM on the Default Switch with 4 vCPUs, 8 GB RAM, an
   80 GB disk, Secure Boot, and standard checkpoints.
3. Starts the VM, waits for the QA user's first logon, and deletes the answer
   file containing the password. Windows can install updates before that logon,
   which takes 10 minutes or more.
4. Installs the .NET 10 SDK over PowerShell Direct.
5. Registers the VM with automatic logon and without automatic updates, then
   restarts it.
6. Installs the MCP server and takes the `wpf-qa-clean` checkpoint. Pass
   `-SkipServer` to create the VM without the server.

If the ISO contains multiple Windows editions, pick one with `-ImageIndex`. If
the script stops after creating the VM, run it again with `-Resume`.

`Install-WpfQaServer.ps1` and `Reset-WpfQaVm.ps1` also need an elevated
PowerShell for a Hyper-V VM, or an account in the Hyper-V Administrators group.

## Register a Hyper-V VM or another machine

Use an existing Windows 10 or 11 machine, such as a Hyper-V VM with a GPU or a
test machine on your network. The QA user must be a local administrator.
Because the server drives that user's desktop, dedicate the account to QA.

For a Hyper-V VM on the same host, run in an elevated PowerShell or with an
account in the Hyper-V Administrators group:

```powershell
./scripts/vm/Register-WpfQaMachine.ps1 -HyperVVmName 'QA Win11' -Name wpf-qa-hv -AutoLogon
```

For another Windows machine:

```powershell
./scripts/vm/Register-WpfQaMachine.ps1 -ComputerName qa-box.example.com -Name qa-box -AutoLogon
```

The script asks for the QA user's credential. Enter `COMPUTER\user` for a local
account or `DOMAIN\user` for a domain account. The script then:

1. Stores the credential encrypted with DPAPI so only your Windows user can
   read it. The host uses it to open the SMB share on the machine.
2. Creates an SSH key at `~/.ssh/wpf-tools-qa_ed25519` if none exists.
3. Prepares the machine with `scripts/vm/guest/Initialize-QaMachine.ps1`:
   - Installs OpenSSH Server and authorizes the SSH key.
   - On a Hyper-V VM, allows SSH from the local subnet on every network profile.
     Windows treats the Default Switch as a public network, where its built-in
     SSH rule does not apply. On an external switch, the local subnet is your
     real network.
   - Keeps the QA user's desktop awake and unlocked, with no screen saver or
     notifications.
   - With `-AutoLogon`, configures automatic logon for the QA user at every
     boot. Windows stores the password as an LSA secret rather than plain text
     in the registry.
   - With `-DisableAutomaticUpdates`, turns off Windows automatic updates. Do
     not use this option on a machine managed by your IT department.
   - On a Hyper-V VM, turns off Secure Time Seeding while keeping the Windows
     Time service running for Hyper-V time synchronization.
4. Verifies SSH access and saves the machine configuration.

On a Hyper-V VM, preparation runs over PowerShell Direct, which requires an
elevated PowerShell on the host. On a remote machine where key-based SSH
already works, preparation runs over SSH and sends the automatic-logon password
over standard input rather than on a command line. In that case, it leaves
Windows's built-in SSH firewall rule unchanged.

If key-based SSH does not work on a remote machine yet, the script prints the
SSH error, writes a self-contained
`%LOCALAPPDATA%\WpfToolsMcp\vms\<Name>\Prepare-QaMachine.ps1` script without
any password, and exits. Copy `Prepare-QaMachine.ps1` to the machine, log on as
the QA user, open PowerShell as administrator, and run:

```powershell
powershell -ExecutionPolicy Bypass -File .\Prepare-QaMachine.ps1
```

When the host can determine its IPv4 address on the machine's network,
`Prepare-QaMachine.ps1` adds an inbound firewall rule allowing SSH from that
host address. Otherwise, set the network profile to private or add an SSH rule
for the host manually. After the script finishes, run
`Register-WpfQaMachine.ps1` again.

Re-registering a machine under the same name preserves existing server settings
such as the port and listen mode. To prepare the machine manually instead, run
`scripts/vm/guest/Initialize-QaMachine.ps1` on it and pass `-SkipInitialize` to
`Register-WpfQaMachine.ps1`.

If WSUS or a policy blocks Features on Demand and OpenSSH Server cannot be
installed, install it from
[Win32-OpenSSH](https://github.com/PowerShell/Win32-OpenSSH/releases) and rerun
preparation.

## Install or update the MCP server

```powershell
./scripts/vm/Install-WpfQaServer.ps1 -VmName <Name>
```

`New-WpfQaVm.ps1` and `New-WpfQaHyperVVm.ps1` run this script for you unless
you pass `-SkipServer`. Run it again after changing server code:

1. Publishes a self-contained Release build of the server from this repository,
   so the QA machine needs no .NET runtime.
2. Sets up the shared folder.
3. Creates a random access token, or keeps the existing one unless you pass
   `-NewToken`.
4. Installs the server on the machine and registers a scheduled task that starts
   it headless in the QA user's desktop session at logon. A loop in the launcher
   restarts the server after 10 seconds if it exits.
5. Verifies the server from the host over HTTP.
6. Replaces the `clean` snapshot on VMware or the `wpf-qa-clean` checkpoint on
   Hyper-V so a revert returns to a running server. Pass `-NoSnapshot` to keep
   the existing snapshot or checkpoint. Remote machines do not get snapshots.

By default the server listens on port 5765 with the `core` tool profile. Change
them with `-Port` and `-ToolProfile diagnostics`.

At the end, the script prints the server URL and a `claude mcp add` command,
and writes a client configuration containing the token to
`%LOCALAPPDATA%\WpfToolsMcp\vms\<Name>\mcp-client.json`:

```json
{
  "mcpServers": {
    "wpf-tools-qa": {
      "type": "http",
      "url": "http://192.168.208.128:5765/mcp",
      "headers": { "Authorization": "Bearer <token>" }
    }
  }
}
```

### Network access and the SSH tunnel

The firewall rules for the MCP port and SMB allow connections only from the
machine's local subnet and from the host that ran the installation. If the host
address changes, run `Install-WpfQaServer.ps1` again.

Because HTTP has no encryption, anyone who can read the network traffic can
read the access token. Plain HTTP is acceptable on the host-local network of a
local VM. For a remote machine, bind the server to loopback:

```powershell
./scripts/vm/Install-WpfQaServer.ps1 -VmName qa-box -Listen Loopback
```

The server then accepts connections only from the machine itself, and clients
connect to `http://127.0.0.1:5765/mcp` through the
`ssh ... -N -L 5765:127.0.0.1:5765 ...` tunnel printed by the script. Keep the
tunnel open while the MCP client uses the server.

## Shared folder and paths

The server writes screenshots, screenshot sequences, and traces to the
`artifacts` subfolder of the shared folder and reports them under host paths so
the agent can open them directly. Put builds of your application under test in
the `apps` subfolder and pass the host path to `launch_app`. The server runs
the executable from its own view of the folder.

| Kind | Host path | Path on the QA machine |
|---|---|---|
| VMware VM | `%LOCALAPPDATA%\WpfToolsMcp\vms\<Name>\shared`, or `-SharedFolder` | `\\vmware-host\Shared Folders\wpf-qa` |
| Hyper-V VM, remote machine | `\\<address>\wpf-qa` | `C:\WpfQa\shared`, or `-GuestSharedFolder` |

For an SMB share, the install script saves the QA user's credential for the
machine's address in Windows Credential Manager via the Windows API, so the
host and MCP client can open `\\<address>\wpf-qa` without a prompt. If
Windows reports that multiple connections to a server with different user names
are not allowed, run `net use \\<address> /delete` and run the install script
again.

Paths outside the shared folder refer to paths on the QA machine. An
`outputPath` on `C:`, for example, writes to the QA machine's `C:` drive.

The server launches from a batch file that `cmd.exe` reads in the QA machine's
OEM code page. Shared folder paths can include characters such as `ä` and `ö`
when that code page supports them, as code pages 437 and 850 do, and the
install script stops with an error if a path contains characters the code page
cannot represent.

## Reset the machine

Reset the machine before a QA run to start from a known desktop:

```powershell
./scripts/vm/Reset-WpfQaVm.ps1 -VmName <Name>
```

On a VMware VM, the script reverts to the `clean` snapshot. On a Hyper-V VM, it
restores the `wpf-qa-clean` checkpoint, or restarts Windows if no checkpoint
exists. On a remote machine, it restarts Windows.

Pass `-Restart` to reboot Windows instead of reverting, which requires
automatic logon. Either way, the script waits until the server reports an
available desktop. A VMware revert to `clean` takes about 10 seconds, while a
restart takes 40 to 60 seconds.

## Use the machine

- Call `get_server_environment` first to check desktop readiness, displays, and
  the WPF render tier.
- To watch a VMware VM, open its `.vmx` file in VMware Workstation. The window
  attaches to the running VM, and closing it leaves the VM running with an
  unlocked guest desktop.
- To watch a Hyper-V VM, use a basic session in Virtual Machine Connection. An
  enhanced session is a Remote Desktop session that leaves the QA desktop
  locked when closed.
- Do not connect with Remote Desktop. Closing the window locks the session, and
  minimizing it stops rendering.
- Server logs live at `C:\ProgramData\WpfToolsMcp\server\logs\server.log` on
  the QA machine, with the previous log in `server.previous.log`.
- Evaluation editions of Windows expire after 90 days. Create a fresh VM with
  the same command rather than updating the existing VM, because Windows Update
  has caused VMs to fail to boot.

## Hyper-V notes

Testing covered a Windows 11 Pro 26H2 host with a Windows 11 Enterprise 26H2 VM
without a GPU: creation, registration, server installation, and resets using
both standard checkpoints and restarts. A checkpoint reset took 33 to 63
seconds, and a restart took 43 to 53 seconds. The notes below on GPUs and
production checkpoints come from Microsoft documentation and community reports
rather than direct testing.

### Checkpoints

Only standard checkpoints preserve the running desktop. With production
checkpoints, a reset boots the VM from the checkpoint and starts the server at
automatic logon. Hyper-V can refuse checkpoints for a VM with an assigned GPU.
In that case the install script prints a warning and `Reset-WpfQaVm.ps1`
restarts the VM instead.

### Address resolution

On the Default Switch, a VM's IP address can change when the host restarts. The
scripts use `<computer>.mshome.net` when it resolves to the VM and fall back to
the IP address otherwise. If the address changes, `Reset-WpfQaVm.ps1` prints a
warning. Rerun `Install-WpfQaServer.ps1` to update the client configuration, or
pass `-Address` to `Register-WpfQaMachine.ps1` for a fixed address.

### GPU partitioning

With a GPU partition, the console session can lack a display path, so screen
captures can come back black while `PrintWindow` captures still work. Check
`get_server_environment` and compare a `screen` and a `printWindow` screenshot
before relying on screen captures.

### Time synchronization

Hyper-V time synchronization relies on the Windows Time service, so machine
preparation leaves that service running.

## Files on the host

The scripts store state in `%LOCALAPPDATA%\WpfToolsMcp\vms\<Name>`:

| File | Content |
|---|---|
| `vm.json` | Machine kind, VMX path or Hyper-V VM name, guest user, address, SSH key, shared folder, server URL, and snapshot name. |
| `guest-credential.xml` | Guest password, encrypted with DPAPI so only your Windows user can read it. |
| `http-token.xml` | MCP access token, encrypted with DPAPI so only your Windows user can read it. |
| `mcp-client.json` | MCP client configuration with the token in plain text. |
| `known_hosts` | Guest SSH host key. |
| `Prepare-QaMachine.ps1` | Remote machines only, written when key-based SSH does not work yet. Holds no password. |
| `setup-result.json`, `setup.log` | VMware VMs only: result and log of guest setup. |
| `shared` | VMware VMs only: host folder mapped into the VM as `\\vmware-host\Shared Folders\wpf-qa`. |

To print the guest password:

```powershell
(Import-Clixml "$env:LOCALAPPDATA\WpfToolsMcp\vms\wpf-tools-qa\guest-credential.xml").GetNetworkCredential().Password
```

## Run the remote smoke test

`RemoteServerSmokeTests` drives the test application on the QA machine over
HTTP. It tests physical input, the injected agent, both capture modes,
sequences, traces, and host path mapping. Install the server with
`-ToolProfile diagnostics`, then run:

```powershell
$state = "$env:LOCALAPPDATA\WpfToolsMcp\vms\wpf-tools-qa"
$machine = Get-Content -Raw "$state\vm.json" | ConvertFrom-Json
$env:WPF_TOOLS_MCP_REMOTE_URL = $machine.serverUrl
$env:WPF_TOOLS_MCP_REMOTE_TOKEN = (Import-Clixml "$state\http-token.xml").GetNetworkCredential().Password
$env:WPF_TOOLS_MCP_REMOTE_SHARED_DIR = $machine.sharedFolder
dotnet test tests/WpfToolsMcp.SnapshotTests -c Release --filter FullyQualifiedName~RemoteServerSmokeTests
```

With `-Listen Loopback`, open the SSH tunnel before running the test.
