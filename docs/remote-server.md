# Run the server on another machine

To set up a VM or spare Windows machine with one command, see
[Test your WPF application on a VM](vm-setup-guide.md). This page covers the
HTTP transport, path mapping, and desktop readiness checks behind it.

## HTTP transport

Use HTTP when the MCP server runs on a different machine than the client, such
as a QA VM. Tools that send physical input or capture the screen must run inside
that machine's interactive desktop session. A process started over SSH runs in
session 0 and cannot reach the desktop.

```powershell
$env:WPF_TOOLS_MCP_HTTP_TOKEN = '<at least 32 random characters>'
wpf-tools-mcp --transport http --http-url http://0.0.0.0:5765/mcp
```

| Option | Environment variable | Meaning |
|---|---|---|
| `--transport stdio\|http\|hyperv` | `WPF_TOOLS_MCP_TRANSPORT` | MCP transport. Defaults to `stdio`. `vm setup` uses `hyperv` in a Hyper-V VM. |
| `--http-url <url>` | `WPF_TOOLS_MCP_HTTP_URL` | Listen address, port, and path. Defaults to `http://127.0.0.1:5765/mcp`. Use an IP address or `localhost`. The server does not support HTTPS. |
| `--http-token-file <path>` | `WPF_TOOLS_MCP_HTTP_TOKEN` | Access token of at least 32 characters, as plain text or as a `PSCredential` from `Export-Clixml`. The environment variable holds the token itself. Any listen address other than loopback requires a token. |

When a token is configured, clients must send `Authorization: Bearer <token>`
or the server answers `401`. The server also answers `403` to every request
with an `Origin` header, since browsers send `Origin` and MCP clients do not.
Disconnecting leaves sessions and launched applications running, so a
reconnecting client can pick them up again with `list_sessions`. Sessions do not
survive a restart of the server. Then use `attach_to_app`.

One client at a time can use the desktop. Other clients get the error `vm_busy`
until the first client disconnects, calls `vm_lease` with `release`, or makes no
call for 5 minutes. `get_server_environment` and `list_sessions` always work.
`vmLease` in `get_server_environment` has `held: false` when no client uses the
desktop.

Example client configuration for Claude Code:

```powershell
claude mcp add --transport http wpf-tools-qa http://192.168.208.128:5765/mcp --header "Authorization: Bearer <token>"
```

## Artifact files and path mapping

Screenshots, screenshot sequences, and traces write to files on disk. Tool
responses return those paths so the client can read the files when needed. When
a call omits an explicit output path, the server falls back to these folders:

| Files | Folder |
|---|---|
| Screenshots and sequences | `WPF_TOOLS_MCP_SCREENSHOT_DIR`, else `screenshots` under the artifact folder, else `%TEMP%\wpf-tools-mcp\screenshots` |
| Traces | `traces` under the artifact folder, else `%TEMP%` |

Set the artifact folder with `--artifact-dir <path>` or
`WPF_TOOLS_MCP_ARTIFACT_DIR`. With `--artifact-days <n>`, an HTTP server
deletes all files in this folder that are older than `n` days when it starts.
Without this option, it deletes nothing.

When the server and client see the same shared folder under different paths,
such as a host folder shared into a VM, configure a path map:

```powershell
wpf-tools-mcp --transport http --artifact-dir "\\vmware-host\Shared Folders\wpf-qa\artifacts" `
  --path-map "\\vmware-host\Shared Folders\wpf-qa=D:\wpf-qa\shared"
```

Each `--path-map serverPath=clientPath` entry maps one folder. Repeat the
option for additional folders, or separate entries with `|` in
`WPF_TOOLS_MCP_PATH_MAP`. The server reports artifact paths under the client
path, including entries inside sequence manifests, and translates client paths
passed to `exePath` and `workingDirectory` of `launch_app`, `outputPath`,
`outputDirectory`, and `screenshotOutputPath`. Other paths, such as arguments
passed to `launch_app`, stay unchanged. Paths outside the mapped folders remain
server paths.

## HTTP security

Any client that the HTTP endpoint accepts controls the desktop where the server
runs. Because the transport uses plain HTTP without
encryption, anyone who can observe the network traffic can read the access
token. Bind to a network address only on a trusted network, such as a local
VM's host-only network. Over any other network, bind the server to `127.0.0.1`
and connect through an SSH tunnel.

## Interactive desktop readiness

Physical input, foreground activation, and screenshots require an active,
unlocked, interactive Windows desktop. Without one, Windows drops input and
captures can come back black. Before running these operations, the server checks
its session and fails with `interactive_desktop_unavailable` if it finds
evidence that the desktop cannot be used. Physical input fails before sending
anything, and screenshots fail before auto-scroll moves the target. The error
detail names the operation and one reason:

| Reason | Meaning | Retryable |
|---|---|---|
| `service_session` | The server runs in session 0 as a Windows service. | No |
| `non_interactive_window_station` | The server runs outside `WinSta0`, for example under SSH. | No |
| `session_disconnected` | The session is disconnected, for example after closing a Remote Desktop window. | Yes |
| `session_not_active` | The session is in another non-active state. | Yes |
| `session_locked` | The session is locked. | Yes |
| `secure_desktop_active` | The lock screen or a UAC prompt owns input. | Yes |
| `input_desktop_mismatch` | Input goes to a different desktop than the server's. | Yes |
| `screensaver_running` | A screen saver is running. | Yes |

Semantic operations skip this check. If Windows denies the server permission to
read a check, the server does not block the operation. It lists the skipped
check in `unverifiedChecks` instead.

Call `get_server_environment` first when the server runs on another machine or
VM. It reports desktop readiness, the displays and their adapters, the OS
edition and build, the firmware system manufacturer and product, and the WPF
render tier. Virtual machines usually identify their hypervisor in the firmware
fields, and a render tier of `0` means software rendering, which is normal in a
VM without GPU acceleration.

A minimized Remote Desktop window can stop rendering while Windows still
reports the session as active and unlocked, and the readiness check cannot
detect that state. On a QA VM, watch the guest through the hypervisor's console
view, or keep the Remote Desktop window restored.

To create a QA VM with VMware Workstation or Hyper-V, or to provision an
existing Hyper-V VM or remote Windows machine with the repository scripts, see
[remote-qa-vm.md](remote-qa-vm.md).
