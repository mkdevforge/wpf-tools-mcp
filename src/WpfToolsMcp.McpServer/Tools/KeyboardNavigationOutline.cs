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
        foreach (var step in trace.Steps ?? [])
        {
            Append(text, $"{step.Index}", step.Focus);
        }

        return trace with { Start = null, Steps = null, Outline = text.ToString() };
    }

    private static void Append(StringBuilder text, string label, KeyboardNavigationFocusObservation? focus)
    {
        text.Append(label).Append(": ");
        if ((focus?.Wpf ?? focus?.Uia) is not { } element)
        {
            text.Append("no focused element\n");
            return;
        }

        // The names of UI Automation are the names that locators and the other tools show.
        text.Append(element.Type);
        var uia = focus!.Uia;
        var automationId = FirstText(uia?.AutomationId, element.AutomationId);
        if (automationId is not null)
        {
            text.Append(" id=").Append(TreeOutline.Shorten(automationId));
        }

        var name = FirstText(uia?.Name, uia is null ? element.Name : null);
        if (name is not null && name != automationId)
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

    private static string? FirstText(params string?[] texts) => texts.FirstOrDefault(text => !string.IsNullOrEmpty(text));
}
