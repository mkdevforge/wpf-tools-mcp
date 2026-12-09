using System.Diagnostics;
using System.Runtime.InteropServices;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Patterns;
using WpfToolsMcp.Contracts;

namespace WpfToolsMcp.Automation;

public sealed partial class AutomationController
{
    internal const int DefaultListedItems = 100;
    internal const int MaxListedItems = 1_000;

    /// <summary>A drop-down list can load its items when it opens.</summary>
    private const int ItemLoadWaitMs = 1_000;

    private const int MaxItemTextLength = 200;

    /// <summary>
    /// Lists the items of a combo box, list, tab control or tree, in the order that select_item counts them.
    /// </summary>
    public async Task<ListItemsResponse> ListItemsAsync(
        ElementLocator? locator,
        string? elementId,
        long? windowHandle = null,
        int maxItems = DefaultListedItems,
        int timeoutMs = 5_000,
        CancellationToken cancellationToken = default)
    {
        if ((locator is null) == string.IsNullOrWhiteSpace(elementId))
        {
            throw new ArgumentException("list_items requires exactly one of: locator OR elementId.");
        }

        if (maxItems is < 1 or > MaxListedItems)
        {
            throw new ArgumentException($"maxItems must be from 1 to {MaxListedItems}.");
        }

        var trace = BeginTraceSpan("list_items");
        try
        {
            timeoutMs = Math.Clamp(timeoutMs, 0, 60_000);
            var automation = EnsureAutomation();
            var controlWalker = automation.TreeWalkerFactory.GetControlViewWalker();
            var rawWalker = automation.TreeWalkerFactory.GetRawViewWalker();
            var (_, container) = await ResolveItemContainerAsync(
                locator,
                elementId,
                windowHandle,
                autoWait: true,
                timeoutMs,
                pollIntervalMs: 100,
                cancellationToken).ConfigureAwait(false);

            // The text of an item in a closed drop-down list is not available.
            var comboBox = container.ControlType == ControlType.ComboBox ? container.AsComboBox() : null;
            var expandCollapse = comboBox?.Patterns.ExpandCollapse.PatternOrDefault;
            var opened = comboBox is not null && !IsExpanded(expandCollapse);
            if (opened)
            {
                EnsureEnabledOrThrow(container, "list_items");
                comboBox!.Expand();
            }

            // The time to find the control in a large window does not count. select_item counts the same way.
            var started = Stopwatch.GetTimestamp();
            try
            {
                var items = new List<ListedItem>();
                string? truncatedReason = null;
                for (var waitedMs = 0;
                     opened && waitedMs < Math.Min(timeoutMs, ItemLoadWaitMs) && !EnumerateContainerItems(container, controlWalker).Any();
                     waitedMs += 100)
                {
                    await Task.Delay(100, cancellationToken).ConfigureAwait(false);
                }

                foreach (var item in EnumerateContainerItems(container, controlWalker))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (items.Count == maxItems)
                    {
                        truncatedReason = "maxItems";
                        break;
                    }

                    if (timeoutMs > 0 && Stopwatch.GetElapsedTime(started).TotalMilliseconds >= timeoutMs)
                    {
                        truncatedReason = "timeoutMs";
                        break;
                    }

                    RealizeVirtualItem(item);
                    items.Add(new ListedItem(items.Count, GetItemText(item, rawWalker), IsItemSelected(item)));
                }

                trace?.SetSummary($"items={items.Count} truncated={truncatedReason is not null}");
                return new ListItemsResponse(items, truncatedReason is not null, truncatedReason);
            }
            finally
            {
                if (opened && IsExpanded(expandCollapse))
                {
                    TryCollapse(expandCollapse!);
                }
            }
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

    /// <summary>Selects an item and closes the list, as a user does. Returns the text of the item.</summary>
    private static async Task<string> SelectComboBoxItemAsync(
        AutomationElement container,
        string? text,
        int? index,
        bool autoWait,
        int timeoutMs,
        ITreeWalker controlWalker,
        ITreeWalker rawWalker,
        CancellationToken cancellationToken)
    {
        var comboBox = container.AsComboBox();
        var expandCollapse = container.Patterns.ExpandCollapse.PatternOrDefault;
        try
        {
            comboBox.Expand();
            var started = Stopwatch.GetTimestamp();
            while (true)
            {
                var search = FindComboBoxItem(container, text, index, timeoutMs, started, controlWalker, rawWalker, cancellationToken);
                if (search.Item is { } item)
                {
                    RealizeVirtualItem(item);
                    var itemText = GetItemText(item, rawWalker);
                    try
                    {
                        item.Patterns.SelectionItem.Pattern.Select();
                    }
                    catch (COMException ex)
                    {
                        throw (InvalidOperationException)WrapUiaActionException(ex, "select_item", item);
                    }

                    return itemText;
                }

                if (!autoWait || search.TimedOut || Stopwatch.GetElapsedTime(started).TotalMilliseconds >= Math.Min(timeoutMs, ItemLoadWaitMs))
                {
                    throw CreateItemNotFoundException(text, index, search.Count, search.Texts, search.TimedOut);
                }

                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            // Also after an error, as a user who does not find the item closes the list.
            if (IsExpanded(expandCollapse))
            {
                TryCollapse(expandCollapse!);
            }
        }
    }

    private static (AutomationElement? Item, int Count, IReadOnlyList<string> Texts, bool TimedOut) FindComboBoxItem(
        AutomationElement container,
        string? text,
        int? index,
        int timeoutMs,
        long started,
        ITreeWalker controlWalker,
        ITreeWalker rawWalker,
        CancellationToken cancellationToken)
    {
        var texts = new List<string>();
        var exact = new List<AutomationElement>();
        var otherCase = new List<AutomationElement>();
        var count = 0;
        foreach (var item in EnumerateContainerItems(container, controlWalker))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (count == index)
            {
                return (item, count, texts, false);
            }

            if (timeoutMs > 0 && Stopwatch.GetElapsedTime(started).TotalMilliseconds >= timeoutMs)
            {
                // A search that did not read all the items cannot know that a match is the only one.
                return (null, count, texts, true);
            }

            count++;
            if (index is not null)
            {
                continue;
            }

            RealizeVirtualItem(item);
            var names = GetItemLabels(item);
            texts.Add(names[0]);
            if (names.Contains(text, StringComparer.Ordinal))
            {
                exact.Add(item);
            }
            else if (names.Contains(text, StringComparer.OrdinalIgnoreCase))
            {
                otherCase.Add(item);
            }
        }

        var matches = exact.Count > 0 ? exact : otherCase;
        if (matches.Count > 1)
        {
            throw CreateAmbiguousItemException(text!, matches.Count);
        }

        return (matches.FirstOrDefault(), count, texts, false);
    }

    /// <summary>
    /// Lists the items in the order of the provider. A virtualized list also gives the items that are not in view.
    /// </summary>
    private static IEnumerable<AutomationElement> EnumerateContainerItems(AutomationElement container, ITreeWalker controlWalker)
    {
        var provider = container.ControlType == ControlType.ComboBox || container.ControlType == ControlType.List
            ? TryGetItemContainerPattern(container)
            : null;
        if (provider is not null)
        {
            for (var item = provider.FindItemByProperty(null, property: null, value: null);
                 item is not null;
                 item = provider.FindItemByProperty(item, property: null, value: null))
            {
                yield return item;
            }

            yield break;
        }

        IReadOnlyList<AutomationElement> items;
        if (container.ControlType == ControlType.ComboBox)
        {
            items = container.AsComboBox().Items;
        }
        else
        {
            var all = EnumerateSelectableItems(container, controlWalker).ToArray();
            items = TryFilterItemsToSelectionContainer(container, all) ?? all;
        }

        foreach (var item in items)
        {
            yield return item;
        }
    }

    private static IItemContainerPattern? TryGetItemContainerPattern(AutomationElement container)
    {
        try
        {
            return container.Patterns.ItemContainer.PatternOrDefault;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void RealizeVirtualItem(AutomationElement item) =>
        item.Patterns.VirtualizedItem.PatternOrDefault?.Realize();

    private static string GetItemText(AutomationElement item, ITreeWalker rawWalker) =>
        GetItemText(item, GetItemTextParts(item, rawWalker));

    /// <summary>The name of an item with a template is often the name of its .NET type, so the text on the screen is first.</summary>
    private static string GetItemText(AutomationElement item, IReadOnlyList<string> parts)
    {
        var text = parts.Count > 0 ? string.Join(' ', parts) : GetName(item) ?? "";
        return text.Length <= MaxItemTextLength ? text : text[..MaxItemTextLength];
    }

    /// <summary>The texts that select_item accepts for an item. The first is the text of list_items.</summary>
    private static string[] GetItemLabels(AutomationElement item)
    {
        var parts = GetItemTextParts(item, item.Automation.TreeWalkerFactory.GetRawViewWalker());
        return [GetItemText(item, parts), parts.FirstOrDefault() ?? "", GetName(item) ?? ""];
    }

    private static string GetItemLabel(AutomationElement item) => GetItemLabels(item)[0];

    /// <summary>The child items of a tree item, and the page of a tab, are not text of the item.</summary>
    private static string[] GetItemTextParts(AutomationElement item, ITreeWalker rawWalker)
    {
        var maxParts = item.Properties.ControlType.ValueOrDefault == ControlType.TabItem ? 1 : 10;
        return GetTextElements(item, rawWalker)
            .Select(element => GetName(element))
            .OfType<string>()
            .Where(name => name.Length > 0)
            .Take(maxParts)
            .ToArray();
    }

    private static IEnumerable<AutomationElement> GetTextElements(AutomationElement parent, ITreeWalker rawWalker)
    {
        foreach (var child in GetChildren(parent, rawWalker))
        {
            var type = child.Properties.ControlType.ValueOrDefault;
            if (type == ControlType.TreeItem)
            {
                continue;
            }

            if (type == ControlType.Text)
            {
                yield return child;
            }

            foreach (var text in GetTextElements(child, rawWalker))
            {
                yield return text;
            }
        }
    }

    private static bool IsItemSelected(AutomationElement item)
    {
        try
        {
            return item.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault ?? false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Closes the list after a selection, as a click on an item does.</summary>
    private static void CloseDropDownList(AutomationElement container)
    {
        try
        {
            if (container.ControlType == ControlType.ComboBox &&
                container.Patterns.ExpandCollapse.PatternOrDefault is { } expandCollapse &&
                IsExpanded(expandCollapse))
            {
                TryCollapse(expandCollapse);
            }
        }
        catch (Exception)
        {
            // The selection can remove the control, for example when it closes a dialog.
        }
    }

    private static string[] GetItemNames(AutomationElement container, ITreeWalker controlWalker)
    {
        var all = EnumerateSelectableItems(container, controlWalker).ToArray();
        return (TryFilterItemsToSelectionContainer(container, all) ?? all).Select(GetItemLabel).ToArray();
    }

    private static InvalidOperationException CreateItemNotFoundException(string text, IReadOnlyList<string> texts, bool isPartial = false) =>
        CreateItemNotFoundException(text, index: null, isPartial ? null : texts.Count, texts, timedOut: false);

    internal static InvalidOperationException CreateItemNotFoundException(
        string? text,
        int? index,
        int? count,
        IReadOnlyList<string> texts,
        bool timedOut)
    {
        var target = index is null ? $"No item has the text \"{text}\"." : $"No item has the index {index}.";
        var scope = timedOut ? $"The search stopped at the timeout, after {count} items."
            : count is null ? "The search scrolled through the list, at most 50 pages."
            : $"Number of items: {count}.";

        // The error text has a limit of 512 characters.
        const int maxListLength = 350;
        var list = new System.Text.StringBuilder();
        var shown = 0;
        foreach (var item in texts.TakeWhile(item => list.Length + item.Length <= maxListLength))
        {
            list.Append(shown++ == 0 ? " Items: \"" : ", \"").Append(item).Append('"');
        }

        var rest = shown == 0 ? "" : shown < texts.Count ? $", and {texts.Count - shown} more." : ".";
        return new InvalidOperationException($"item_not_found: {target} {scope}{list}{rest}");
    }

    private static InvalidOperationException CreateAmbiguousItemException(string text, int matches) =>
        new($"ambiguous_item: {matches} items have the text \"{text}\". Use index. list_items shows the index of each item.");
}
