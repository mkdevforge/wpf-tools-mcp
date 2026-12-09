using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace WpfToolsMcp.McpServer.Tools;

/// <summary>
/// Adds callDurationMs, the time in which the server ran the call, to the result of each tool, so that an agent
/// can report timings. A client that calls a server on another machine waits longer, by the time of the network.
/// </summary>
internal static class ToolDurationFilter
{
    /// <summary>subscribe_property_changes has a durationMs with another meaning.</summary>
    public const string PropertyName = "callDurationMs";

    public static McpRequestFilter<CallToolRequestParams, CallToolResult> CreateCallToolFilter() =>
        next => async (context, cancellationToken) =>
        {
            var started = Stopwatch.GetTimestamp();
            var result = await next(context, cancellationToken).ConfigureAwait(false);
            return AddDuration(result, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        };

    public static McpRequestFilter<ListToolsRequestParams, ListToolsResult> CreateListToolsFilter() =>
        next => async (context, cancellationToken) =>
        {
            var result = await next(context, cancellationToken).ConfigureAwait(false);
            foreach (var tool in result.Tools)
            {
                AddToSchema(tool);
            }

            return result;
        };

    internal static CallToolResult AddDuration(CallToolResult result, long durationMs)
    {
        if (result.IsError is true)
        {
            return AddDurationToError(result, durationMs);
        }

        if (result.StructuredContent is not { ValueKind: JsonValueKind.Object } content ||
            JsonNode.Parse(content.GetRawText()) is not JsonObject json ||
            json.ContainsKey(PropertyName))
        {
            return result;
        }

        var original = JsonNode.Parse(content.GetRawText());
        json[PropertyName] = durationMs;
        result.StructuredContent = JsonSerializer.SerializeToElement(json);

        // The text has the same JSON for clients that do not read the structured content.
        var text = json.ToJsonString();
        result.Content = result.Content
            .Select(block => block is TextContentBlock textBlock && IsJson(textBlock.Text, original)
                ? new TextContentBlock { Text = text }
                : block)
            .ToList();
        return result;
    }

    /// <summary>
    /// The error envelope gets the duration next to "error". Its text is not JSON, so the duration goes at its end, in
    /// the same form as the property. An agent can then also time a call that failed, for example after a timeout.
    /// </summary>
    private static CallToolResult AddDurationToError(CallToolResult result, long durationMs)
    {
        if (result.StructuredContent is not { ValueKind: JsonValueKind.Object } content ||
            JsonNode.Parse(content.GetRawText()) is not JsonObject json ||
            json["error"] is not JsonObject ||
            json.ContainsKey(PropertyName))
        {
            return result;
        }

        json[PropertyName] = durationMs;
        result.StructuredContent = JsonSerializer.SerializeToElement(json);
        var added = false;
        result.Content = result.Content
            .Select(block =>
            {
                if (added || block is not TextContentBlock textBlock)
                {
                    return block;
                }

                added = true;
                return new TextContentBlock { Text = $"{textBlock.Text} ({PropertyName}: {durationMs})" };
            })
            .ToList();
        return result;
    }

    internal static void AddToSchema(Tool tool)
    {
        if (tool.OutputSchema is not { } schema || JsonNode.Parse(schema.GetRawText()) is not JsonObject root)
        {
            return;
        }

        var branches = root["oneOf"] is JsonArray oneOf ? oneOf.OfType<JsonObject>() : [root];
        var changed = false;
        foreach (var branch in branches)
        {
            if (branch["properties"] is JsonObject properties &&
                !IsErrorBranch(branch) &&
                !properties.ContainsKey(PropertyName))
            {
                properties[PropertyName] = new JsonObject
                {
                    ["type"] = "integer",
                    ["minimum"] = 0,
                    ["description"] = "The time in which the server ran the call, in milliseconds"
                };
                changed = true;
            }
        }

        if (changed)
        {
            tool.OutputSchema = JsonSerializer.SerializeToElement(root);
        }
    }

    /// <summary>The same test as in McpToolOutputSchema. Some results have an error text of their own.</summary>
    private static bool IsErrorBranch(JsonObject branch) =>
        branch["required"] is JsonArray required &&
        required.Any(item => item?.GetValue<string>() == "error") &&
        branch["properties"]?["error"] is JsonObject;

    private static bool IsJson(string text, JsonNode? expected)
    {
        try
        {
            return JsonNode.DeepEquals(JsonNode.Parse(text), expected);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
