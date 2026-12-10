using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace WpfToolsMcp.Automation;

internal static class SnoopInjector
{
    public static async Task<InjectionRunResult> InjectAsync(
        Phase2Assets assets,
        int targetPid,
        long targetHwnd,
        Architecture targetArchitecture,
        string pipeName,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);

        var injectorExe = assets.GetInjectorLauncherPath(targetArchitecture);
        var injectorDll = assets.GetGenericInjectorPath(targetArchitecture);

        if (!File.Exists(injectorExe))
        {
            throw new FileNotFoundException(
                $"Snoop injector launcher not found: '{injectorExe}'. Run 'scripts/build-snoop.ps1' and rebuild WpfToolsMcp.McpServer.",
                injectorExe);
        }

        if (!File.Exists(injectorDll))
        {
            if (targetArchitecture == Architecture.Arm64)
            {
                throw new NotSupportedException(
                    $"ARM64 target injection is not supported because '{Path.GetFileName(injectorDll)}' is not available. " +
                    "Snoop.GenericInjector currently builds x86/x64 only.");
            }

            throw new FileNotFoundException(
                $"Snoop generic injector not found: '{injectorDll}'. Run 'scripts/build-snoop.ps1' and rebuild WpfToolsMcp.McpServer.",
                injectorDll);
        }

        var targetHwndInt = unchecked((int)targetHwnd);
        var startInfo = new ProcessStartInfo
        {
            FileName = injectorExe,
            WorkingDirectory = assets.SnoopDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in (string[])
                 [
                     "-t", targetPid.ToString(CultureInfo.InvariantCulture),
                     "-h", targetHwndInt.ToString(CultureInfo.InvariantCulture),
                     "-a", assets.AgentDllPath,
                     "-c", "WpfToolsMcp.Agent.EntryPoint",
                     "-m", "Start",
                     "-s", pipeName,
                     "-v"
                 ])
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var workspace = InjectorLaunchWorkspace.Create();
        workspace.ApplyTo(startInfo);

        return await InjectorProcessRunner.RunAsync(
            startInfo,
            InjectorProcessRunner.GetConfiguredTimeout(),
            cancellationToken).ConfigureAwait(false);
    }
}

internal sealed record InjectionRunResult(int ExitCode, string Stdout, string Stderr)
{
    public string ExecutablePath { get; init; } = "";

    public int ProcessId { get; init; }

    public TimeSpan Duration { get; init; }
}
