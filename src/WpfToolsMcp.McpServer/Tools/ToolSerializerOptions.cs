using System.Text.Json;
using ModelContextProtocol;

namespace WpfToolsMcp.McpServer.Tools;

internal static class ToolSerializerOptions
{
    public static readonly JsonSerializerOptions Value = new(McpJsonUtilities.DefaultOptions)
    {
        AllowOutOfOrderMetadataProperties = true
    };
}
