using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

/// <summary>
/// "wpf-tools-mcp vm": sets up a VM or another Windows machine that the user provides. The work is
/// in the PowerShell scripts of the "vm" folder; this class selects the script and converts options
/// such as --computer-name to PowerShell parameters such as -ComputerName.
/// </summary>
internal static class VmCommand
{
    private const string Usage = """
        Use WPF Tools MCP on your own VM or another Windows machine.

          wpf-tools-mcp vm setup --computer-name <address> [--name <name>] [--app-setup <script.ps1>]
              Prepares the machine, installs the MCP server, runs your script for what your
              application needs, and checks the result. Run it again to update the machine.
              --app-setup <script.ps1>     Runs on the machine with administrator rights.
              --tool-profile diagnostics   Installs the server with the full tool surface.
              --listen Loopback            Accepts clients only through an SSH tunnel.
              --disable-automatic-updates  Turns Windows Update off on the machine.
              --no-auto-logon              Does not log the QA user on at every start.
              --ask-password               Asks for the QA user again, for example after a typo.

          wpf-tools-mcp vm check --name <name>
              Tests the machine with a small application: mouse, keyboard, and screenshot.

          wpf-tools-mcp vm restart --name <name>
              Restarts Windows on the machine and waits until the server is ready.

        The machine needs Windows 10 or 11 (x64) and a QA user who is an administrator.
        This computer needs PowerShell 7.3 or later and the OpenSSH client.
        """;

    internal static int Run(string[] args)
    {
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h" || args.Skip(1).Any(arg => arg is "--help" or "-h"))
        {
            Console.WriteLine(Usage);
            return 0;
        }

        var scripts = Path.Combine(AppContext.BaseDirectory, "vm");
        var probe = Path.Combine(AppContext.BaseDirectory, "vm-probe");
        var server = Path.Combine(AppContext.BaseDirectory, "server");
        (string Script, string[] Defaults)? command = args[0] switch
        {
            "setup" => ("Setup-WpfQaMachine.ps1", ["-ServerDirectory", server, "-ProbeDirectory", probe]),
            "check" => ("Test-WpfQaMachine.ps1", ["-ProbeDirectory", probe]),
            "restart" => ("Reset-WpfQaVm.ps1", ["-Restart"]),
            _ => null
        };
        if (command is not { } selected)
        {
            Console.Error.WriteLine($"Unknown command 'vm {args[0]}'.");
            Console.Error.WriteLine(Usage);
            return 1;
        }

        var startInfo = new ProcessStartInfo("pwsh") { UseShellExecute = false };
        foreach (var argument in (string[])["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(scripts, selected.Script),
                     .. args.Skip(1).Select(ToPowerShellArgument), .. selected.Defaults])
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

    /// <summary>Converts --computer-name to -ComputerName. Other arguments stay unchanged.</summary>
    private static string ToPowerShellArgument(string argument) =>
        argument.StartsWith("--", StringComparison.Ordinal) && argument.Length > 2
            ? "-" + string.Concat(argument[2..].Split('-', StringSplitOptions.RemoveEmptyEntries)
                .Select(word => char.ToUpper(word[0], CultureInfo.InvariantCulture) + word[1..]))
            : argument;
}
