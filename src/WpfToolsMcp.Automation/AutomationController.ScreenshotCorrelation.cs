using System.Drawing;
using System.Runtime.InteropServices;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using WpfToolsMcp.AgentProtocol;
using WpfToolsMcp.Contracts;

namespace WpfToolsMcp.Automation;

public sealed partial class AutomationController
{
    private const int MaximumScreenshotCorrelationCandidates = 25;
    private const int MaximumScreenshotCorrelationNodes = 200_000;
    private const int MaximumScreenshotCorrelationAncestors = 20;

    private async Task<ScreenshotCorrelationResult> CorrelateScreenshotAsync(
        Window window,
        long windowHandle,
        Bitmap bitmap,
        Rect capturedBounds,
        ScreenshotCorrelationOptions options,
        ScreenshotCaptureContext captureContext,
        CancellationToken cancellationToken)
    {
        options = NormalizeScreenshotCorrelationOptions(options);
        var imageRegion = new Rect(options.X, options.Y, options.Width, options.Height);
        var screenRegion = ScreenshotCorrelationGeometry.MapImageRegionToScreen(
            imageRegion,
            bitmap.Width,
            bitmap.Height,
            capturedBounds);
        var screenPoint = imageRegion.Width == 1 && imageRegion.Height == 1
            ? ScreenshotCorrelationGeometry.GetCanonicalScreenPoint(screenRegion)
            : null;

        var maxCandidates = options.MaxCandidates;
        var maxNodes = options.MaxNodes;
        var maxAncestors = options.MaxAncestors;

        // Only the UIA half needs the peers, so the agent is asked only before it runs.
        IReadOnlyList<UiaMappingSource>? wpfPeers = null;
        var peersRead = false;
        async Task<IReadOnlyList<UiaMappingSource>?> GetWpfPeersAsync()
        {
            if (!peersRead)
            {
                wpfPeers = await TryGetWpfPeersAtPointAsync(window, windowHandle, screenPoint, cancellationToken).ConfigureAwait(false);
                peersRead = true;
            }

            return wpfPeers;
        }

        var backends = new List<ScreenshotCorrelationBackendResult>(2);
        switch (options.Backend)
        {
            case ScreenshotCorrelationBackend.Auto:
            {
                var route = GetAutoBackendRoute(window);
                var client = route == AutoBackendRoute.Uia
                    ? null
                    : await EnsureAgentConnectedOrNullAsync(cancellationToken).ConfigureAwait(false);
                if (client is not null && AgentSupportsCapability(client, AgentProtocolCapabilities.CorrelateScreenshotRegion))
                {
                    try
                    {
                        backends.Add(await CorrelateScreenshotWpfAsync(
                            client,
                            windowHandle,
                            screenRegion,
                            screenPoint,
                            maxCandidates,
                            maxNodes,
                            options.IncludeAncestors,
                            maxAncestors,
                            cancellationToken).ConfigureAwait(false));
                    }
                    catch (InvalidOperationException ex) when (IsPerWindowAutoWpfMiss(ex))
                    {
                        backends.Add(CorrelateScreenshotUia(
                            window,
                            windowHandle,
                            screenRegion,
                            screenPoint,
                            await GetWpfPeersAsync().ConfigureAwait(false),
                            maxCandidates,
                            maxNodes,
                            options.IncludeAncestors,
                            maxAncestors,
                            captureContext.Viewport,
                            cancellationToken));
                    }
                }
                else
                {
                    backends.Add(CorrelateScreenshotUia(
                        window,
                        windowHandle,
                        screenRegion,
                        screenPoint,
                        await GetWpfPeersAsync().ConfigureAwait(false),
                        maxCandidates,
                        maxNodes,
                        options.IncludeAncestors,
                        maxAncestors,
                        captureContext.Viewport,
                        cancellationToken));
                }

                break;
            }
            case ScreenshotCorrelationBackend.Uia:
                backends.Add(CorrelateScreenshotUia(
                    window,
                    windowHandle,
                    screenRegion,
                    screenPoint,
                    await GetWpfPeersAsync().ConfigureAwait(false),
                    maxCandidates,
                    maxNodes,
                    options.IncludeAncestors,
                    maxAncestors,
                    captureContext.Viewport,
                    cancellationToken));
                break;
            case ScreenshotCorrelationBackend.Wpf:
            {
                var client = await RequireScreenshotCorrelationAgentAsync(cancellationToken).ConfigureAwait(false);
                backends.Add(await CorrelateScreenshotWpfAsync(
                    client,
                    windowHandle,
                    screenRegion,
                    screenPoint,
                    maxCandidates,
                    maxNodes,
                    options.IncludeAncestors,
                    maxAncestors,
                    cancellationToken).ConfigureAwait(false));
                break;
            }
            case ScreenshotCorrelationBackend.Both:
            {
                backends.Add(CorrelateScreenshotUia(
                    window,
                    windowHandle,
                    screenRegion,
                    screenPoint,
                    await GetWpfPeersAsync().ConfigureAwait(false),
                    maxCandidates,
                    maxNodes,
                    options.IncludeAncestors,
                    maxAncestors,
                    captureContext.Viewport,
                    cancellationToken));

                var client = await RequireScreenshotCorrelationAgentAsync(cancellationToken).ConfigureAwait(false);
                backends.Add(await CorrelateScreenshotWpfAsync(
                    client,
                    windowHandle,
                    screenRegion,
                    screenPoint,
                    maxCandidates,
                    maxNodes,
                    options.IncludeAncestors,
                    maxAncestors,
                    cancellationToken).ConfigureAwait(false));
                break;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(options.Backend), options.Backend, "Unsupported correlation backend.");
        }

        IReadOnlyList<ScreenshotCorrelationAnnotation> annotations = [];
        if (options.Annotate)
        {
            (backends, annotations) = ApplyScreenshotCorrelationAnnotations(bitmap, capturedBounds, backends);
        }

        return new ScreenshotCorrelationResult(
            ImageRegion: imageRegion,
            ScreenRegionPhysicalPixels: screenRegion,
            Backends: backends,
            ReturnedCandidates: backends.Sum(result => result.ReturnedCandidates),
            DiscoveredCandidates: backends.Sum(result => result.DiscoveredCandidates),
            ScannedNodes: backends.Sum(result => result.ScannedNodes),
            Ambiguous: backends.Any(result => result.HasOverlaps),
            Annotations: annotations,
            CaptureContext: captureContext,
            ScreenPointPhysicalPixels: screenPoint);
    }

