using System.Drawing;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using WpfToolsMcp.Contracts;

namespace WpfToolsMcp.Automation;

public sealed partial class AutomationController
{
    private const int MaxDwellMs = 10_000;
    private const int MaxWheelNotches = 100;
    private const int WheelNotchDelayMs = 30;

    /// <summary>
    /// Moves the mouse pointer to an element or a point without a click, and leaves it there. With
    /// <see cref="PointerRequest.WheelNotches"/>, it also turns the wheel.
    /// </summary>
    public async Task<PointerResponse> MovePointerAsync(PointerRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var operation = request.WheelNotches is null ? "hover" : "mouse_wheel";
        var trace = BeginTraceSpan(operation);
        try
        {
            var hasPoint = request.X is not null || request.Y is not null;
            var hasElementId = !string.IsNullOrWhiteSpace(request.ElementId);
            if ((request.Locator is null ? 0 : 1) + (hasElementId ? 1 : 0) + (hasPoint ? 1 : 0) != 1 ||
                (hasPoint && (request.X is null || request.Y is null)))
            {
                throw new ArgumentException($"{operation} requires exactly one of: locator, elementId, or both x and y.");
            }

            if (request.DwellMs is < 0 or > MaxDwellMs)
            {
                throw new ArgumentException($"dwellMs must be from 0 to {MaxDwellMs}.");
            }

            if (request.WheelNotches is 0 or < -MaxWheelNotches or > MaxWheelNotches)
            {
                throw new ArgumentException($"notches must be from -{MaxWheelNotches} to {MaxWheelNotches}, and not 0.");
            }

            const string semanticAlternative = "Mouse movement has no semantic automation equivalent.";
            var policy = InteractionPolicyResolver.Resolve(request.InteractionPolicy);
            EnsurePhysicalInputAllowed(operation, policy, semanticAlternative);

            var effects = new InteractionEffectTracker();
            var (window, getElementPoint, target) = await ResolvePointerTargetAsync(request, hasElementId, cancellationToken).ConfigureAwait(false);

            // Focus would close an open menu or drop-down list.
            await PrepareWindowForPhysicalInputAsync(
                window,
                operation,
                policy,
                effects,
                semanticAlternative,
                cancellationToken,
                focusWindow: false).ConfigureAwait(false);

            var windowHandle = window.Properties.NativeWindowHandle.Value;
            var point = getElementPoint is null ? GetScreenPoint(windowHandle, request) : await getElementPoint().ConfigureAwait(false);
            if (!IsWindowAt(window, point))
            {
                throw new InvalidOperationException(
                    $"mouse_target_occluded: the point ({point.X}, {point.Y}) is outside the window, or another window covers it.");
            }

            // WPF reacts to movement, so a pointer that is already there must move first.
            if (Mouse.Position == point)
            {
                Mouse.Position = new Point(point.X + 1, point.Y);
            }

            Mouse.MoveTo(point);
            if (request.WheelNotches is { } notches)
            {
                // One notch for each event, as from a real wheel.
                for (var i = 0; i < Math.Abs(notches); i++)
                {
                    Mouse.Scroll(Math.Sign(notches));
                    await Task.Delay(WheelNotchDelayMs, cancellationToken).ConfigureAwait(false);
                }
            }

            effects.MarkMouseInput(cursorMoved: true);
            await Task.Delay(Math.Max(request.DwellMs, UiDelayMs), cancellationToken).ConfigureAwait(false);

            PopupInfo[] ReadPopups() => GetOpenPopups(windowHandle)
                .Select(popup => request.WheelNotches is null ? popup with { Text = GetPopupText(popup.Handle) } : popup)
                .ToArray();

            // A tooltip can fill in its content after it opens. Read it until two reads give the same text.
            var popups = ReadPopups();
            for (var read = 0; read < 3 && request.WheelNotches is null && popups.Length > 0; read++)
            {
                await Task.Delay(150, cancellationToken).ConfigureAwait(false);
                var again = ReadPopups();
                if (again.Select(popup => (popup.Handle, popup.Text)).SequenceEqual(popups.Select(popup => (popup.Handle, popup.Text))))
                {
                    break;
                }

                popups = again;
            }
            trace?.SetSummary($"x={point.X} y={point.Y} notches={request.WheelNotches ?? 0} popups={popups.Length}");
            return new PointerResponse(point.X, point.Y, effects.ToContract())
            {
                Popups = popups.Length > 0 ? popups : null,
                Target = target
            };
        }
        catch (Exception ex)
        {
            trace?.SetError(ex);
            throw;
        }
        finally
        {
            trace?.Dispose();
        }
    }

    /// <summary>A tooltip shows its text only while the mouse stays, so the result of hover has it.</summary>
    private string? GetPopupText(long popupHandle)
    {
        const int maxNodes = 500;
        const int maxLength = 1_000;
        try
        {
            var automation = EnsureAutomation();
            var popup = FindWindowByHandle(EnsureAttached(), automation, popupHandle);
            // A native tooltip has its text in the name of the popup window. The raw view also has the text blocks in
            // the template of the content, which the control view leaves out.
            var texts = EnumerateSelfAndDescendantsDepthFirst(popup, automation.TreeWalkerFactory.GetRawViewWalker())
                .Take(maxNodes)
                .Select(GetName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.Ordinal);
            var text = string.Join('\n', texts);
            return text.Length == 0 ? null : text.Length <= maxLength ? text : text[..maxLength];
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or TimeoutException || IsUiaElementRemoved(ex))
        {
            // The popup closed.
            return null;
        }
    }

