using System.Text;
using WpfToolsMcp.Contracts;

namespace WpfToolsMcp.McpServer.Tools;

/// <summary>
/// Writes an element tree as text, with one line for each element. The JSON form repeats the full XPath in
/// each element, which makes a large tree too long for many MCP clients.
/// </summary>
internal static class TreeOutline
{
    public const string ParameterDescription =
        "Return the tree as text in 'outline', one short line per element, instead of nested JSON. Use it for large trees. " +
        "Each line starts with the XPath segment of the element, so the XPath is the segments of its parents and its own. " +
        "Then come id=<automationId> and the name in quotes. In a UI Automation tree, a segment is the class name of the element, " +
        "or its control type if it has no class name. type=<control type> follows a class name";

    internal const int MaxChars = 30_000;

    private const int MaxNameChars = 80;

    private sealed record Line(string XPath, string? AutomationId, string? Name, string? State, int HiddenChildren, IEnumerable<Line> Children)
    {
        /// <summary>The control type, when the XPath segment is a class name.</summary>
        public string? Type { get; init; }
    }

    public static GetVisualTreeResponse ToOutline(GetVisualTreeResponse tree)
    {
        // get_visual_tree can return a UI Automation tree. Its segments are class names, as in get_uia_tree.
        var outline = Write(Create(tree.Root, tree.BackendUsed == InspectionBackend.Uia), out var complete);
        return tree with
        {
            Root = tree.Root with { Children = [] },
            Outline = outline,
            Truncated = tree.Truncated || !complete,
            TruncatedReason = complete ? tree.TruncatedReason : "maxOutlineChars"
        };
    }

    public static GetUiaTreeResponse ToOutline(GetUiaTreeResponse tree)
    {
        var outline = Write(Create(tree.Root), out var complete);
        return tree with
        {
            Root = tree.Root with { Children = [] },
            Outline = outline,
            Truncated = tree.Truncated || !complete,
            TruncatedReason = complete ? tree.TruncatedReason : "maxOutlineChars"
        };
    }

    private static Line Create(TreeNode node, bool uia) =>
        new(
            node.XPath,
            node.AutomationId,
            node.Name,
            node.IsEnabled == false ? "disabled" : null,
            node.ChildrenCount - node.Children.Count,
            node.Children.Select(child => Create(child, uia)))
        {
            Type = uia && !string.Equals(GetSegmentLabel(node.XPath), node.Type, StringComparison.OrdinalIgnoreCase) ? node.Type : null
        };

    private static Line Create(UiaTreeNode node) =>
        new(node.UiaXPath, node.AutomationId, node.Name, null, node.ChildrenCount - node.Children.Count, node.Children.Select(Create))
        {
            Type = string.Equals(GetSegmentLabel(node.UiaXPath), node.ControlType, StringComparison.OrdinalIgnoreCase) ? null : node.ControlType
        };

    /// <summary>The last segment of the XPath without its index, such as "Button" in "/Window/Button[2]".</summary>
    private static string GetSegmentLabel(string xpath)
    {
        var segment = xpath[(xpath.LastIndexOf('/') + 1)..];
        var bracket = segment.IndexOf('[');
        return bracket < 0 ? segment : segment[..bracket];
    }

    private static string Write(Line root, out bool complete)
    {
        var text = new StringBuilder();
        complete = Write(text, root, depth: 0);
        return text.ToString();
    }

    private static bool Write(StringBuilder text, Line line, int depth)
    {
        var start = text.Length;
        // The first line has the full XPath, because the root can be a part of the window.
        text.Append(' ', depth * 2).Append(depth == 0 ? line.XPath : line.XPath[(line.XPath.LastIndexOf('/') + 1)..]);
        if (line.Type is not null)
        {
            text.Append(" type=").Append(line.Type);
        }

        if (!string.IsNullOrEmpty(line.AutomationId))
        {
            text.Append(" id=").Append(Shorten(line.AutomationId));
        }

        if (!string.IsNullOrEmpty(line.Name) && line.Name != line.AutomationId)
        {
            text.Append(" \"").Append(Shorten(line.Name)).Append('"');
        }

        if (line.State is not null)
        {
            text.Append(" (").Append(line.State).Append(')');
        }

        if (line.HiddenChildren > 0)
        {
            text.Append(" +").Append(line.HiddenChildren).Append(" children");
        }

        text.Append('\n');
        if (text.Length > MaxChars)
        {
            text.Length = start;
            return false;
        }

        return line.Children.All(child => Write(text, child, depth + 1));
    }

    internal static string Shorten(string value)
    {
        value = value.ReplaceLineEndings(" ");
        return value.Length <= MaxNameChars ? value : value[..MaxNameChars] + "...";
    }
}
