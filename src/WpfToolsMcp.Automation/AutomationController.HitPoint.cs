using System.Drawing;
using System.Runtime.InteropServices;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using WpfToolsMcp.AgentProtocol;
using WpfToolsMcp.Contracts;

namespace WpfToolsMcp.Automation;

/// <summary>
/// Finds the point where the mouse reaches an element. Call these methods when the window is in front.
/// </summary>
public sealed partial class AutomationController
{
    private const int UiaHitPointGridSize = 5;

    private async Task<Point> GetWpfHitPointAsync(
        ElementHandle handle,
        Rect bounds,
        string operation,
        CancellationToken cancellationToken)
    {
        var client = await EnsureAgentConnectedAsync(cancellationToken).ConfigureAwait(false);
        if (!AgentSupportsCapability(client, AgentProtocolCapabilities.GetHitPoint))
        {
            return GetRectCenterPoint(bounds);
        }

        var hit = await client.CallAsync<GetWpfHitPointResponse>(
            AgentProtocolCapabilities.GetHitPoint,
            string.IsNullOrWhiteSpace(handle.WpfAgentElementId)
                ? new GetWpfHitPointRequest(handle.WindowHandle, XPath: handle.XPath)
                : new GetWpfHitPointRequest(handle.WindowHandle, ElementId: handle.WpfAgentElementId),
            cancellationToken).ConfigureAwait(false);
        var point = new Point(hit.X, hit.Y);
        if (hit.CoveredBy is not null)
        {
            throw CreateCoveredException(operation, point, hit.CoveredBy);
        }

        var windowAtPoint = WindowFromPoint(new NativeMousePoint(point.X, point.Y));
        if (windowAtPoint != IntPtr.Zero && GetAncestor(windowAtPoint, GetAncestorRoot) != new IntPtr(hit.WindowHandle))
        {
            throw CreateCoveredException(operation, point, "another window or an open popup");
        }

        return point;
    }

    /// <param name="defaultPoint">The point for an element that UI Automation cannot find by its place.</param>
    private static Point GetUiaHitPoint(
        FlaUI.Core.AutomationBase automation,
        AutomationElement element,
        Point defaultPoint,
        string operation)
    {
        var rawWalker = automation.TreeWalkerFactory.GetRawViewWalker();
        var hit = TryGetElementAt(automation, defaultPoint);
        if (hit is null || IsSameOrAncestorUia(element, hit, rawWalker))
        {
            return defaultPoint;
        }

        var bounds = element.BoundingRectangle;
        for (var row = 0; row < UiaHitPointGridSize; row++)
        {
            for (var column = 0; column < UiaHitPointGridSize; column++)
            {
                var point = new Point(
                    bounds.Left + bounds.Width * (2 * column + 1) / (2 * UiaHitPointGridSize),
                    bounds.Top + bounds.Height * (2 * row + 1) / (2 * UiaHitPointGridSize));
                if (TryGetElementAt(automation, point) is { } candidate && IsSameOrAncestorUia(element, candidate, rawWalker))
                {
                    return point;
                }
            }
        }

        // An element without a background does not take the mouse. Its parent does, and nothing is in the way.
        return IsSameOrAncestorUia(hit, element, rawWalker)
            ? defaultPoint
            : throw CreateCoveredException(operation, defaultPoint, $"{GetXPathLabel(hit)} \"{GetAutomationId(hit) ?? GetName(hit)}\"");
    }

    private static AutomationElement? TryGetElementAt(FlaUI.Core.AutomationBase automation, Point point)
    {
        try
        {
            return automation.FromPoint(point);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or TimeoutException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsSameOrAncestorUia(AutomationElement ancestor, AutomationElement element, ITreeWalker rawWalker)
    {
        for (AutomationElement? current = element; current is not null; current = rawWalker.GetParent(current))
        {
            if (AreSameElement(ancestor, current))
            {
                return true;
            }
        }

        return false;
    }

    private static InvalidOperationException CreateCoveredException(string operation, Point point, string coveredBy) =>
        new($"mouse_target_occluded: {operation} cannot reach the element with the mouse. At ({point.X}, {point.Y}), {coveredBy} covers it.");
}
