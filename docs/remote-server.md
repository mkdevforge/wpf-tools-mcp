# Run the server on another machine

To set up your own VM with one command, see
[Test your WPF application on a VM](vm-setup-guide.md). This page describes the
server options and checks behind it.

## HTTP Transport

Use HTTP when the server runs on a different machine than the MCP client, for
example in a QA VM. Tools that send input or capture the screen need the
server to run in the desktop session of that machine. A process that SSH
starts runs in session 0 and cannot use the desktop. See
[remote-qa-vm.md](remote-qa-vm.md) for scripts that install the
server on a VMware VM, a Hyper-V VM, or another Windows machine, and start it
at logon.

```powershell
$env:WPF_TOOLS_MCP_HTTP_TOKEN = '<at least 32 random characters>'
wpf-tools-mcp --transport http --http-url http://0.0.0.0:5765/mcp
```

| Option | Environment variable | Meaning |
|---|---|---|
| `--transport stdio\|http` | `WPF_TOOLS_MCP_TRANSPORT` | The MCP transport. The default is `stdio`. |
| `--http-url <url>` | `WPF_TOOLS_MCP_HTTP_URL` | The address, port, and path to listen on. The default is `http://127.0.0.1:5765/mcp`. Use an IP address or `localhost`. HTTPS is not supported. |
| `--http-token-file <path>` | `WPF_TOOLS_MCP_HTTP_TOKEN` | The access token, at least 32 characters. The variable holds the token itself. An address other than loopback requires a token. |

When a token is set, clients must send `Authorization: Bearer <token>`. The
server answers `401` without it. It answers `403` to every request with an
`Origin` header, because MCP clients do not send one and browsers do. The
server keeps sessions and launched applications when a client disconnects, so
a client that connects again finds them with `list_sessions`.

A client configuration for Claude Code:

```powershell
claude mcp add --transport http wpf-tools-qa http://192.168.208.128:5765/mcp --header "Authorization: Bearer <token>"
```

## Artifact Files and Path Mapping

Screenshots, screenshot sequences, and traces are files. Tool responses give
their paths, and the client reads the files when it needs them. When the
caller gives no path, the server uses these folders:

| Files | Folder |
|---|---|
| Screenshots and sequences | `WPF_TOOLS_MCP_SCREENSHOT_DIR`, else `screenshots` in the artifact folder, else `%TEMP%\wpf-tools-mcp\screenshots` |
| Traces | `traces` in the artifact folder, else `%TEMP%` |

Set the artifact folder with `--artifact-dir <path>` or
`WPF_TOOLS_MCP_ARTIFACT_DIR`.

When the server and the client see the same folder under different paths, for
example a host folder that is shared into a VM, give the server a path map:

```powershell
wpf-tools-mcp --transport http --artifact-dir "\\vmware-host\Shared Folders\wpf-qa\artifacts" `
  --path-map "\\vmware-host\Shared Folders\wpf-qa=D:\wpf-qa\shared"
```

Each `--path-map serverPath=clientPath` maps one folder. Use the option more
than once for more folders, or separate entries with `|` in
`WPF_TOOLS_MCP_PATH_MAP`. The server then reports artifact paths under the
client path, also in sequence manifests. It also accepts client paths for
`exePath` and `workingDirectory` of `launch_app`, `outputPath`,
`outputDirectory`, and `screenshotOutputPath`. Other paths, for example in
`launch_app` arguments, stay unchanged. Paths outside the mapped folders are
server paths.

## HTTP Security

The HTTP transport gives every client that can reach the endpoint control of
the desktop that the server runs on. It accepts other machines only with an
access token, and it rejects requests from web pages. HTTP has no encryption,
so use it only on a network that you trust, such as the host-only network of
a local VM. Over other networks, use an SSH tunnel to a loopback endpoint.

## Interactive Desktop Readiness

Physical input, foreground activation, and screenshots need the server's
Windows session to have an active, unlocked, interactive desktop. Without one,
input is lost and captures can come back black. Before these effects, the
server checks its session. When it finds evidence that the desktop is not
usable, the operation fails with `interactive_desktop_unavailable` before any
physical input is sent. Screenshots fail before auto-scroll moves the target.
The detail names the operation and one reason:

| Reason | Meaning | Retryable |
|---|---|---|
| `service_session` | The server runs in session 0 (a Windows service). | No |
| `non_interactive_window_station` | The server runs outside `WinSta0`, for example under SSH. | No |
| `session_disconnected` | The session is disconnected, for example after a Remote Desktop window closed. | Yes |
| `session_not_active` | The session is in another non-active state. | Yes |
| `session_locked` | The session is locked. | Yes |
| `secure_desktop_active` | The lock screen or a UAC prompt owns input. | Yes |
| `input_desktop_mismatch` | Input goes to a different desktop than the server's. | Yes |
| `screensaver_running` | A screen saver is running. | Yes |

Semantic operations do not run this check. A check that Windows does not let
the server read never blocks an operation; it is listed in
`unverifiedChecks` instead.

`get_server_environment` reports this status together with the displays and
their adapters, the OS edition and build, the firmware system manufacturer and
product (virtual machines usually name their hypervisor there), and the WPF
render tier (`0` means software rendering, which is normal in a VM without GPU
acceleration). Call it first when the server runs on another machine or in a
VM.

A Remote Desktop client that is minimized can stop rendering while the session
still reports as active and unlocked. The check cannot detect this. On a QA
VM, use the hypervisor's console view, or keep the Remote Desktop window
restored.

To create a QA VM with VMware Workstation or Hyper-V, or to prepare an existing
Hyper-V VM or another Windows machine, see [remote-qa-vm.md](remote-qa-vm.md).
