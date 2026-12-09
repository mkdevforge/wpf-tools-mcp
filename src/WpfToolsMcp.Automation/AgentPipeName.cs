namespace WpfToolsMcp.Automation;

internal static class AgentPipeName
{
    public static string Compute(ProcessInstanceIdentity identity) =>
        $"WpfToolsMcp.Agent.{identity.Pid}.{identity.StartTimeFileTimeUtc}";

    /// <summary>
    /// True if the agent in the process has its pipe. A search of the pipe folder does not use an instance of the
    /// pipe, as an attempt to open it would.
    /// </summary>
    public static bool Exists(string pipeName)
    {
        try
        {
            return Directory.EnumerateFiles(@"\\.\pipe\", pipeName).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
