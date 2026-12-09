using System.Diagnostics;
using System.Windows;
using Snoop.Data.Tree;
using ContractRect = WpfToolsMcp.Contracts.Rect;

namespace WpfToolsMcp.Agent;

internal static partial class WpfVisualTreeInspector
{
    /// <summary>
    /// A search runs on the UI thread of the application, so its time is limited. The number of elements is
    /// not. The limit is below the 10 seconds after which the server stops waiting for the agent.
    /// </summary>
    private static readonly TimeSpan SearchTimeLimit = TimeSpan.FromSeconds(5);

    /// <summary>Visits a subtree in document order.</summary>
    private static IEnumerable<(DependencyObject Element, TreePath Path)> EnumerateTree(
        DependencyObject root,
        string rootXPath,
        VisualTreeService treeService,
        bool visibleOnly,
        bool includeOffViewport,
        ContractRect? viewportBounds,
        CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var visited = 0;
        var stack = new Stack<(DependencyObject Element, TreePath Path)>();
        stack.Push((root, new TreePath(rootXPath)));
        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsSearchTimeOver(started))
            {
                throw AgentToolError.InvalidOperation(
                    "element_search_timeout",
                    $"element_search_timeout: The search stopped after {SearchTimeLimit.TotalSeconds:F0} seconds and {visited} elements. Use an XPath locator or an elementId.");
            }

            var (current, path) = stack.Pop();
            visited++;
            if (!ReferenceEquals(current, root) && !ShouldIncludeWpfElement(current, visibleOnly, includeOffViewport, viewportBounds))
            {
                continue;
            }

            yield return (current, path);
            foreach (var child in GetChildPaths(GetNamedChildrenWpf(current, treeService, visibleOnly, includeOffViewport, viewportBounds), path))
            {
                stack.Push(child);
            }
        }
    }

    private static bool IsSearchTimeOver(long started) => Stopwatch.GetElapsedTime(started) > SearchTimeLimit;

    /// <summary>Returns the children from last to first, the order in which a stack needs them.</summary>
    private static IEnumerable<(DependencyObject Element, TreePath Path)> GetChildPaths(NamedChild[] children, TreePath parent)
    {
        for (var i = children.Length - 1; i >= 0; i--)
        {
            yield return (children[i].Element, new TreePath(parent, children[i]));
        }
    }

    /// <summary>
    /// Returns the children that the filter accepts. The XPath index counts all the children, so that an
    /// element has the same XPath in all tools, also when its siblings are hidden or shown.
    /// </summary>
    private static NamedChild[] GetNamedChildrenWpf(
        DependencyObject parent,
        VisualTreeService treeService,
        bool visibleOnly,
        bool includeOffViewport,
        ContractRect? viewportBounds)
    {
        var all = GetChildrenWpf(parent, treeService, visibleOnly: false, includeOffViewport: true, viewportBounds: null);
        var siblings = new Siblings(all);
        return all
            .Select((element, index) => new NamedChild(element, siblings, index))
            .Where(child => !visibleOnly || ShouldIncludeWpfElement(child.Element, visibleOnly: true, includeOffViewport, viewportBounds))
            .ToArray();
    }

    private sealed record NamedChild(DependencyObject Element, Siblings Siblings, int Index)
    {
        public string Segment => Siblings.GetSegment(Index);
    }

    /// <summary>
    /// The XPath of an element. Most elements of a search do not match, so the text is created only when
    /// something needs it.
    /// </summary>
    private sealed class TreePath
    {
        private readonly TreePath? _parent;
        private readonly NamedChild? _child;
        private string? _text;

        public TreePath(string text) => _text = text;

        public TreePath(TreePath parent, NamedChild child)
        {
            _parent = parent;
            _child = child;
        }

        public override string ToString() => _text ??= $"{_parent}/{_child!.Segment}";
    }

    private sealed class Siblings(DependencyObject[] elements)
    {
        private string[]? _segments;

        public string GetSegment(int index) => (_segments ??= CreateSegments())[index];

        /// <summary>An element gets an index only if it has siblings with the same label.</summary>
        private string[] CreateSegments()
        {
            var labels = elements.Select(GetXPathLabel).ToArray();
            var counts = labels
                .GroupBy(label => label, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
            var positions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            return labels.Select(label =>
            {
                var position = positions[label] = positions.GetValueOrDefault(label) + 1;
                return counts[label] > 1 ? $"{label}[{position}]" : label;
            }).ToArray();
        }
    }
}
