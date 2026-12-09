using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using WpfToolsMcp.Automation;
using WpfToolsMcp.Contracts;

namespace WpfToolsMcp.McpServer.Tools;

[McpServerToolType]
public static class EnvironmentTools
{
    [McpServerTool(Name = "get_server_environment", UseStructuredContent = true), Description("Report the machine and session the server runs in: whether physical input and screen capture can work (interactiveDesktop), displays and adapters, OS, firmware system identity, and WPF render tier, and the MCP client that uses the machine now (vmLease). Call first when the server runs on another machine or VM.")]
    public static Task<GetServerEnvironmentResponse> GetServerEnvironment(
        ModelContextProtocol.Server.McpServer server,
        CancellationToken cancellationToken = default) =>
        McpToolErrors.RunAsync(async () =>
            await ServerEnvironmentDiagnostics.CollectAsync(cancellationToken).ConfigureAwait(false) with
            {
                VmLease = server.Services?.GetService<VmLease>() is { } lease ? lease.GetInfo(server.SessionId) ?? VmLeaseInfo.Free : null
            });
}
