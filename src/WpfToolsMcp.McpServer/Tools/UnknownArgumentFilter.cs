using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace WpfToolsMcp.McpServer.Tools;

/// <summary>
/// Rejects an argument that the tool does not have. Without this check, the tool ignores it, and the client
/// believes that it had an effect.
/// </summary>
internal static class UnknownArgumentFilter
{
    public static McpRequestFilter<CallToolRequestParams, CallToolResult> CreateCallToolFilter() =>
        next => (context, cancellationToken) =>
        {
            if (context.MatchedPrimitive is McpServerTool tool &&
                context.Params?.Arguments is { Count: > 0 } arguments)
            {
                var known = tool.ProtocolTool.InputSchema.TryGetProperty("properties", out var properties)
                    ? properties.EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal)
                    : [];
                var unknown = arguments.Keys.Where(name => !known.Contains(name)).ToArray();
                if (unknown.Length > 0)
                {
                    throw new ArgumentException(
                        $"{tool.ProtocolTool.Name} has no argument '{string.Join("', '", unknown)}'. {(known.Count == 0 ? "It takes no arguments." : $"Its arguments: {string.Join(", ", known)}.")}");
                }
            }

            return next(context, cancellationToken);
        };
}