    private ScreenshotCorrelationBackendResult CorrelateScreenshotUia(
        Window window,
        long windowHandle,
        Rect screenRegion,
        ScreenshotCorrelationPoint? screenPoint,
        IReadOnlyList<UiaMappingSource>? wpfPeers,
        int maxCandidates,
        int maxNodes,
        bool includeAncestors,
        int maxAncestors,
        ViewportConditions viewport,
        CancellationToken cancellationToken)
    {
        var automation = EnsureAutomation();
        var walker = automation.TreeWalkerFactory.GetRawViewWalker();
        AutomationElement? directElement = null;

        if (screenPoint is not null)
        {
            try
            {
                var fromPoint = automation.FromPoint(new System.Drawing.Point(screenPoint.X, screenPoint.Y));
                if (fromPoint is not null &&
                    fromPoint.Properties.ProcessId.Value == EnsureAttached().ProcessId &&
                    IsElementWithinWindow(window, fromPoint, walker))
                {
                    directElement = fromPoint;
                }
            }
            catch
            {
                directElement = null;
            }
        }

        var matches = new List<UiaCorrelationNode>();
        var scannedNodes = 0;

        // One call for each parent gets its children with the properties that the scan reads. A walk asks for each
        // child and each property alone, which takes seconds in a window with thousands of elements. While the
        // request is active, FlaUI reads the properties from the cache. The scan still stops at maxNodes.
        bool scanComplete;
        var cacheRequest = CreateCorrelationCacheRequest(automation);
        var cachedWindow = TryGetCachedElement(cacheRequest, window);
        if (cachedWindow is not null)
        {
            using (cacheRequest.Activate())
            {
                scanComplete = Scan(
                    cachedWindow,
                    element => element.FindAll(FlaUI.Core.Definitions.TreeScope.Children, FlaUI.Core.Conditions.TrueCondition.Default));
            }
        }
        else
        {
            scanComplete = Scan(window, element => GetChildren(element, walker));
        }

        bool Scan(AutomationElement rootElement, Func<AutomationElement, IReadOnlyList<AutomationElement>> getChildren)
        {
            var nextNodeId = 0;
            var stack = new Stack<UiaCorrelationNode>();
            stack.Push(new UiaCorrelationNode(
                Id: nextNodeId++,
                Element: rootElement,
                XPath: "/Window",
                Bounds: TryGetCorrelationBounds(rootElement),
                Depth: 0,
                Order: 0,
                Parent: null));
            var traversalOrder = 0;

            while (stack.Count > 0 && scannedNodes < maxNodes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var current = stack.Pop();
                scannedNodes++;

                if (current.Bounds is { } bounds &&
                    MatchesCorrelationRegion(bounds, screenRegion, screenPoint))
                {
                    matches.Add(current);
                }

                IReadOnlyList<AutomationElement> children;
                try
                {
                    children = getChildren(current.Element);
                }
                catch (Exception ex) when (ex is COMException or FlaUI.Core.Exceptions.FlaUIException or InvalidOperationException)
                {
                    continue;
                }

                if (children.Count == 0)
                {
                    continue;
                }

                var labels = children.Select(GetXPathLabel).ToArray();
                var countsByLabel = labels
                    .GroupBy(label => label, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
                var runningIndexByLabel = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                for (var i = children.Count - 1; i >= 0; i--)
                {
                    var child = children[i];
                    var label = labels[i];
                    runningIndexByLabel.TryGetValue(label, out var reverseIndex);
                    reverseIndex++;
                    runningIndexByLabel[label] = reverseIndex;
                    var segment = countsByLabel[label] > 1
                        ? $"{label}[{countsByLabel[label] - reverseIndex + 1}]"
                        : label;

                    stack.Push(new UiaCorrelationNode(
                        Id: nextNodeId++,
                        Element: child,
                        XPath: $"{current.XPath}/{segment}",
                        Bounds: TryGetCorrelationBounds(child),
                        Depth: current.Depth + 1,
                        Order: traversalOrder++,
                        Parent: current));
                }
            }

            return stack.Count == 0;
        }

        // WPF hit testing knows which element takes the mouse at the point. UI Automation finds the element by the
        // bounds, so it can name an empty overlay. Only the matches contain the point, so only they are compared.
        // The first peer with exactly one matching node decides. Two matching nodes are not a reliable answer.
        var directIds = new HashSet<int>();
        var wpfDirect = wpfPeers?
            .Select(peer => matches.Where(match => IsUiaNodeOfPeer(match, peer)).Take(2).ToArray())
            .FirstOrDefault(found => found.Length > 0) is [var single] ? single : null;
        if (wpfDirect is not null)
        {
            directIds.Add(wpfDirect.Id);
        }
        else if (directElement is not null)
        {
            foreach (var match in matches.Where(match => AreSameElement(match.Element, directElement)))
            {
                directIds.Add(match.Id);
            }
        }

        var matchedAncestorIds = new HashSet<int>();
        foreach (var match in matches)
        {
            for (var parent = match.Parent; parent is not null; parent = parent.Parent)
            {
                matchedAncestorIds.Add(parent.Id);
            }
        }

        var candidates = matches
            .Where(match => directIds.Contains(match.Id) || !matchedAncestorIds.Contains(match.Id))
            .OrderByDescending(match => directIds.Contains(match.Id))
            .ThenByDescending(match => screenPoint is not null ? 0L : IntersectionArea(match.Bounds!, screenRegion))
            .ThenBy(match => BoundsArea(match.Bounds!))
            .ThenByDescending(match => match.Depth)
            .ThenBy(match => match.Order)
            .ToArray();

        var returned = new List<ScreenshotCorrelationCandidate>(Math.Min(maxCandidates, candidates.Length));
        for (var i = 0; i < candidates.Length && i < maxCandidates; i++)
        {
            var match = candidates[i];
            var bounds = match.Bounds!;
            var intersection = ScreenshotCorrelationGeometry.Intersect(bounds, screenRegion)!;
            var elementId = _elementHandles.RegisterUia(
                windowHandle,
                match.XPath,
                TryGetRuntimeId(match.Element),
                match.Element.ControlType.ToString(),
                GetAutomationId(match.Element),
                GetName(match.Element),
                GetClassName(match.Element));
            var element = BuildElementRefUia(
                match.Element,
                match.XPath,
                FindReturnFields.Standard,
                elementId,
                viewport.ClientBoundsPhysicalPixels);

            IReadOnlyList<ElementRef>? ancestors = null;
            if (includeAncestors)
            {
                ancestors = BuildUiaCorrelationAncestors(
                    match,
                    windowHandle,
                    maxAncestors,
                    viewport.ClientBoundsPhysicalPixels);
            }

            returned.Add(new ScreenshotCorrelationCandidate(
                Index: i + 1,
                Backend: InspectionBackend.Uia,
                Element: element,
                MatchKind: directIds.Contains(match.Id)
                    ? ScreenshotCorrelationMatchKind.DirectHit
                    : ScreenshotCorrelationMatchKind.BoundsIntersection,
                IntersectionPhysicalPixels: intersection,
                Ancestors: ancestors));
        }

        var directHitIndex = returned.FirstOrDefault(candidate => candidate.MatchKind == ScreenshotCorrelationMatchKind.DirectHit)?.Index;
        var candidateLimitReached = candidates.Length > returned.Count;
        var truncated = !scanComplete || candidateLimitReached;
        var truncatedReason = !scanComplete
            ? "maxNodes"
            : candidateLimitReached
                ? "maxCandidates"
                : null;

        return new ScreenshotCorrelationBackendResult(
            Backend: InspectionBackend.Uia,
            Candidates: returned,
            ReturnedCandidates: returned.Count,
            DiscoveredCandidates: candidates.Length,
            ScannedNodes: scannedNodes,
            ScanComplete: scanComplete,
            Truncated: truncated,
            TruncatedReason: truncatedReason,
            DirectHitIndex: directHitIndex,
            HasOverlaps: HasOverlappingUiaCandidates(candidates, screenRegion, screenPoint));
    }

    private IReadOnlyList<ElementRef> BuildUiaCorrelationAncestors(
        UiaCorrelationNode candidate,
        long windowHandle,
        int maxAncestors,
        Rect viewportBounds)
    {
        if (maxAncestors == 0)
        {
            return [];
        }

        var results = new List<ElementRef>(maxAncestors);
        for (var current = candidate.Parent; current is not null && results.Count < maxAncestors; current = current.Parent)
        {
            var elementId = _elementHandles.RegisterUia(
                windowHandle,
                current.XPath,
                TryGetRuntimeId(current.Element),
                current.Element.ControlType.ToString(),
                GetAutomationId(current.Element),
                GetName(current.Element),
                GetClassName(current.Element));
            results.Add(BuildElementRefUia(
                current.Element,
                current.XPath,
                FindReturnFields.Standard,
                elementId,
                viewportBounds));
        }

        return results;
    }

    private async Task<ScreenshotCorrelationBackendResult> CorrelateScreenshotWpfAsync(
        AgentClient client,
        long windowHandle,
        Rect screenRegion,
        ScreenshotCorrelationPoint? screenPoint,
        int maxCandidates,
        int maxNodes,
        bool includeAncestors,
        int maxAncestors,
        CancellationToken cancellationToken)
    {
        var response = await CallCorrelateScreenshotWhenSupportedAsync(
            GetAgentCapabilities(client),
            () => client.CallAsync<CorrelateWpfScreenshotRegionResponse>(
                AgentProtocolCapabilities.CorrelateScreenshotRegion,
                new CorrelateWpfScreenshotRegionRequest(
                    ScreenRegionPhysicalPixels: screenRegion,
                    WindowHandle: windowHandle,
                    MaxCandidates: maxCandidates,
                    MaxNodes: maxNodes,
                    IncludeAncestors: includeAncestors,
                    MaxAncestors: maxAncestors,
                    ScreenPointPhysicalPixels: screenPoint),
                cancellationToken)).ConfigureAwait(false);

        var normalizedCandidates = response.Result.Candidates
            .Select(candidate => candidate with
            {
                Backend = InspectionBackend.Wpf,
                Element = NormalizeWpfCorrelationElement(windowHandle, candidate.Element),
                Ancestors = candidate.Ancestors?.Select(ancestor => NormalizeWpfCorrelationElement(windowHandle, ancestor)).ToArray()
            })
            .ToArray();

        return response.Result with
        {
            Backend = InspectionBackend.Wpf,
            Candidates = normalizedCandidates,
            ReturnedCandidates = normalizedCandidates.Length
        };
    }

    private ElementRef NormalizeWpfCorrelationElement(long windowHandle, ElementRef element)
    {
        var publicId = _elementHandles.RegisterWpf(
            windowHandle,
            element.XPath,
            element.ElementIdWpf,
            element.Type,
            element.AutomationId,
            element.Name,
            element.ClassName,
            element.Bounds);
        return element with { ElementId = publicId, ElementIdWpf = null };
    }

    private async Task<AgentClient> RequireScreenshotCorrelationAgentAsync(CancellationToken cancellationToken)
    {
        var client = await EnsureAgentConnectedOrNullAsync(cancellationToken).ConfigureAwait(false);
        if (client is null)
        {
            throw new InvalidOperationException("WPF agent is not connected. Call inject_agent first.");
        }

        return client;
    }

    internal static Task<T> CallCorrelateScreenshotWhenSupportedAsync<T>(
        AgentCapabilitiesResponse? capabilities,
        Func<Task<T>> call)
    {
        ArgumentNullException.ThrowIfNull(call);
        return capabilities is not null &&
               capabilities.Capabilities.Contains(
                   AgentProtocolCapabilities.CorrelateScreenshotRegion,
                   StringComparer.Ordinal)
            ? call()
            : Task.FromException<T>(CreateScreenshotCorrelationCapabilityException());
    }

    internal static InvalidOperationException CreateScreenshotCorrelationCapabilityException() =>
        new(
            "agent_capability_unavailable: screenshot correlation requires the current WPF agent. " +
            "Restart the target application, start a new MCP session, and attach again so the current agent can be injected.");

    internal static ScreenshotCorrelationOptions NormalizeScreenshotCorrelationOptions(
        ScreenshotCorrelationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options with
        {
            MaxCandidates = Math.Clamp(options.MaxCandidates, 1, MaximumScreenshotCorrelationCandidates),
            MaxNodes = Math.Clamp(options.MaxNodes, 1, MaximumScreenshotCorrelationNodes),
            MaxAncestors = Math.Clamp(options.MaxAncestors, 0, MaximumScreenshotCorrelationAncestors)
        };
    }

    private static (List<ScreenshotCorrelationBackendResult> Backends, IReadOnlyList<ScreenshotCorrelationAnnotation> Annotations)
        ApplyScreenshotCorrelationAnnotations(
            Bitmap bitmap,
            Rect capturedBounds,
            IReadOnlyList<ScreenshotCorrelationBackendResult> backends)
    {
        var plans = new List<(InspectionBackend Backend, int Index, Rect Bounds, ScreenshotCorrelationAnnotation Annotation)>();
        foreach (var backend in backends)
        {
            foreach (var candidate in backend.Candidates)
            {
                if (candidate.Element.Bounds is { } bounds &&
                    ScreenshotCorrelationGeometry.MapScreenRegionToImage(
                        bounds,
                        bitmap.Width,
                        bitmap.Height,
                        capturedBounds) is { } imageBounds)
                {
                    var labelPrefix = candidate.Backend == InspectionBackend.Wpf ? "W" : "U";
                    var color = candidate.Backend == InspectionBackend.Wpf ? "#DC2626" : "#2563EB";
                    var annotation = new ScreenshotCorrelationAnnotation(
                        Index: candidate.Index,
                        Backend: candidate.Backend,
                        ImageBounds: imageBounds,
                        Label: $"{labelPrefix}{candidate.Index}",
                        Color: color);
                    plans.Add((candidate.Backend, candidate.Index, bounds, annotation));
                }
            }
        }

        var applied = new Dictionary<(InspectionBackend Backend, int Index), ScreenshotCorrelationAnnotation>();
        foreach (var plan in plans.AsEnumerable().Reverse())
        {
            try
            {
                AnnotateBitmap(
                    bitmap,
                    capturedBounds,
                    plan.Bounds,
                    plan.Annotation.Color,
                    thickness: 3,
                    plan.Annotation.Label);
                applied[(plan.Backend, plan.Index)] = plan.Annotation;
            }
            catch
            {
                // Annotation is supplemental evidence; the capture and correlation remain useful.
            }
        }

        var updatedBackends = backends
            .Select(backend => backend with
            {
                Candidates = backend.Candidates
                    .Select(candidate => candidate with
                    {
                        Annotation = applied.GetValueOrDefault((candidate.Backend, candidate.Index))
                    })
                    .ToArray()
            })
            .ToList();
        var annotations = plans
            .Select(plan => applied.GetValueOrDefault((plan.Backend, plan.Index)))
            .Where(annotation => annotation is not null)
            .Cast<ScreenshotCorrelationAnnotation>()
            .ToArray();

        return (updatedBackends, annotations);
    }

    private static ScreenshotObscurationInfo CaptureScreenshotObscuration(
        IntPtr targetWindow,
        Rect capturedBounds,
        ScreenshotCaptureMode captureModeUsed)
    {
        if (captureModeUsed == ScreenshotCaptureMode.PrintWindow)
        {
            return new ScreenshotObscurationInfo(
                ScreenshotObscurationState.NotApplicable,
                SampledPoints: 0,
                ObscuredPoints: 0,
                Reason: "printWindowCaptureIsIndependentOfDesktopOcclusion");
        }

        if (!OperatingSystem.IsWindows() || capturedBounds.Width <= 0 || capturedBounds.Height <= 0)
        {
            return new ScreenshotObscurationInfo(
                ScreenshotObscurationState.Unknown,
                SampledPoints: 0,
                ObscuredPoints: 0,
                Reason: "screenOcclusionSamplingUnavailable");
        }

        var targetRoot = GetTopLevelRootWindow(targetWindow);
        if (targetRoot == IntPtr.Zero)
        {
            return new ScreenshotObscurationInfo(
                ScreenshotObscurationState.Unknown,
                SampledPoints: 0,
                ObscuredPoints: 0,
                Reason: "targetRootWindowUnavailable");
        }

        var right = capturedBounds.X + capturedBounds.Width - 1;
        var bottom = capturedBounds.Y + capturedBounds.Height - 1;
        var points = new[]
        {
            new NativeMousePoint(capturedBounds.X + capturedBounds.Width / 2, capturedBounds.Y + capturedBounds.Height / 2),
            new NativeMousePoint(capturedBounds.X, capturedBounds.Y),
            new NativeMousePoint(right, capturedBounds.Y),
            new NativeMousePoint(capturedBounds.X, bottom),
            new NativeMousePoint(right, bottom)
        }
        .Distinct()
        .ToArray();

        var sampledRoots = new List<long?>(points.Length);
        foreach (var point in points)
        {
            var windowAtPoint = WindowFromPoint(point);
            if (windowAtPoint == IntPtr.Zero)
            {
                sampledRoots.Add(null);
                continue;
            }

            var root = GetTopLevelRootWindow(windowAtPoint);
            if (root == IntPtr.Zero)
            {
                sampledRoots.Add(null);
                continue;
            }

            sampledRoots.Add(root.ToInt64());
        }

        return ClassifyScreenshotObscurationSamples(targetRoot.ToInt64(), sampledRoots);
    }

    internal static ScreenshotObscurationInfo ClassifyScreenshotObscurationSamples(
        long targetRootWindowHandle,
        IReadOnlyList<long?> sampledRootWindowHandles)
    {
        ArgumentNullException.ThrowIfNull(sampledRootWindowHandles);
        if (targetRootWindowHandle == 0)
        {
            return new ScreenshotObscurationInfo(
                ScreenshotObscurationState.Unknown,
                SampledPoints: sampledRootWindowHandles.Count,
                ObscuredPoints: 0,
                Reason: "targetRootWindowUnavailable");
        }

        var unknownPoints = sampledRootWindowHandles.Count(handle => handle is null or 0);
        var obscuringHandles = sampledRootWindowHandles
            .Where(handle => handle is not null and not 0 && handle != targetRootWindowHandle)
            .Select(handle => handle!.Value)
            .Distinct()
            .Order()
            .ToArray();
        var obscuredPoints = sampledRootWindowHandles.Count(
            handle => handle is not null and not 0 && handle != targetRootWindowHandle);

        if (obscuredPoints > 0)
        {
            return new ScreenshotObscurationInfo(
                ScreenshotObscurationState.PotentiallyObscured,
                SampledPoints: sampledRootWindowHandles.Count,
                ObscuredPoints: obscuredPoints,
                ObscuringWindowHandles: obscuringHandles,
                Reason: "screenCaptureSamplePointsResolvedToOtherWindows");
        }

        if (unknownPoints > 0)
        {
            return new ScreenshotObscurationInfo(
                ScreenshotObscurationState.Unknown,
                SampledPoints: sampledRootWindowHandles.Count,
                ObscuredPoints: 0,
                Reason: "oneOrMoreScreenSamplePointsCouldNotBeResolved");
        }

        return new ScreenshotObscurationInfo(
            ScreenshotObscurationState.ClearAtSamplePoints,
            SampledPoints: sampledRootWindowHandles.Count,
            ObscuredPoints: 0);
    }

    private static IntPtr GetTopLevelRootWindow(IntPtr windowHandle)
    {
        var root = GetAncestor(windowHandle, GetAncestorRoot);
        return root == IntPtr.Zero ? windowHandle : root;
    }

    private const uint GetAncestorRoot = 2;

    private static bool MatchesCorrelationRegion(
        Rect elementBounds,
        Rect query,
        ScreenshotCorrelationPoint? screenPoint) =>
        screenPoint is not null
            ? ScreenshotCorrelationGeometry.ContainsPoint(elementBounds, screenPoint.X, screenPoint.Y)
            : ScreenshotCorrelationGeometry.Intersect(elementBounds, query) is not null;

    private static CacheRequest CreateCorrelationCacheRequest(FlaUI.Core.AutomationBase automation)
    {
        var request = new CacheRequest
        {
            TreeScope = FlaUI.Core.Definitions.TreeScope.Element,
            AutomationElementMode = FlaUI.Core.Definitions.AutomationElementMode.Full
        };
        request.Add(automation.PropertyLibrary.Element.ControlType);
        request.Add(automation.PropertyLibrary.Element.ClassName);
        request.Add(automation.PropertyLibrary.Element.BoundingRectangle);
        return request;
    }

    /// <summary>The element with the properties of the request in the cache, or null if UI Automation cannot give it.</summary>
    private static AutomationElement? TryGetCachedElement(CacheRequest request, AutomationElement element)
    {
        try
        {
            using (request.Activate())
            {
                return element.FindFirst(FlaUI.Core.Definitions.TreeScope.Element, FlaUI.Core.Conditions.TrueCondition.Default);
            }
        }
        catch (Exception ex) when (ex is COMException or FlaUI.Core.Exceptions.FlaUIException or InvalidOperationException or TimeoutException)
        {
            return null;
        }
    }

    /// <summary>UI Automation reads its values from the peer, so they are equal: type, ID, name, class, and bounds.</summary>
    private static bool IsUiaNodeOfPeer(UiaCorrelationNode node, UiaMappingSource peer)
    {
        if (node.Bounds is not { } bounds ||
            !string.Equals(GetControlTypeName(node.Element), peer.ControlType, StringComparison.OrdinalIgnoreCase) ||
            !SameText(GetAutomationId(node.Element), peer.AutomationId) ||
            !SameText(GetName(node.Element), peer.Name) ||
            !SameText(GetClassName(node.Element), peer.ClassName))
        {
            return false;
        }

        // An empty value and a missing one are the same.
        static bool SameText(string? uia, string? wpf) =>
            string.Equals(string.IsNullOrEmpty(uia) ? null : uia, string.IsNullOrEmpty(wpf) ? null : wpf, StringComparison.Ordinal);

        const int tolerance = 2;
        return Math.Abs(bounds.X - peer.Bounds.X) <= tolerance &&
               Math.Abs(bounds.Y - peer.Bounds.Y) <= tolerance &&
               Math.Abs(bounds.Width - peer.Bounds.Width) <= tolerance &&
               Math.Abs(bounds.Height - peer.Bounds.Height) <= tolerance;
    }

    /// <summary>
    /// The automation peers at the point, from WPF hit testing, or null if the window is not a WPF window or no
    /// agent is connected.
    /// </summary>
    private async Task<IReadOnlyList<UiaMappingSource>?> TryGetWpfPeersAtPointAsync(
        Window window,
        long windowHandle,
        ScreenshotCorrelationPoint? screenPoint,
        CancellationToken cancellationToken)
    {
        // WPF hit testing in the window does not see a window in front of it, such as a popup or another application.
        if (screenPoint is null ||
            GetAncestor(WindowFromPoint(new NativeMousePoint(screenPoint.X, screenPoint.Y)), GetAncestorRoot) != new IntPtr(windowHandle) ||
            GetAutoBackendRoute(window) == AutoBackendRoute.Uia ||
            await EnsureAgentConnectedOrNullAsync(cancellationToken).ConfigureAwait(false) is not { } client ||
            !AgentSupportsCapability(client, AgentProtocolCapabilities.GetUiaPeersAtPoint))
        {
            return null;
        }

        try
        {
            var response = await client.CallAsync<GetWpfUiaPeersAtPointResponse>(
                AgentProtocolCapabilities.GetUiaPeersAtPoint,
                new GetWpfUiaPeersAtPointRequest(windowHandle, screenPoint.X, screenPoint.Y),
                cancellationToken).ConfigureAwait(false);
            return response.Peers;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            // For example a window that WPF does not show. UI Automation decides as before.
            return null;
        }
    }

    private static Rect? TryGetCorrelationBounds(AutomationElement element)
    {
        try
        {
            var bounds = ToRect(element.BoundingRectangle);
            return bounds.Width > 0 && bounds.Height > 0 ? bounds : null;
        }
        catch
        {
            return null;
        }
    }

    private static long BoundsArea(Rect bounds) => Math.Max(1L, (long)bounds.Width * bounds.Height);

    private static long IntersectionArea(Rect bounds, Rect query)
    {
        var intersection = ScreenshotCorrelationGeometry.Intersect(bounds, query);
        return intersection is null ? 0 : (long)intersection.Width * intersection.Height;
    }

    private static bool HasOverlappingUiaCandidates(
        IReadOnlyList<UiaCorrelationNode> candidates,
        Rect query,
        ScreenshotCorrelationPoint? screenPoint)
    {
        if (screenPoint is not null)
        {
            return candidates.Count > 1;
        }

        return ScreenshotCorrelationOverlap.HasAnyOverlap(
            candidates
                .Select(candidate => candidate.Bounds is { } bounds
                    ? ScreenshotCorrelationGeometry.Intersect(bounds, query)
                    : null)
                .Where(intersection => intersection is not null)
                .Cast<Rect>());
    }

    private sealed record UiaCorrelationNode(
        int Id,
        AutomationElement Element,
        string XPath,
        Rect? Bounds,
        int Depth,
        int Order,
        UiaCorrelationNode? Parent);
}
