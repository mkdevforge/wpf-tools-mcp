using System.Text;
using WpfToolsMcp.Contracts;

namespace WpfToolsMcp.McpServer.Tools;

/// <summary>Writes a focus path as text, with one line for each step.</summary>
internal static class KeyboardNavigationOutline
{
    public static TraceKeyboardNavigationResponse ToOutline(TraceKeyboardNavigationResponse trace)
    {
        var text = new StringBuilder();
        Append(text, "start", trace.Start);
        foreach (var step in trace.Steps)
        {
            Append(text, $"{step.Index}", step.Focus);
        }

        return trace with { Start = null, Steps = [], Outline = text.ToString() };
    }

    private static void Append(StringBuilder text, string label, KeyboardNavigationFocusObservation? focus)
    {
        text.Append(label).Append(": ");
        if ((focus?.Wpf ?? focus?.Uia) is not { } element)
        {
            text.Append("no focused element\n");
            return;
        }

        text.Append(element.Type);
        if (!string.IsNullOrEmpty(element.AutomationId))
        {
            text.Append(" #").Append(TreeOutline.Shorten(element.AutomationId));
        }

        var name = string.IsNullOrEmpty(element.Name) ? focus!.Uia?.Name : element.Name;
        if (!string.IsNullOrEmpty(name) && name != element.AutomationId)
        {
            text.Append(" \"").Append(TreeOutline.Shorten(name)).Append('"');
        }

        if (focus!.WpfMetadata is { TabIndex: not int.MaxValue } metadata)
        {
            text.Append(" tabIndex=").Append(metadata.TabIndex);
        }

        if (element.Bounds is { } bounds)
        {
            text.Append($" at {bounds.X},{bounds.Y} {bounds.Width}x{bounds.Height}");
        }

        text.Append(' ').Append(element.ElementId).Append('\n');
    }
}