    private static Point GetScreenPoint(IntPtr windowHandle, PointerRequest request)
    {
        if (request.CoordSpace == MouseCoordinateSpace.Screen)
        {
            return new Point(request.X!.Value, request.Y!.Value);
        }

        return TryGetClientTopLeftScreen(windowHandle, out var origin)
            ? new Point(origin.X + request.X!.Value, origin.Y + request.Y!.Value)
            : throw new InvalidOperationException("The client area of the window is not available.");
    }

    /// <summary>
    /// Returns the window, a method that finds the point when the window is in front, and the element. The element
    /// tells the caller what the mouse reached, for example which of the matches of a locator with an index.
    /// </summary>
    private async Task<(Window Window, Func<Task<Point>>? GetPoint, PointerTarget? Target)> ResolvePointerTargetAsync(
        PointerRequest request,
        bool hasElementId,
        CancellationToken cancellationToken)
    {
        var operation = request.WheelNotches is null ? "hover" : "mouse_wheel";
        const int timeoutMs = 5_000;
        const int pollIntervalMs = 100;
        const int stableMs = 150;

        var application = EnsureAttached();
        var automation = EnsureAutomation();
        var rawWalker = automation.TreeWalkerFactory.GetRawViewWalker();
        AutomationElement element;
        Window window;

        if (hasElementId)
        {
            var elementId = request.ElementId!.Trim();
            var handle = RequireHandle(elementId);
            window = FindWindowByHandle(application, automation, handle.WindowHandle);
            if (handle.Backend == InspectionBackend.Wpf)
            {
                return (window, () => GetWpfPointAsync(window, handle, operation, cancellationToken), DescribePointerTarget(handle, elementId));
            }

            element = ResolveUiaElementById(window, rawWalker, elementId, out var idXPath, UiaHandleResolutionMode.RequireRegisteredIdentity);
            TryScrollIntoView(element);
            return (
                window,
                () => GetUiaHitPointAsync(window, element, GetClickPoint(element), operation, cancellationToken),
                new PointerTarget(element.ControlType.ToString(), GetAutomationId(element), GetName(element), ToUiaXPath(idXPath), elementId));
        }
        else
        {
            window = request.WindowHandle is { } windowHandle
                ? FindWindowByHandle(application, automation, windowHandle)
                : FindMainWindow(application, automation);
            if (request.Locator is null)
            {
                return (window, null, null);
            }

            window = await FindWindowOfLocatorAsync(window, request.Locator, cancellationToken).ConfigureAwait(false);
            var wpfTarget = await TryResolveWpfLocatorTargetForAutoAsync(
                window,
                request.Locator,
                timeoutMs,
                pollIntervalMs,
                stableMs,
                visibleOnly: true,
                includeOffViewport: true,
                interactiveOnly: false,
                interactiveMode: InteractiveMode.Heuristic,
                cancellationToken).ConfigureAwait(false);
            if (wpfTarget is not null)
            {
                return (window, () => GetWpfPointAsync(window, wpfTarget.Handle, operation, cancellationToken), DescribePointerTarget(wpfTarget.Handle, wpfTarget.ElementId));
            }

            element = await ResolveUiaElementWithWaitAsync(
                window,
                request.Locator,
                automation.TreeWalkerFactory.GetControlViewWalker(),
                rawWalker,
                timeoutMs,
                pollIntervalMs,
                ActionKind.Inspect,
                cancellationToken).ConfigureAwait(false);
        }

        TryScrollIntoView(element);
        var xpath = ComputeXPath(window, element, rawWalker);
        var uiaElementId = _elementHandles.RegisterUia(
            window.Properties.NativeWindowHandle.Value.ToInt64(),
            xpath,
            TryGetRuntimeId(element),
            element.ControlType.ToString(),
            GetAutomationId(element),
            GetName(element),
            GetClassName(element));
        return (
            window,
            () => GetUiaHitPointAsync(window, element, GetClickPoint(element), operation, cancellationToken),
            new PointerTarget(element.ControlType.ToString(), GetAutomationId(element), GetName(element), ToUiaXPath(xpath), uiaElementId));
    }

    private static PointerTarget DescribePointerTarget(ElementHandle handle, string elementId) =>
        new(handle.Type, handle.AutomationId, handle.Name, handle.XPath, elementId);

    private async Task<Point> GetWpfPointAsync(
        Window window,
        ElementHandle handle,
        string operation,
        CancellationToken cancellationToken)
    {
        var bounds = await ResolveWpfBoundsForHandleAsync(
            window,
            handle,
            autoScroll: true,
            cancellationToken,
            throwIfScrollFailed: true).ConfigureAwait(false);
        return await GetWpfHitPointAsync(handle, bounds, operation, cancellationToken).ConfigureAwait(false);
    }
}
