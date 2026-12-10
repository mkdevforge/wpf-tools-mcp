using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

/// <summary>
/// "wpf-tools-mcp vm": sets up a VM or another Windows machine that the user provides. The work is
/// in the PowerShell scripts of the "vm" folder; this class selects the script and converts options
/// such as --computer-name to PowerShell parameters such as -ComputerName.
/// </summary>
internal static class VmCommand
{
    private const string Usage = """
        Use WPF Tools MCP on your own VM or another Windows machine.

          wpf-tools-mcp vm setup --hyper-v-vm <VM name> [--name <name>] [--app-setup <script.ps1>]
              For a Hyper-V VM on this computer. The VM needs no network. Run it the first time
              as administrator.

          wpf-tools-mcp vm setup --computer-name <address> [--name <name>] [--app-setup <script.ps1>]
              For any other VM or Windows machine, over SSH.

              Both commands prepare the machine, install the MCP server, run your script for what
              your application needs, and check the result. Run them again to update the machine.
              --app-setup <script.ps1>     Runs on the machine with administrator rights.
              --tool-profile diagnostics   Installs the server with the full tool surface.
              --listen Loopback            Accepts clients only through an SSH tunnel (not for Hyper-V).
              --no-checkpoint              Does not replace the checkpoint "wpf-qa-clean" (Hyper-V only).
              --disable-automatic-updates  Turns Windows Update off on the machine.
              --no-auto-logon              Does not log the QA user on at every start.
              --ask-password               Asks for the QA user again, for example after a typo.
              --credential-file <file>     Reads the QA user from a file instead of a prompt. Create it
                                           with: Get-Credential | Export-Clixml <file>
                                           Or set WPF_QA_USER and WPF_QA_PASSWORD in the environment.
              --accept-new-host-key        Accepts a new SSH host key, for a machine that you installed
                                           again or reset (not for Hyper-V).

          wpf-tools-mcp vm connect --name <name>
              The command for your MCP client, after a setup with --hyper-v-vm.

          wpf-tools-mcp vm check --name <name>
              Tests the machine with a small application: mouse, keyboard, and screenshot.

          wpf-tools-mcp vm restart --name <name>
              Restarts Windows on the machine and waits until the server is ready.

          wpf-tools-mcp vm reset --name <name>
              Restores the checkpoint "wpf-qa-clean" of a Hyper-V VM. Restarts other machines.

          wpf-tools-mcp vm call --name <name> --tool <tool> [--arguments <JSON> | --arguments-file <file>]
              Calls one MCP tool and writes the result as JSON, for scripts. In PowerShell 7:
              --arguments '{ "sessionId": "..." }'

          wpf-tools-mcp vm remove --name <name> [--local-only]
              Removes the server and its settings from the machine and from this computer. The VM
              stays. --local-only is for a machine that no longer exists.

        For a Hyper-V VM, setup, restart, reset, and remove need PowerShell as administrator, or an
        account in the group "Hyper-V Administrators".

        The machine needs Windows 10 or 11 (x64) and a QA user who is an administrator.
        This computer needs PowerShell 7.3 or later, and the OpenSSH client for --computer-name.
        """;

