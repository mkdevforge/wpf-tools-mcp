using System.Text.Json.Nodes;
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
        if (await ReadText("MenuStatus") != "open")
        {
            var bounds = (await Call<PointerResponse>("hover", new() { ["locator"] = Id("FileMenu"), ["dwellMs"] = 0 }));
            Assert.Fail($"The menu did not open at {bounds.XScreen}, {bounds.YScreen}.");
        }

        var windows = await Call<ListWindowsResponse>("list_windows");
        var screenshot = await Call<TakeScreenshotResponse>("take_screenshot");
        Assert.Multiple(() =>
        {
            Assert.That(windows.Windows.Count(window => window.IsPopup == true), Is.EqualTo(1));
            Assert.That(screenshot.PopupsCaptured, Is.True);
        });

        _ = await Call<JsonObject>("send_keys", new() { ["sequence"] = new[] { new { key = "ArrowDown" } } });
        Assert.That(await ReadText("MenuStatus"), Is.EqualTo("open"));
        _ = await Call<JsonObject>("send_keys", new() { ["sequence"] = new[] { new { key = "Escape" } } });
        Assert.That(await ReadText("MenuStatus"), Is.EqualTo("closed"));
    }

    [Test]
    public async Task Selecting_an_item_closes_the_drop_down_list()
    {
        _ = await Call<JsonObject>("select_item", new() { ["locator"] = Id("Combo"), ["text"] = "Two" });
        Assert.That(await ReadText("ComboStatus"), Is.EqualTo("Two open=False"));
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
        var pid = (await Call<JsonObject>("list_sessions"))["sessions"]!.AsArray()[0]!["pid"]!.GetValue<int>();
        var session = await diagnostics.CallToolAsync<AttachToAppResponse>("attach_to_app", new Dictionary<string, object?> { ["pid"] = pid });
        foreach (var backend in new[] { "Auto", "Uia" })
        {
            var found = await diagnostics.CallToolAsync<FindElementsResponse>(
                "find_elements",
                new Dictionary<string, object?> { ["sessionId"] = session.SessionId, ["interactiveOnly"] = true, ["backend"] = backend });
            Assert.That(found.Matches.Select(match => match.AutomationId), Does.Contain("HoverTarget"), backend);
        }
    }

    private static object Id(string automationId) => new { automationId };

    private async Task<string?> ReadText(string automationId)
    {
        var response = await Call<JsonObject>("get_computed_properties", new() { ["locator"] = Id(automationId), ["propertyNames"] = new[] { "Text" } });
        return response["properties"]!.AsArray()[0]!["value"]!.ToString();
    }

    private async Task<T> Call<T>(string tool, Dictionary<string, object?>? arguments = null)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var result = await _mcp.CallToolAsync<T>(tool, new Dictionary<string, object?>(arguments ?? []) { ["sessionId"] = _sessionId });
        TestContext.Out.WriteLine($"{tool}: {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms");
        return result;
    }
}
