namespace WpfToolsMcp.SnapshotTests;

/// <summary>
/// Sends the tests that use <see cref="McpTestContext"/> to a server on another machine, so that
/// the same tests check local and remote use. Set WPF_TOOLS_MCP_TEST_REMOTE=1 and the variables of
/// <see cref="RemoteServerSmokeTests"/>. The server must use the diagnostics profile.
/// Set WPF_TOOLS_MCP_REMOTE_SERVER_DIR to the path of the shared folder on the remote machine, for
/// example C:\WpfQa\shared. Tests get application paths under this folder, which must not exist on
/// the test host, so that no test can start an application on the test host by mistake.
/// </summary>
internal static class RemoteTestTarget
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, string> CopiedDirectories = new(StringComparer.OrdinalIgnoreCase);

    public static bool Enabled => Environment.GetEnvironmentVariable("WPF_TOOLS_MCP_TEST_REMOTE") == "1";

    public static Uri Url => new(Required("WPF_TOOLS_MCP_REMOTE_URL"));

    public static string? Token => Environment.GetEnvironmentVariable("WPF_TOOLS_MCP_REMOTE_TOKEN");

    /// <summary>Call this in a test that starts or drives an application without the MCP server.</summary>
    public static void IgnoreLocalOnlyTest()
    {
        if (Enabled)
        {
            Assert.Ignore("This test starts or drives an application without the MCP server, so it runs only locally.");
        }
    }

    /// <summary>
    /// Copies the folder of a test application to the shared folder and returns its path on the
    /// remote machine.
    /// </summary>
    public static string CopyApplication(string executablePath)
    {
        var serverDirectory = Required("WPF_TOOLS_MCP_REMOTE_SERVER_DIR");
        if (Directory.Exists(serverDirectory))
        {
            throw new InvalidOperationException($"'{serverDirectory}' exists on the test host, so tests could start applications here.");
        }

        var source = Path.GetDirectoryName(executablePath)!;
        lock (Gate)
        {
            if (!CopiedDirectories.TryGetValue(source, out var relative))
            {
                // A new folder for each run: an application that still runs locks its files.
                relative = Path.Combine("apps", $"tests-{Environment.ProcessId}", Path.GetFileNameWithoutExtension(executablePath));
                var target = Path.Combine(Required("WPF_TOOLS_MCP_REMOTE_SHARED_DIR"), relative);
                foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                {
                    var destination = Path.Combine(target, Path.GetRelativePath(source, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.Copy(file, destination, overwrite: true);
                }

                CopiedDirectories.Add(source, relative);
            }

            return Path.Combine(serverDirectory, relative, Path.GetFileName(executablePath));
        }
    }

    private static string Required(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"WPF_TOOLS_MCP_TEST_REMOTE=1 needs {name}.");
}