    internal static int Run(string[] args)
    {
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h" || args.Skip(1).Any(arg => arg is "--help" or "-h"))
        {
            Console.WriteLine(Usage);
            return 0;
        }

        if (args[0] == "connect")
        {
            return Connect(args[1..]);
        }

        var scripts = Path.Combine(AppContext.BaseDirectory, "vm");
        var probe = Path.Combine(AppContext.BaseDirectory, "vm-probe");
        var server = Path.Combine(AppContext.BaseDirectory, "server");
        (string Script, string[] Defaults)? command = args[0] switch
        {
            "setup" when args.Any(arg => arg.StartsWith("--hyper-v-vm", StringComparison.OrdinalIgnoreCase)) =>
                ("Setup-WpfQaHyperVVm.ps1", ["-ServerDirectory", server, "-ProbeDirectory", probe]),
            "setup" => ("Setup-WpfQaMachine.ps1", ["-ServerDirectory", server, "-ProbeDirectory", probe]),
            "check" => ("Test-WpfQaMachine.ps1", ["-ProbeDirectory", probe, "-ServerDirectory", server]),
            "restart" => ("Reset-WpfQaVm.ps1", ["-Restart", "-ServerDirectory", server]),
            "reset" => ("Reset-WpfQaVm.ps1", ["-ServerDirectory", server]),
            "call" => ("Invoke-WpfQaTool.ps1", ["-ServerDirectory", server]),
            "remove" => ("Remove-WpfQaMachine.ps1", []),
            _ => null
        };
        if (command is not { } selected)
        {
            Console.Error.WriteLine($"Unknown command 'vm {args[0]}'.");
            Console.Error.WriteLine(Usage);
            return 1;
        }

        var pwsh = ResolveExecutableFromPath("pwsh.exe");
        if (pwsh is null)
        {
            Console.Error.WriteLine("'wpf-tools-mcp vm' needs PowerShell 7.3 or later. Install it with: winget install Microsoft.PowerShell");
            return 1;
        }

        var startInfo = new ProcessStartInfo(pwsh) { UseShellExecute = false };
        foreach (var argument in (string[])["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(scripts, "Invoke-VmCommand.ps1"), selected.Script,
                     .. args.Skip(1).SelectMany(ToPowerShellArguments), .. selected.Defaults])
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(startInfo)!;
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Win32Exception)
        {
            Console.Error.WriteLine("'wpf-tools-mcp vm' needs PowerShell 7.3 or later. Install it with: winget install Microsoft.PowerShell");
            return 1;
        }
    }

    /// <summary>Connects an MCP client over stdio to the server in a Hyper-V VM.</summary>
    private static int Connect(string[] args)
    {
        if (args is not ["--name", var name] || name.Length == 0 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')) || name.StartsWith('.'))
        {
            Console.Error.WriteLine("Use: wpf-tools-mcp vm connect --name <name>");
            return 1;
        }

        var state = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WpfToolsMcp", "vms", name);
        var infoPath = Path.Combine(state, "vm.json");
        if (!File.Exists(infoPath))
        {
            Console.Error.WriteLine($"No VM has the name '{name}'. Run 'wpf-tools-mcp vm setup' first.");
            return 1;
        }

        using var info = JsonDocument.Parse(File.ReadAllText(infoPath));
        if (!info.RootElement.TryGetProperty("listen", out var listen) || listen.GetString() != "HyperV")
        {
            Console.Error.WriteLine($"'{name}' uses HTTP. Connect your MCP client with {Path.Combine(state, "mcp-client.json")}.");
            return 1;
        }

        var startInfo = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "server", "WpfToolsMcp.McpServer.exe")) { UseShellExecute = false };
        foreach (var argument in (string[])["--connect-hyperv-vm", info.RootElement.GetProperty("hyperVVmId").GetString()!,
                     "--hyperv-port", info.RootElement.GetProperty("port").GetInt32().ToString(CultureInfo.InvariantCulture),
                     "--http-token-file", GetTokenPath(state),
                     "--shared-folder", info.RootElement.GetProperty("sharedFolder").GetString()!])
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)!;
        process.WaitForExit();
        return process.ExitCode;
    }

    /// <summary>Setup replaces the plain text token of 0.1.0-preview.30 with an encrypted one.</summary>
    private static string GetTokenPath(string state)
    {
        var encrypted = Path.Combine(state, "http-token.xml");
        var plain = Path.Combine(state, "http-token.txt");
        return File.Exists(plain) && !File.Exists(encrypted) ? plain : encrypted;
    }

    /// <summary>Resolves an executable from PATH, explicitly ignoring the current working directory.</summary>
    internal static string? ResolveExecutableFromPath(string executableName)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        foreach (var rawEntry in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var entry = rawEntry.Trim().Trim('"');
            if (string.IsNullOrEmpty(entry) || entry == "." || !Path.IsPathFullyQualified(entry))
            {
                continue;
            }

            try
            {
                var candidate = Path.Combine(entry, executableName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
            }
        }

        return null;
    }

    /// <summary>Converts --computer-name to -ComputerName, and --name=value to two arguments. Other arguments stay unchanged.</summary>
    private static string[] ToPowerShellArguments(string argument)
    {
        if (!argument.StartsWith("--", StringComparison.Ordinal) || argument.Length == 2)
        {
            return [argument];
        }

        var parts = argument[2..].Split('=', 2);
        parts[0] = "-" + string.Concat(parts[0].Split('-', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => char.ToUpper(word[0], CultureInfo.InvariantCulture) + word[1..]));
        return parts;
    }
}
