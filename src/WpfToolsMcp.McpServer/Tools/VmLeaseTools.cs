using System.ComponentModel;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using WpfToolsMcp.Contracts;

namespace WpfToolsMcp.McpServer.Tools;

[JsonConverter(typeof(JsonStringEnumConverter<VmLeaseAction>))]
public enum VmLeaseAction
{
    [JsonStringEnumMemberName("release")]
    Release,

    [JsonStringEnumMemberName("takeOver")]
    TakeOver
}

/// <summary>Only a server that other machines can use has this tool, so it has no McpServerToolType attribute.</summary>
internal sealed class VmLeaseTools(VmLease lease)
{
    [McpServerTool(Name = "vm_lease", UseStructuredContent = true), Description("One MCP client at a time can use this machine. The first tool call takes the lease. 'release' gives it to other clients: call it when you finish. 'takeOver' takes it from another client and breaks the work of that client: use it only if the user tells you to.")]
    public VmLeaseResponse ChangeLease(
        ModelContextProtocol.Server.McpServer server,
        [Description("release or takeOver")] VmLeaseAction action)
    {
        var sessionId = server.SessionId ?? "";
        if (action == VmLeaseAction.TakeOver)
        {
            lease.TakeOver(sessionId, VmLease.GetClientName(server));
        }
        else
        {
            lease.Release(sessionId);
        }

        var holder = lease.GetInfo(sessionId);
        return new VmLeaseResponse(holder is not { HeldByYou: true }, holder);
    }
}
