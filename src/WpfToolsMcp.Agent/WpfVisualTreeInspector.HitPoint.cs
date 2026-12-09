using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Snoop.Data.Tree;
using WpfToolsMcp.Contracts;
using WpfPoint = System.Windows.Point;
using WpfRect = System.Windows.Rect;

namespace WpfToolsMcp.Agent;

internal static partial class WpfVisualTreeInspector
{
    private const int HitPointGridSize = 25;

    /// <summary>
    /// Finds a point where the mouse reaches the element. The center of the bounds comes first. It can miss a
    /// shape that is not a rectangle, and another element can cover it.
    /// </summary>
    public static GetWpfHitPointResponse GetHitPoint(
        string ownerId,
        GetWpfHitPointRequest request,
        CancellationToken cancellationToken)
    {
        var window = ResolveWindow(request.WindowHandle);
        using var treeService = new VisualTreeService();
        var element = !string.IsNullOrWhiteSpace(request.ElementId)
            ? ElementHandles.Resolve(ownerId, request.WindowHandle, request.ElementId.Trim())
            : ResolveByXPath(treeService, window, NormalizeXPath(request.XPath ?? ""), visibleOnly: false, cancellationToken);
        if (element is not UIElement target ||
            PresentationSource.FromVisual(target) is not HwndSource { RootVisual: UIElement root } source)
        {
            throw AgentToolError.InvalidOperation(
                "wpf_element_has_no_bounds",
                $"wpf_element_has_no_bounds: the WPF type '{element.GetType().Name}' has no place on the screen.");
        }

        (WpfPoint Screen, DependencyObject? Hit)? center = null;
        foreach (var candidate in GetHitPointCandidates(target, root))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // The mouse moves in whole pixels.
            var screen = root.PointToScreen(candidate);
            screen = new WpfPoint(Math.Floor(screen.X), Math.Floor(screen.Y));
            var hit = HitTestVisible(root, root.PointFromScreen(screen));
            if (hit is not null && IsSameOrAncestor(target, hit))
            {
                return new GetWpfHitPointResponse((int)screen.X, (int)screen.Y, source.Handle.ToInt64());
            }

            center ??= (screen, hit);
        }

        if (center is not { Hit: { } centerHit } missed)
        {
            throw AgentToolError.InvalidOperation(
                "element_offscreen",
                $"element_offscreen: no part of the {element.GetType().Name}{DescribeLabel(element)} is in the visible area of its window.");
        }

        // An element without a background does not take the mouse. Its parent does, and nothing is in the way.
        var isCovered = !IsSameOrAncestor(centerHit, target);
        return new GetWpfHitPointResponse((int)missed.Screen.X, (int)missed.Screen.Y, source.Handle.ToInt64())
        {
            CoveredBy = isCovered ? centerHit.GetType().Name + DescribeLabel(centerHit) : null
        };
    }

    private static IEnumerable<WpfPoint> GetHitPointCandidates(UIElement target, UIElement root)
    {
        var toRoot = ReferenceEquals(target, root) ? Transform.Identity : target.TransformToAncestor(root);
        var area = new WpfRect(target.RenderSize);

        // A drawing can be outside the layout size of its element.
        var drawn = VisualTreeHelper.GetDescendantBounds(target);
        var bounds = toRoot.TransformBounds(drawn.IsEmpty ? area : WpfRect.Union(area, drawn));
        bounds.Intersect(GetClipBounds(target, root));
        if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
        {
            yield break;
        }

        if (area is { Width: > 0, Height: > 0 } && toRoot.TryTransform(new WpfPoint(area.Width / 2, area.Height / 2), out var center) && bounds.Contains(center))
        {
            yield return center;
        }

        // The grid can miss a thin line.
        if (target is Shape { Stroke: not null } shape)
        {
            var line = PathGeometry.CreateFromGeometry(shape.RenderedGeometry);
            foreach (var fraction in new[] { 0.5, 0.25, 0.75, 0.1, 0.9 })
            {
                line.GetPointAtFractionLength(fraction, out var point, out _);
                if (toRoot.TryTransform(point, out var transformed) && bounds.Contains(transformed))
                {
                    yield return transformed;
                }
            }
        }

        var middle = new WpfPoint(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        var grid =
            from row in Enumerable.Range(0, HitPointGridSize)
            from column in Enumerable.Range(0, HitPointGridSize)
            let point = new WpfPoint(
                bounds.X + bounds.Width * (column + 0.5) / HitPointGridSize,
                bounds.Y + bounds.Height * (row + 0.5) / HitPointGridSize)
            orderby (point - middle).LengthSquared
            select point;
        foreach (var point in grid)
        {
            yield return point;
        }
    }

    /// <summary>The part of the window in which the ancestors of an element, such as a scroll area, show it.</summary>
    private static WpfRect GetClipBounds(UIElement target, UIElement root)
    {
        var visible = new WpfRect(root.RenderSize);
        for (DependencyObject? current = target; current is Visual visual; current = VisualTreeHelper.GetParent(current))
        {
            if (VisualTreeHelper.GetClip(visual) is { } clip)
            {
                visible.Intersect(ReferenceEquals(visual, root) ? clip.Bounds : visual.TransformToAncestor(root).TransformBounds(clip.Bounds));
            }
        }

        return visible;
    }

    /// <summary>InputHitTest skips disabled elements, but a disabled element can show a tooltip.</summary>
    private static DependencyObject? HitTestVisible(Visual root, WpfPoint point)
    {
        DependencyObject? hit = null;
        VisualTreeHelper.HitTest(
            root,
            candidate => candidate is UIElement { IsVisible: false } or UIElement { IsHitTestVisible: false }
                ? HitTestFilterBehavior.ContinueSkipSelfAndChildren
                : HitTestFilterBehavior.Continue,
            result =>
            {
                hit = result.VisualHit;
                return HitTestResultBehavior.Stop;
            },
            new PointHitTestParameters(point));
        return hit;
    }

    private static bool IsSameOrAncestor(DependencyObject ancestor, DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }

        return false;
    }
}
