using System.Drawing;
using FlaUI.Core.AutomationElements;
using WpfToolsMcp.Contracts;

namespace WpfToolsMcp.Automation;

public sealed partial class AutomationController
{
    public async Task<HighlightElementResponse> HighlightElementAsync(
        HighlightElementRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var trace = BeginTraceSpan("highlight_element");
        try
        {
            var hasLocator = request.Locator is not null;
            var hasElementId = !string.IsNullOrWhiteSpace(request.ElementId);
            if (hasLocator == hasElementId)
            {
                throw new ArgumentException("highlight_element requires exactly one of: locator OR elementId.");
            }

            var application = EnsureAttached();
            var automation = EnsureAutomation();

            string? resolvedElementId = null;
            string? effectiveWpfAgentElementId = null;
            var backend = request.Backend;
            AutoBackendRoute? autoRoute = null;
            ElementLocator effectiveLocator = request.Locator ?? new ElementLocator();

            long windowHandleUsed;
            if (hasElementId)
            {
                resolvedElementId = request.ElementId!.Trim();
                var handle = RequireHandle(resolvedElementId);
                backend = handle.Backend;
                windowHandleUsed = handle.WindowHandle;

                if (request.WindowHandle is long requestedHandle && requestedHandle != windowHandleUsed)
                {
                    throw new ArgumentException("windowHandle does not match the elementId window.");
                }

                effectiveLocator = new ElementLocator(XPath: handle.XPath);
                effectiveWpfAgentElementId = handle.WpfAgentElementId;
            }
            else
            {
                var window = request.WindowHandle is long requestedHandle
                    ? FindWindowByHandle(application, automation, requestedHandle)
                    : FindMainWindow(application, automation);
                windowHandleUsed = window.Properties.NativeWindowHandle.Value.ToInt64();

                if (backend == InspectionBackend.Auto)
                {
                    autoRoute = GetAutoBackendRoute(window, request.Locator);
                    backend = SelectAutoBackend(autoRoute.Value, IsAgentConnected);
                }
            }

            Rect bounds;
            ElementRef? wpfResolved = null;
            try
            {
                bounds = backend switch
                {
                    InspectionBackend.Uia => ResolveHighlightBoundsUia(application, automation, windowHandleUsed, effectiveLocator, resolvedElementId),
                    InspectionBackend.Wpf => (wpfResolved = await ResolveHighlightElementWpfAsync(windowHandleUsed, effectiveLocator, effectiveWpfAgentElementId, cancellationToken).ConfigureAwait(false)).Bounds
                        ?? new Rect(0, 0, 0, 0),
                    _ => throw new ArgumentOutOfRangeException(nameof(backend), backend, "Unsupported backend.")
                };
            }
            catch (InvalidOperationException ex) when (
                !hasElementId &&
                request.Backend == InspectionBackend.Auto &&
                backend == InspectionBackend.Wpf &&
                (IsPerWindowAutoWpfMiss(ex) ||
                 autoRoute == AutoBackendRoute.ProbeWpfThenUia && IsAutoWpfLocatorMiss(ex)))
            {
                backend = InspectionBackend.Uia;
                bounds = ResolveHighlightBoundsUia(
                    application,
                    automation,
                    windowHandleUsed,
                    effectiveLocator,
                    resolvedElementId);
            }
            catch (InvalidOperationException ex) when (hasElementId &&
                                                      resolvedElementId is not null &&
                                                      backend == InspectionBackend.Wpf &&
                                                      IsWpfAgentStaleOrNotFound(ex))
            {
                throw new InvalidOperationException($"stale_element: not_found for '{resolvedElementId}'. Call resolve_element again.");
            }

            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                trace?.SetSummary($"{backend} highlighted=false reason=no_bounds");
                return new HighlightElementResponse(Highlighted: false, Bounds: bounds, Reason: "no_bounds");
            }

            RememberHighlight(bounds, request.Color, request.Thickness, request.DurationMs);

            var shown = false;
            string? methodUsed = null;
            string? error = null;

            if (backend == InspectionBackend.Wpf)
            {
                var client = await EnsureAgentConnectedOrNullAsync(cancellationToken).ConfigureAwait(false);
                if (client is not null)
                {
                    var agentElementId = wpfResolved?.ElementIdWpf ?? effectiveWpfAgentElementId;
                    var locator = string.IsNullOrWhiteSpace(agentElementId)
                        ? (wpfResolved is not null ? new ElementLocator(XPath: wpfResolved.XPath) : effectiveLocator)
                        : null;

                    var agentResult = await client.CallAsync<HighlightWpfElementResponse>(
                        "wpf/highlight_element",
                        new HighlightWpfElementRequest(
                            WindowHandle: windowHandleUsed,
                            Locator: locator,
                            ElementId: agentElementId,
                            RootXPath: null,
                            DurationMs: request.DurationMs,
                            Color: request.Color,
                            Thickness: request.Thickness),
                        cancellationToken).ConfigureAwait(false);

                    shown = agentResult.Highlighted;
                    if (shown)
                    {
                        methodUsed = "wpf_agent";
                    }
                }
            }
            else if (backend == InspectionBackend.Uia && request.PreferInProcHighlight && hasElementId)
            {
                try
                {
                    var client = await EnsureAgentConnectedOrNullAsync(cancellationToken).ConfigureAwait(false);
                    if (client is not null)
                    {
                        if (TryGetHighlightProbePoint(bounds, out var xScreen, out var yScreen))
                        {
                            var picked = await client.CallAsync<PickWpfElementAtPointResponse>(
                                "wpf/pick_element_at_point",
                                new PickWpfElementAtPointRequest(
                                    WindowHandle: windowHandleUsed,
                                    X: xScreen,
                                    Y: yScreen,
                                    IncludeAncestors: true,
                                    MaxAncestors: 12,
                                    ReturnFields: FindReturnFields.Standard),
                                cancellationToken).ConfigureAwait(false);

                            var mapped = SelectBestBoundsMatch(bounds, picked);
                            var mappedLocator = new ElementLocator(XPath: mapped.XPath);

                            var agentResult = await client.CallAsync<HighlightWpfElementResponse>(
                                "wpf/highlight_element",
                                new HighlightWpfElementRequest(
                                    WindowHandle: windowHandleUsed,
                                    Locator: string.IsNullOrWhiteSpace(mapped.ElementIdWpf) ? mappedLocator : null,
                                    ElementId: mapped.ElementIdWpf,
                                    RootXPath: null,
                                    DurationMs: request.DurationMs,
                                    Color: request.Color,
                                    Thickness: request.Thickness),
                                cancellationToken).ConfigureAwait(false);

                            shown = agentResult.Highlighted;
                            if (shown)
                            {
                                methodUsed = "wpf_agent_mapped";
                            }
                            else if (!string.IsNullOrWhiteSpace(agentResult.Reason))
                            {
                                error = (error is null ? "" : (error + "\n")) + "wpf_agent_mapped_failed: " + agentResult.Reason;
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    error = (error is null ? "" : (error + "\n")) + "wpf_agent_map_failed: " + ex.GetBaseException().Message;
                }
            }

            if (!shown)
            {
                var overlayResult = await HighlightOverlay.ShowAsync(
                    _resourceOwnerId,
                    bounds,
                    request.Color,
                    request.Thickness,
                    request.DurationMs,
                    cancellationToken).ConfigureAwait(false);

                shown = overlayResult.Shown;
                methodUsed = "win32_overlay";
                error = overlayResult.Error;
            }

            TakeScreenshotResponse? screenshot = null;
            if (request.ReturnScreenshot)
            {
                try
                {
                    Window window;
                    try
                    {
                        window = FindWindowByHandle(application, automation, windowHandleUsed);
                    }
                    catch
                    {
                        throw new InvalidOperationException("Window not found for highlight screenshot.");
                    }

                    var capture = CaptureScreenshotWithMetadata(
                        window,
                        requestedBounds: null,
                        requestedMode: request.ScreenshotCaptureMode,
                        area: request.ScreenshotArea,
                        clip: ScreenshotClipMode.Intersect,
                        includeOverlay: true);

                    using var bitmap = capture.Bitmap;

                    AnnotateBitmap(
                        bitmap,
                        capture.CapturedBounds,
                        bounds,
                        request.Color,
                        request.Thickness,
                        label: null);

                    var screenshotPath = ResolveScreenshotOutputPath(request.ScreenshotOutputPath, request.ScreenshotFormat);
                    SaveBitmapWithWic(bitmap, screenshotPath, request.ScreenshotFormat, request.ScreenshotJpegQuality);

                    string? base64 = null;
                    if (request.ScreenshotReturnBase64)
                    {
                        var bytes = await File.ReadAllBytesAsync(screenshotPath, cancellationToken);
                        base64 = Convert.ToBase64String(bytes);
                    }

                    screenshot = new TakeScreenshotResponse(
                        Path: ClientPathMap.Current.ToClient(screenshotPath),
                        Width: bitmap.Width,
                        Height: bitmap.Height,
                        Format: GetImageFormatName(request.ScreenshotFormat),
                        CapturedBounds: capture.CapturedBounds,
                        RequestedBounds: bounds,
                        WasClipped: capture.WasClipped,
                        WindowHandleUsed: windowHandleUsed,
                        CaptureModeUsed: capture.CaptureModeUsed,
                        Base64: base64);
                }
                catch (Exception screenshotEx)
                {
                    error = (error is null ? "" : (error + "\n")) + "highlight_screenshot_failed: " + screenshotEx.GetBaseException().Message;
                }
            }

            var response = shown
                ? new HighlightElementResponse(Highlighted: true, Bounds: bounds, MethodUsed: methodUsed, Error: error, Screenshot: screenshot)
                : new HighlightElementResponse(Highlighted: false, Bounds: bounds, Reason: "overlay_failed", MethodUsed: methodUsed, Error: error, Screenshot: screenshot);

            trace?.SetSummary($"{backend} highlighted={response.Highlighted} bounds={bounds.Width}x{bounds.Height}");
            return response;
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

    private Rect ResolveHighlightBoundsUia(
        FlaUI.Core.Application application,
        FlaUI.UIA3.UIA3Automation automation,
        long windowHandle,
        ElementLocator locator,
        string? elementId)
    {
        Window window;
        try
        {
            window = FindWindowByHandle(application, automation, windowHandle);
        }
        catch
        {
            if (!string.IsNullOrWhiteSpace(elementId))
            {
                throw new InvalidOperationException($"stale_element: window_closed for '{elementId}'. Call resolve_element again.");
            }

            throw;
        }

        var rawWalker = automation.TreeWalkerFactory.GetRawViewWalker();
        AutomationElement element;

        if (!string.IsNullOrWhiteSpace(elementId))
        {
            element = ResolveUiaElementById(
                window,
                rawWalker,
                elementId.Trim(),
                out _,
                UiaHandleResolutionMode.RequireRegisteredIdentity);
        }
        else
        {
            var controlWalker = automation.TreeWalkerFactory.GetControlViewWalker();
            element = ResolveElement(window, locator, controlWalker, rawWalker);
        }

        return ToRect(element.BoundingRectangle);
    }

    private async Task<ElementRef> ResolveHighlightElementWpfAsync(
        long windowHandle,
        ElementLocator locator,
        string? agentElementId,
        CancellationToken cancellationToken)
    {
        var client = await EnsureAgentConnectedOrNullAsync(cancellationToken).ConfigureAwait(false);
        if (client is null)
        {
            throw new InvalidOperationException("WPF agent is not connected. Call inject_agent first.");
        }

        return await client.CallAsync<ElementRef>(
            "wpf/resolve_element",
            new ResolveWpfElementRequest(
                WindowHandle: windowHandle,
                Locator: string.IsNullOrWhiteSpace(agentElementId) ? locator : null,
                ElementId: agentElementId,
                RootXPath: null,
                VisibleOnly: true,
                MaxNodes: 2000,
                ReturnFields: FindReturnFields.Standard),
            cancellationToken).ConfigureAwait(false);
    }

    private void RememberHighlight(Rect bounds, string color, int thickness, int durationMs)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        _lastHighlight = new LastHighlightRequest(
            bounds,
            color,
            Math.Clamp(thickness, 1, 20),
            DateTime.UtcNow.AddMilliseconds(Math.Clamp(durationMs, 1, 60_000)));
    }

    private void DrawActiveHighlightOverlay(Bitmap bitmap, Rect capturedBounds)
    {
        var highlight = _lastHighlight;
        if (highlight is null)
        {
            return;
        }

        if (highlight.ExpiresAtUtc < DateTime.UtcNow)
        {
            _lastHighlight = null;
            return;
        }

        AnnotateBitmap(
            bitmap,
            capturedBounds,
            highlight.Bounds,
            highlight.Color,
            highlight.Thickness,
            label: null);
    }

    private static bool TryGetHighlightProbePoint(Rect bounds, out int xScreen, out int yScreen)
    {
        xScreen = 0;
        yScreen = 0;

        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return false;
        }

        var virtualScreen = DisplayDiagnostics.GetVirtualScreenBounds();
        var intersection = Intersect(bounds, virtualScreen);
        if (intersection.Width <= 0 || intersection.Height <= 0)
        {
            return false;
        }

        xScreen = intersection.X + Math.Max(0, intersection.Width / 2);
        yScreen = intersection.Y + Math.Max(0, intersection.Height / 2);
        return true;
    }

    private static Rect Intersect(Rect a, Rect b)
    {
        var ax2 = (long)a.X + a.Width;
        var ay2 = (long)a.Y + a.Height;
        var bx2 = (long)b.X + b.Width;
        var by2 = (long)b.Y + b.Height;

        var left = Math.Max(a.X, b.X);
        var top = Math.Max(a.Y, b.Y);
        var right = Math.Min(ax2, bx2);
        var bottom = Math.Min(ay2, by2);

        var width = (int)Math.Max(0, right - left);
        var height = (int)Math.Max(0, bottom - top);
        return new Rect(left, top, width, height);
    }

    private static ElementRef SelectBestBoundsMatch(Rect target, PickWpfElementAtPointResponse picked)
    {
        var candidates = new List<ElementRef>(1 + (picked.Ancestors?.Count ?? 0))
        {
            picked.Element
        };

        if (picked.Ancestors is { Count: > 0 })
        {
            candidates.AddRange(picked.Ancestors);
        }

        ElementRef best = picked.Element;
        var bestScore = double.NegativeInfinity;

        foreach (var candidate in candidates)
        {
            if (candidate.Bounds is not Rect candidateBounds || candidateBounds.Width <= 0 || candidateBounds.Height <= 0)
            {
                continue;
            }

            var score = ComputeIoU(target, candidateBounds);
            if (score > bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }

        return best;
    }

    private static double ComputeIoU(Rect a, Rect b)
    {
        if (a.Width <= 0 || a.Height <= 0 || b.Width <= 0 || b.Height <= 0)
        {
            return 0;
        }

        var intersection = Intersect(a, b);
        if (intersection.Width <= 0 || intersection.Height <= 0)
        {
            return 0;
        }

        var intersectionArea = (double)intersection.Width * intersection.Height;
        var areaA = (double)a.Width * a.Height;
        var areaB = (double)b.Width * b.Height;
        var union = areaA + areaB - intersectionArea;
        if (union <= 0)
        {
            return 0;
        }

        return intersectionArea / union;
    }
}
