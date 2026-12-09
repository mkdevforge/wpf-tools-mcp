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

        GetWpfHitPointResponse hit;
        try
        {
            hit = await GetHitPointAsync(string.IsNullOrWhiteSpace(handle.WpfAgentElementId)).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsWpfAgentStaleOrNotFound(ex))
        {
            hit = await GetHitPointAsync(useXPath: true).ConfigureAwait(false);
        }

        var point = new Point(hit.X, hit.Y);
        if (hit.CoveredBy is not null)
        {
            throw CreateCoveredException(operation, point, hit.CoveredBy);
        }

        var windowAtPoint = WindowFromPoint(new NativeMousePoint(point.X, point.Y));
        if (windowAtPoint == IntPtr.Zero || GetAncestor(windowAtPoint, GetAncestorRoot) != new IntPtr(hit.WindowHandle))
        {
            throw CreateCoveredException(operation, point, "another window or an open popup");
        }

        return point;

        Task<GetWpfHitPointResponse> GetHitPointAsync(bool useXPath) =>
            client.CallAsync<GetWpfHitPointResponse>(
                AgentProtocolCapabilities.GetHitPoint,
                useXPath
                    ? new GetWpfHitPointRequest(handle.WindowHandle, XPath: handle.XPath)
                    : new GetWpfHitPointRequest(handle.WindowHandle, ElementId: handle.WpfAgentElementId),
                cancellationToken);
    }

    /// <summary>
    /// UI Automation finds the element at a point by the bounds of the elements, also of an element that is
    /// hidden or does not take the mouse, such as an empty overlay. WPF hit testing skips these elements and knows
    /// the shape of an element. So in a WPF window with a connected agent, the point comes from WPF. If WPF does not
    /// find the element, UI Automation decides as before.
    /// </summary>
    /// <param name="defaultPoint">The point for an element that UI Automation cannot find by its place.</param>
    private async Task<Point> GetUiaHitPointAsync(
        Window window,
        AutomationElement element,
        Point defaultPoint,
        string operation,
        CancellationToken cancellationToken)
    {
        if (GetAutoBackendRoute(window) != AutoBackendRoute.Uia &&
            await EnsureAgentConnectedOrNullAsync(cancellationToken).ConfigureAwait(false) is { } client &&
            AgentSupportsCapability(client, AgentProtocolCapabilities.GetHitPointForUia))
        {
            try
            {
                var hit = await client.CallAsync<GetWpfHitPointResponse>(
                    AgentProtocolCapabilities.GetHitPoint,
                    new GetWpfHitPointRequest(window.Properties.NativeWindowHandle.Value.ToInt64())
                    {
                        Uia = new UiaMappingSource(
                            element.ControlType.ToString(),
                            GetAutomationId(element),
                            GetName(element),
                            GetClassName(element),
                            ToRect(element.BoundingRectangle))
                    },
                    cancellationToken).ConfigureAwait(false);
                var point = new Point(hit.X, hit.Y);
                if (IsWindowAt(window, point))
                {
                    return point;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException || IsUiaElementRemoved(ex))
            {
                // For example a window that WPF does not show, or an element without an automation peer.
            }
        }

        return GetUiaHitPoint(EnsureAutomation(), window, element, defaultPoint, operation);
    }

    /// <param name="defaultPoint">The point for an element that UI Automation cannot find by its place.</param>
    private static Point GetUiaHitPoint(
        FlaUI.Core.AutomationBase automation,
        Window window,
        AutomationElement element,
        Point defaultPoint,
        string operation)
    {
        // UI Automation gives no element for a window that runs as administrator.
        if (!IsWindowAt(window, defaultPoint))
        {
            throw CreateCoveredException(operation, defaultPoint, "another window");
        }

        var rawWalker = automation.TreeWalkerFactory.GetRawViewWalker();
        var hit = TryGetElementAt(automation, defaultPoint);
        if (hit is null || IsSameOrAncestorUia(element, hit, rawWalker))
        {
            return defaultPoint;
        }

        var bounds = element.BoundingRectangle;
        for (var row = 0; bounds is { Width: > 0, Height: > 0 } && row < UiaHitPointGridSize; row++)
        {
            for (var column = 0; column < UiaHitPointGridSize; column++)
            {
                var point = new Point(
                    bounds.Left + bounds.Width * (2 * column + 1) / (2 * UiaHitPointGridSize),
                    bounds.Top + bounds.Height * (2 * row + 1) / (2 * UiaHitPointGridSize));
                if (IsWindowAt(window, point) &&
                    TryGetElementAt(automation, point) is { } candidate && IsSameOrAncestorUia(element, candidate, rawWalker))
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

    /// <summary>True if the mouse reaches the window, or a popup or owned window of it, at the point.</summary>
    private static bool IsWindowAt(Window window, Point point)
    {
        var target = WindowFromPoint(new NativeMousePoint(point.X, point.Y));
        var root = target == IntPtr.Zero ? IntPtr.Zero : GetAncestor(target, GetAncestorRoot);
        var handle = window.Properties.NativeWindowHandle.Value;
        return root != IntPtr.Zero &&
               (GetRootOwnerWindow(root) == GetRootOwnerWindow(handle) || IsPopup(root) && IsWindowOfPopup(handle, root));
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
        try
        {
            for (AutomationElement? current = element; current is not null; current = rawWalker.GetParent(current))
            {
                if (AreSameElement(ancestor, current))
                {
                    return true;
                }
            }
        }
        catch (COMException)
        {
            // The element at the point is gone, for example a tooltip.
        }

        return false;
    }

    private static InvalidOperationException CreateCoveredException(string operation, Point point, string coveredBy) =>
        new($"mouse_target_occluded: {operation} cannot reach the element with the mouse. At ({point.X}, {point.Y}), {coveredBy} covers it.");
}
