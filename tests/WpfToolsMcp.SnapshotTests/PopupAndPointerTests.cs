using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using WpfToolsMcp.Contracts;

namespace WpfToolsMcp.SnapshotTests;

[TestFixture]
[NonParallelizable]
[Apartment(ApartmentState.STA)]
public sealed class PopupAndPointerTests
{
    private McpTestContext _mcp = null!;
    private string _sessionId = "";

    [OneTimeSetUp]
    public async Task StartServer() => _mcp = await McpTestContext.StartAsync(McpServerPaths.FindMcpServerExecutable(), toolProfile: "core");

    [OneTimeTearDown]
    public async Task StopServer() => await _mcp.DisposeAsync();

    [SetUp]
    public async Task Launch() =>
        _sessionId = (await _mcp.CallToolAsync<LaunchAppResponse>("launch_app", new Dictionary<string, object?> { ["exePath"] = TestAppPaths.FindPopupProbeTestAppExecutable() })).SessionId;

    [TearDown]
    public async Task Close() => _ = await Call<JsonObject>("close_session", new() { ["force"] = true });

    [Test]
    public async Task Hover_opens_the_tooltip_without_a_click()
    {
        var hover = await Call<PointerResponse>("hover", new() { ["locator"] = Id("HoverTarget"), ["dwellMs"] = 1500 });
        var screenshot = await Call<TakeScreenshotResponse>("take_screenshot");
        var status = await ReadText("HoverStatus");
        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo("inside clicks=0"));
            Assert.That(hover.Popups, Has.Count.EqualTo(1));
            Assert.That(hover.Popups![0].Text, Is.EqualTo("The tooltip"));
            Assert.That(hover.Effects!.MouseInput, Is.True);
            Assert.That(screenshot.Popups, Has.Count.EqualTo(1));
            Assert.That(screenshot.PopupsCaptured, Is.True);
        });

        // Move to a point outside the element, in client coordinates.
        _ = await Call<PointerResponse>("hover", new() { ["x"] = 200, ["y"] = 300, ["coordSpace"] = "Client", ["dwellMs"] = 200 });
        Assert.That(await ReadText("HoverStatus"), Is.EqualTo("outside clicks=0"));
    }

    [Test]
    public async Task An_open_menu_is_visible_and_takes_keys()
    {
        _ = await Call<ClickElementResponse>("click_element", new() { ["locator"] = Id("FileMenu") });
        await WaitForText("MenuStatus", "open");

        var windows = await Call<ListWindowsResponse>("list_windows");
        var screenshot = await Call<TakeScreenshotResponse>("take_screenshot");
        Assert.Multiple(() =>
        {
            Assert.That(windows.Windows.Count(window => window.IsPopup == true), Is.EqualTo(1));
            Assert.That(screenshot.PopupsCaptured, Is.True);
        });

        _ = await Call<JsonObject>("send_keys", new() { ["sequence"] = new[] { new { key = "ArrowDown" } } });
        await WaitForText("MenuStatus", "open");
        _ = await Call<JsonObject>("send_keys", new() { ["sequence"] = new[] { new { key = "Escape" } } });
        await WaitForText("MenuStatus", "closed");
    }

    [Test]
    public async Task Selecting_an_item_closes_the_drop_down_list()
    {
        _ = await Call<JsonObject>("select_item", new() { ["locator"] = Id("Combo"), ["text"] = "Two" });
        await WaitForText("ComboStatus", "Two open=False");
    }

    [Test]
    public async Task Selecting_an_item_also_closes_a_list_that_was_open()
    {
        _ = await Call<JsonObject>("send_keys", new() { ["locator"] = Id("Combo"), ["sequence"] = new[] { new { key = "F4" } } });
        await WaitForText("ComboStatus", " open=True");
        var selected = await Call<SelectItemResponse>("select_item", new() { ["locator"] = Id("Combo"), ["text"] = "three" });
        Assert.That(selected.SelectedText, Is.EqualTo("Three"));
        await WaitForText("ComboStatus", "Three open=False");
    }

    [Test]
    public async Task A_missing_item_is_an_error_with_the_list_of_items()
    {
        _ = await Call<JsonObject>("select_item", new() { ["locator"] = Id("Combo"), ["index"] = 0 });
        var text = await CallError("select_item", new() { ["locator"] = Id("Combo"), ["text"] = "Four" });
        var index = await CallError("select_item", new() { ["locator"] = Id("Combo"), ["index"] = 3 });
        Assert.Multiple(() =>
        {
            Assert.That(text, Is.EqualTo("item_not_found: No item has the text \"Four\". Number of items: 3. Items: \"One\", \"Two\", \"Three\"."));
            Assert.That(index, Is.EqualTo("item_not_found: No item has the index 3. Number of items: 3."));
        });
        await WaitForText("ComboStatus", "One open=False");

        // A user who does not find the item closes the list.
        _ = await Call<JsonObject>("send_keys", new() { ["locator"] = Id("Combo"), ["sequence"] = new[] { new { key = "F4" } } });
        await WaitForText("ComboStatus", "One open=True");
        _ = await CallError("select_item", new() { ["locator"] = Id("Combo"), ["text"] = "Four" });
        await WaitForText("ComboStatus", "One open=False");

        var items = await Call<ListItemsResponse>("list_items", new() { ["locator"] = Id("Combo") });
        Assert.That(items.Items, Is.EqualTo(new ListedItem[] { new(0, "One", true), new(1, "Two", false), new(2, "Three", false) }));
        await WaitForText("ComboStatus", "One open=False");
    }

    [Test]
    public async Task Items_with_a_template_have_the_text_on_the_screen()
    {
        _ = await Call<SelectItemResponse>("select_item", new() { ["locator"] = Id("Orders"), ["text"] = "Second order" });
        var items = await Call<ListItemsResponse>("list_items", new() { ["locator"] = Id("Orders") });
        Assert.That(items.Items, Is.EqualTo(new ListedItem[] { new(0, "First order", false), new(1, "Second order", true) }));
        Assert.That(await CallError("select_item", new() { ["locator"] = Id("Orders"), ["text"] = "Third" }), Does.StartWith("item_not_found:").And.Contain("\"Second order\""));
    }

    [Test]
    public async Task The_mouse_does_not_go_to_a_clipped_element()
    {
        Assert.That(await CallError("hover", new() { ["locator"] = Id("ClippedButton") }), Does.StartWith("element_offscreen"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Escape_closes_a_menu_that_the_application_opened(bool otherControlHasFocus)
    {
        if (otherControlHasFocus)
        {
            _ = await Call<JsonObject>("send_keys", new() { ["locator"] = Id("HoverTarget"), ["sequence"] = new[] { new { key = "Tab" } } });
        }

        var click = await Call<ClickElementResponse>("click_element", new() { ["locator"] = Id("ContextButton") });
        Assert.That(click.Effects!.Semantic, Is.True);
        await WaitForText("ContextStatus", "open");
        _ = await Call<JsonObject>("send_keys", new() { ["sequence"] = new[] { new { key = "Escape" } } });
        await WaitForText("ContextStatus", "closed");
    }

    [TestCase("single", false)]
    [TestCase("double", true)]
    public async Task A_locator_finds_an_item_of_an_open_menu(string clickType, bool mouse)
    {
        _ = await Call<ClickElementResponse>("click_element", new() { ["locator"] = Id("ContextButton") });
        var click = await Call<ClickElementResponse>("click_element", new() { ["locator"] = Id("ContextItem"), ["clickType"] = clickType });
        Assert.That(click.Effects!.MouseInput, Is.EqualTo(mouse));
        await WaitForText("ContextStatus", "clicked");
    }

    [Test]
    public async Task The_mouse_goes_to_a_point_that_belongs_to_the_element()
    {
        _ = await Call<PointerResponse>("hover", new() { ["locator"] = Id("Corner") });
        await WaitForText("ShapeStatus", "corner");

        var hover = await CallError("hover", new() { ["locator"] = Id("CoveredButton") });
        var click = await CallError("click_element", new() { ["locator"] = Id("CoveredButton"), ["clickType"] = "right" });
        Assert.Multiple(() =>
        {
            Assert.That(hover, Does.StartWith("mouse_target_occluded:").And.Contain("Border (\"Cover\")"));
            Assert.That(click, Does.StartWith("mouse_target_occluded:").And.Contain("Border (\"Cover\")"));
        });
    }

    [Test]
    public async Task A_hidden_element_with_the_same_id_does_not_make_a_locator_ambiguous()
    {
        var wait = await Call<WaitForResponse>("wait_for", new()
        {
            ["locator"] = Id("Twin"),
            ["condition"] = new { kind = "NameContains", expected = new { kind = "String", stringValue = "Visible" } }
        });
        var resolved = await Call<ResolveElementResponse>("resolve_element", new() { ["locator"] = Id("Twin") });
        var properties = await Call<GetElementPropertiesResponse>("get_element_properties", new() { ["locator"] = Id("Twin") });
        var computed = await Call<GetComputedPropertiesResponse>("get_computed_properties", new() { ["elementId"] = resolved.Element.ElementId, ["propertyNames"] = new[] { "Text" } });
        Assert.Multiple(() =>
        {
            Assert.That(wait.Succeeded, Is.True);
            Assert.That(properties.Element.Name, Is.EqualTo("Visible"));
            // The index counts the hidden element too, so all tools give the same XPath.
            Assert.That(resolved.Element.XPath, Does.EndWith("/TextBlock[2]"));
            Assert.That(computed.Element.XPath, Is.EqualTo(resolved.Element.XPath));
        });
    }

    [Test]
    public async Task Properties_of_a_hidden_element_give_a_clear_error()
    {
        var error = await CallError("get_element_properties", new() { ["locator"] = Id("HiddenButton") });
        Assert.That(error, Does.StartWith("uia_element_unavailable: The locator matches the WPF element Button \"HiddenButton\""));
    }

    [Test]
    public async Task An_unknown_argument_is_an_error()
    {
        var error = await CallError("get_element_properties", new() { ["locator"] = Id("Combo"), ["backend"] = "Wpf" });
        Assert.That(error, Does.StartWith("invalid_request:").And.Contain("get_element_properties has no argument 'backend'"));
    }

    [Test]
    public async Task Wheel_and_drag_work_at_a_point()
    {
        var wheel = await Call<PointerResponse>("mouse_wheel", new() { ["locator"] = Id("MouseArea"), ["notches"] = -3 });
        Assert.That(await ReadText("AreaStatus"), Is.EqualTo("wheel=-3"));

        var drag = await Call<DragResponse>("drag", new()
        {
            ["fromX"] = wheel.XScreen - 40,
            ["fromY"] = wheel.YScreen - 20,
            ["toX"] = wheel.XScreen + 40,
            ["toY"] = wheel.YScreen + 20
        });
        Assert.Multiple(() =>
        {
            Assert.That(drag.FromX, Is.EqualTo(wheel.XScreen - 40));
            Assert.That(drag.ToY, Is.EqualTo(wheel.YScreen + 20));
        });
        Assert.That(await ReadText("AreaStatus"), Does.StartWith("drag=").And.Not.EqualTo("drag=0,0"));
    }

    [Test]
    public async Task Find_elements_matches_base_types_and_lists_interactive_elements()
    {
        var buttons = await Call<FindElementsResponse>("find_elements", new() { ["query"] = new { type = "Button", automationId = "HoverTarget" } });
        var interactive = await Call<FindElementsResponse>("find_elements", new() { ["interactiveOnly"] = true });
        Assert.Multiple(() =>
        {
            Assert.That(buttons.Matches.Select(match => match.Type), Is.EqualTo(new[] { "DerivedButton" }));
            Assert.That(interactive.Matches.Select(match => match.AutomationId), Is.SupersetOf(new[] { "HoverTarget", "Combo", "MouseArea" }));
        });
    }

    [Test]
    public async Task The_diagnostics_profile_also_lists_interactive_elements_without_a_query()
    {
        await using var diagnostics = await McpTestContext.StartAsync(McpServerPaths.FindMcpServerExecutable(), toolProfile: "diagnostics");
        var pid = (await _mcp.CallToolAsync<JsonObject>("list_sessions", new Dictionary<string, object?>()))["sessions"]!.AsArray()[0]!["pid"]!.GetValue<int>();
        var session = await diagnostics.CallToolAsync<AttachToAppResponse>("attach_to_app", new Dictionary<string, object?> { ["pid"] = pid });
        foreach (var backend in new[] { "Auto", "Uia" })
        {
            var found = await diagnostics.CallToolAsync<FindElementsResponse>(
                "find_elements",
                new Dictionary<string, object?> { ["sessionId"] = session.SessionId, ["interactiveOnly"] = true, ["backend"] = backend });
            Assert.That(found.Matches.Select(match => match.AutomationId), Does.Contain("HoverTarget"), backend);
        }
    }

    [Test]
    public async Task An_overlay_that_does_not_take_the_mouse_does_not_cover_an_element()
    {
        // The agent finds the point. UI Automation alone sees the overlay at the point.
        Assert.That(await ReadText("OverlayStatus"), Is.EqualTo("outside"));
        var properties = await Call<GetElementPropertiesResponse>("get_element_properties", new() { ["locator"] = Id("UnderOverlay") });
        var resolved = await Call<ResolveElementResponse>("resolve_element", new() { ["locator"] = new { xpath = properties.Element.XPath } });
        Assert.That(resolved.BackendUsed, Is.EqualTo(InspectionBackend.Uia));

        _ = await Call<PointerResponse>("hover", new() { ["elementId"] = resolved.Element.ElementId });
        await WaitForText("OverlayStatus", "inside");
    }

    [Test]
    public async Task The_index_counts_the_matches_in_the_order_of_find_elements()
    {
        var found = await Call<FindElementsResponse>("find_elements", new() { ["query"] = new { automationId = "Pair" }, ["returnFields"] = "Standard" });
        var second = await Call<ResolveElementResponse>("resolve_element", new() { ["locator"] = new { automationId = "Pair", index = 1 } });
        var ambiguous = await CallError("hover", new() { ["locator"] = Id("Pair") });
        Assert.Multiple(() =>
        {
            Assert.That(found.Matches, Has.Count.EqualTo(2));
            Assert.That(found.Matches[1].Bounds!.Y, Is.LessThan(found.Matches[0].Bounds!.Y), "The first in the tree is lower on the screen.");
            Assert.That(second.Element.XPath, Is.EqualTo(found.Matches[1].XPath));
            Assert.That(ambiguous, Does.Contain($"[0] TextBlock (\"Pair\") {found.Matches[0].XPath}"));
            Assert.That(ambiguous, Does.Contain($"[1] TextBlock (\"Pair\") {found.Matches[1].XPath}"));
        });
    }

    [Test]
    public async Task Find_elements_also_lists_the_items_of_an_open_menu()
    {
        _ = await Call<ClickElementResponse>("click_element", new() { ["locator"] = Id("ContextButton") });
        await WaitForText("ContextStatus", "open");

        // The text of the menu item matches too.
        var found = await Call<FindElementsResponse>("find_elements", new() { ["query"] = new { nameContains = "Context item" } });
        var item = found.PopupMatches?.SelectMany(popup => popup.Matches).FirstOrDefault(match => match.AutomationId == "ContextItem");
        Assert.Multiple(() =>
        {
            Assert.That(found.BackendUsed, Is.EqualTo(InspectionBackend.Wpf));
            Assert.That(found.Matches, Is.Empty);
            Assert.That(found.PopupMatches, Has.Count.EqualTo(1));
            Assert.That(item?.XPath, Does.StartWith("uia:/Window/"));
        });

        _ = await Call<ClickElementResponse>("click_element", new() { ["elementId"] = item!.ElementId });
        await WaitForText("ContextStatus", "clicked");
    }

    [Test]
    public async Task Wait_for_hidden_succeeds_when_no_matching_element_is_visible()
    {
        var collapsed = await Call<WaitForResponse>("wait_for", new() { ["locator"] = Id("HiddenButton"), ["condition"] = new { kind = "Hidden" } });
        var missing = await Call<WaitForResponse>("wait_for", new() { ["locator"] = Id("NoSuchElement"), ["condition"] = new { kind = "Hidden" } });
        var visible = await Call<WaitForResponse>("wait_for", new() { ["locator"] = Id("HoverTarget"), ["condition"] = new { kind = "Hidden" }, ["timeoutMs"] = 300 });

        _ = await Call<ClickElementResponse>("click_element", new() { ["locator"] = Id("ContextButton") });
        await WaitForText("ContextStatus", "open");
        var open = await Call<WaitForResponse>("wait_for", new() { ["locator"] = Id("ContextItem"), ["condition"] = new { kind = "Hidden" }, ["timeoutMs"] = 300 });
        _ = await Call<JsonObject>("send_keys", new() { ["sequence"] = new[] { new { key = "Escape" } } });
        var closed = await Call<WaitForResponse>("wait_for", new() { ["locator"] = Id("ContextItem"), ["condition"] = new { kind = "Hidden" }, ["timeoutMs"] = 3000 });
        Assert.Multiple(() =>
        {
            Assert.That(collapsed.Succeeded, Is.True);
            Assert.That(missing.Succeeded, Is.True);
            Assert.That(visible.Succeeded, Is.False);
            Assert.That(visible.FailureReason, Is.EqualTo("visible"));
            Assert.That(visible.LastObservation?.AutomationId, Is.EqualTo("HoverTarget"));
            Assert.That(open.Succeeded, Is.False);
            Assert.That(closed.Succeeded, Is.True);
        });
    }

    private static object Id(string automationId) => new { automationId };

    /// <summary>A popup closes with an animation.</summary>
    private async Task WaitForText(string automationId, string expected)
    {
        string? text = null;
        for (var attempt = 0; attempt < 20 && text != expected; attempt++)
        {
            await Task.Delay(attempt == 0 ? 0 : 100);
            text = await ReadText(automationId);
        }

        Assert.That(text, Is.EqualTo(expected), automationId);
    }

    private async Task<string?> ReadText(string automationId)
    {
        var response = await Call<JsonObject>("get_computed_properties", new() { ["locator"] = Id(automationId), ["propertyNames"] = new[] { "Text" } });
        return response["properties"]!.AsArray()[0]!["value"]!.ToString();
    }

    private async Task<string> CallError(string tool, Dictionary<string, object?> arguments)
    {
        var result = await _mcp.CallToolResultAsync(tool, new Dictionary<string, object?>(arguments) { ["sessionId"] = _sessionId });
        Assert.That(result.IsError, Is.True, $"{tool} must fail.");
        return result.Content.OfType<TextContentBlock>().Single().Text;
    }

    private async Task<T> Call<T>(string tool, Dictionary<string, object?>? arguments = null)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var result = await _mcp.CallToolAsync<T>(tool, new Dictionary<string, object?>(arguments ?? []) { ["sessionId"] = _sessionId });
        TestContext.Out.WriteLine($"{tool}: {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms");
        return result;
    }
}
