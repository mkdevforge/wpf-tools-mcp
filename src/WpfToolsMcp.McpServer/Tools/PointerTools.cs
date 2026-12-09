using System.ComponentModel;
using ModelContextProtocol.Server;
using WpfToolsMcp.Automation;
using WpfToolsMcp.Contracts;

namespace WpfToolsMcp.McpServer.Tools;

/// <summary>Mouse input without a click. Both tool profiles have these tools.</summary>
[McpServerToolType]
public static class PointerTools
{
    [McpServerTool(Name = "hover", UseStructuredContent = true), Description("Move the mouse to an element or a point without a click, and leave it there. Use it for tooltips and hover states. The result lists open popups with their text, such as the text of a tooltip.")]
    public static Task<PointerResponse> Hover(
        SessionManager sessions,
        [Description("Session ID")] string sessionId,
        [Description("Element locator")] CoreElementLocator? locator = null,
        [Description("Element ID")] string? elementId = null,
        [Description("X coordinate (pixels), instead of an element")] int? x = null,
        [Description("Y coordinate (pixels), instead of an element")] int? y = null,
        [Description("Coordinate space of x and y: screen | client")] MouseCoordinateSpace coordSpace = MouseCoordinateSpace.Screen,
        [Description("Time to wait at the target, so that a tooltip can open (0-10000 ms)")] int dwellMs = 1000,
        [Description("Interaction policy override")] InteractionPolicy? interactionPolicy = null,
        CancellationToken cancellationToken = default) =>
        MoveAsync(sessions, sessionId, locator, elementId, x, y, coordSpace, dwellMs, notches: null, interactionPolicy, cancellationToken);

    [McpServerTool(Name = "mouse_wheel", UseStructuredContent = true), Description("Turn the mouse wheel over an element or a point, for example to zoom or to scroll.")]
    public static Task<PointerResponse> MouseWheel(
        SessionManager sessions,
        [Description("Session ID")] string sessionId,
        [Description("Wheel notches: positive is up (away from the user), negative is down")] int notches,
        [Description("Element locator")] CoreElementLocator? locator = null,
        [Description("Element ID")] string? elementId = null,
        [Description("X coordinate (pixels), instead of an element")] int? x = null,
        [Description("Y coordinate (pixels), instead of an element")] int? y = null,
        [Description("Coordinate space of x and y: screen | client")] MouseCoordinateSpace coordSpace = MouseCoordinateSpace.Screen,
        [Description("Interaction policy override")] InteractionPolicy? interactionPolicy = null,
        CancellationToken cancellationToken = default) =>
        MoveAsync(sessions, sessionId, locator, elementId, x, y, coordSpace, dwellMs: 100, notches, interactionPolicy, cancellationToken);

    private static Task<PointerResponse> MoveAsync(
        SessionManager sessions,
        string sessionId,
        CoreElementLocator? locator,
        string? elementId,
        int? x,
        int? y,
        MouseCoordinateSpace coordSpace,
        int dwellMs,
        int? notches,
        InteractionPolicy? interactionPolicy,
        CancellationToken cancellationToken) =>
        McpToolErrors.RunAsync(() =>
        {
            var (automation, windowHandle) = sessions.GetController(sessionId);
            return automation.RunExclusiveAsync(
                () => automation.MovePointerAsync(
                    new PointerRequest(
                        Locator: locator?.ToElementLocator(),
                        ElementId: elementId,
                        X: x,
                        Y: y,
                        CoordSpace: coordSpace,
                        WindowHandle: windowHandle,
                        DwellMs: dwellMs,
                        WheelNotches: notches,
                        InteractionPolicy: sessions.ResolveInteractionPolicy(sessionId, interactionPolicy)),
                    cancellationToken),
                cancellationToken);
        });
}
