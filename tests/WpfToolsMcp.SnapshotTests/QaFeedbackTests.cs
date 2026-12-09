using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using WpfToolsMcp.Agent;
using WpfToolsMcp.Contracts;
using WpfToolsMcp.McpServer;
using WpfToolsMcp.McpServer.Tools;

namespace WpfToolsMcp.SnapshotTests;

/// <summary>Problems that agents reported from real QA runs.</summary>
[TestFixture]
[Category("Wpf")]
[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class QaFeedbackTests
{
    [Test]
    public void Old_artifacts_go_and_new_ones_stay()
    {
        var directory = Directory.CreateTempSubdirectory("wpf-tools-artifacts").FullName;
        try
        {
            var old = Path.Combine(directory, "sequence", "old.png");
            var recent = Path.Combine(directory, "new.png");
            Directory.CreateDirectory(Path.GetDirectoryName(old)!);
            File.WriteAllText(old, "");
            File.WriteAllText(recent, "");
            var locked = Path.Combine(directory, "locked.png");
            File.WriteAllText(locked, "");
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-15));
            File.SetLastWriteTimeUtc(locked, DateTime.UtcNow.AddDays(-15));
            Directory.SetCreationTimeUtc(Path.GetDirectoryName(old)!, DateTime.UtcNow.AddDays(-15));

            using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                OldArtifacts.Delete(directory, 14, NullLogger.Instance, CancellationToken.None);
            }

            Assert.That(Directory.Exists(Path.GetDirectoryName(old)), Is.False);
            Assert.That(File.Exists(locked), Is.True);
            Assert.That(File.Exists(recent), Is.True);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public void A_screenshot_without_a_readable_file_says_that_the_picture_is_missing()
    {
        var content = ScreenshotImageFilter.CreateContent(Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.png"));
        Assert.That(((ModelContextProtocol.Protocol.TextContentBlock)content.Single()).Text, Does.Contain("does not contain the picture"));
    }

    [Test]
    public void A_scaled_picture_comes_with_its_scale()
    {
        var large = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.png");
        var small = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.png");
        try
        {
            using (var bitmap = new System.Drawing.Bitmap(1920, 1080))
            {
                bitmap.Save(large, System.Drawing.Imaging.ImageFormat.Png);
            }

            using (var bitmap = new System.Drawing.Bitmap(300, 200))
            {
                bitmap.Save(small, System.Drawing.Imaging.ImageFormat.Png);
            }

            var scaled = ScreenshotImageFilter.CreateContent(large);
            var unscaled = ScreenshotImageFilter.CreateContent(small);

            Assert.Multiple(() =>
            {
                Assert.That(
                    ((ModelContextProtocol.Protocol.TextContentBlock)scaled[0]).Text,
                    Is.EqualTo("The picture is 1280x720 pixels, scaled down from the 1920x1080 screenshot. Multiply a point in the picture by 1.5 to get the point in the screenshot."));
                Assert.That(scaled[1], Is.InstanceOf<ModelContextProtocol.Protocol.ImageContentBlock>());
                Assert.That(unscaled.Single(), Is.InstanceOf<ModelContextProtocol.Protocol.ImageContentBlock>());
            });
        }
        finally
        {
            File.Delete(large);
            File.Delete(small);
        }
    }

    [Test]
    public void A_result_has_the_duration_of_the_call_and_its_schema_allows_it()
    {
        var result = new ModelContextProtocol.Protocol.CallToolResult
        {
            Content = [new ModelContextProtocol.Protocol.TextContentBlock { Text = "{\"a\":1}" }],
            StructuredContent = System.Text.Json.JsonDocument.Parse("{\"a\":1}").RootElement
        };
        var error = new ModelContextProtocol.Protocol.CallToolResult
        {
            IsError = true,
            Content = [new ModelContextProtocol.Protocol.TextContentBlock { Text = "element_not_found: Locator did not match any element." }],
            StructuredContent = System.Text.Json.JsonDocument.Parse("{\"error\":{}}").RootElement
        };
        var tool = new ModelContextProtocol.Protocol.Tool
        {
            Name = "t",
            OutputSchema = System.Text.Json.JsonDocument.Parse(
                "{\"type\":\"object\",\"oneOf\":[{\"type\":\"object\",\"properties\":{\"a\":{},\"error\":{\"type\":\"string\"}}},{\"type\":\"object\",\"required\":[\"error\"],\"properties\":{\"error\":{\"type\":\"object\"}}}]}").RootElement
        };

        ToolDurationFilter.AddDuration(result, 42);
        ToolDurationFilter.AddDuration(error, 42);
        ToolDurationFilter.AddToSchema(tool);
        var schema = System.Text.Json.Nodes.JsonNode.Parse(tool.OutputSchema!.Value.GetRawText())!;
        Assert.Multiple(() =>
        {
            Assert.That(result.StructuredContent!.Value.GetProperty("callDurationMs").GetInt64(), Is.EqualTo(42));
            Assert.That(((ModelContextProtocol.Protocol.TextContentBlock)result.Content[0]).Text, Is.EqualTo("{\"a\":1,\"callDurationMs\":42}"));
            Assert.That(error.StructuredContent!.Value.GetProperty("callDurationMs").GetInt64(), Is.EqualTo(42));
            Assert.That(((ModelContextProtocol.Protocol.TextContentBlock)error.Content[0]).Text, Is.EqualTo("element_not_found: Locator did not match any element. (callDurationMs: 42)"));
            Assert.That(schema["oneOf"]![0]!["properties"]!["callDurationMs"], Is.Not.Null);
            Assert.That(schema["oneOf"]![1]!["properties"]!["callDurationMs"], Is.Null);
        });
    }

    [Test]
    public void Ambiguity_choices_give_the_common_start_of_the_xpaths_once()
    {
        const string start = "/Window/Border/AdornerDecorator/ContentPresenter/Grid/DockPanel/ContentControl/Grid/ItemsControl/ContentPresenter";
        var six = Enumerable.Range(1, 6)
            .Select(i => ($"Path (\"Marker\") {(i == 6 ? "not visible" : "visible")}", (string?)$"{start}[{i}]/Canvas/Path"))
            .ToArray();
        var text = AmbiguityChoicesText.Format(six, 6);

        // Without a common start, the XPaths do not fit, but all choices do.
        var different = Enumerable.Range(1, 6)
            .Select(i => ("Path", (string?)$"/Window/{new string((char)('A' + i), 200)}/Path"))
            .ToArray();
        var many = Enumerable.Range(1, 12).Select(i => ($"Button {i}", (string?)null)).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.StartWith("(XPaths start with /Window/Border/AdornerDecorator/ContentPresenter/Grid/DockPanel/ContentControl/Grid/ItemsControl) "));
            Assert.That(text, Does.Contain("[0] Path (\"Marker\") visible .../ContentPresenter[1]/Canvas/Path"));
            Assert.That(text, Does.EndWith("[5] Path (\"Marker\") not visible .../ContentPresenter[6]/Canvas/Path"));
            Assert.That(text, Has.Length.LessThanOrEqualTo(AmbiguityChoicesText.MaxLength));
            Assert.That(AmbiguityChoicesText.Format(different, 6), Is.EqualTo("[0] Path, [1] Path, [2] Path, [3] Path, [4] Path, [5] Path"));
            Assert.That(AmbiguityChoicesText.Format(many, 12), Does.StartWith("[0] Button 1, ").And.EndWith("[9] Button 10, and 2 more"));
        });
    }

    [Test]
    public void A_uia_outline_gives_the_control_type_after_a_class_name()
    {
        var tree = new GetUiaTreeResponse(
            new UiaTreeNode("Window", null, "Main", "MainWindow", "uia:/Window", 2,
            [
                new UiaTreeNode("Pane", "Marker", null, "MarkerPresenter", "uia:/Window/MarkerPresenter", 0, []),
                new UiaTreeNode("Button", "Save", "Save all", null, "uia:/Window/Button", 0, [])
            ]),
            3, 3, false);

        Assert.That(
            TreeOutline.ToOutline(tree).Outline,
            Is.EqualTo("uia:/Window \"Main\"\n  MarkerPresenter type=Pane id=Marker\n  Button id=Save \"Save all\"\n"));
    }

    [Test]
    public void An_outline_has_one_line_per_element_and_reports_a_cut()
    {
        static TreeNode Node(string xpath, string? id, string? name, params TreeNode[] children) =>
            new("X", id, name, xpath, children.Length, children);

        var small = TreeOutline.ToOutline(new GetVisualTreeResponse(
            InspectionBackend.Wpf,
            Node("/Window/Grid", null, null, Node("/Window/Grid/Button[2]", "Save", "Save all")),
            2, 2, false));
        var large = TreeOutline.ToOutline(new GetVisualTreeResponse(
            InspectionBackend.Wpf,
            Node("/Window", null, null, Enumerable.Range(1, 5_000).Select(i => Node($"/Window/Button[{i}]", null, null)).ToArray()),
            5_001, 5_001, false));

        Assert.That(small.Outline, Is.EqualTo("/Window/Grid\n  Button[2] id=Save \"Save all\"\n"));
        Assert.That(small.Root.Children, Is.Empty);
        Assert.That(small.Truncated, Is.False);
        Assert.That(large.Outline, Has.Length.LessThanOrEqualTo(TreeOutline.MaxChars));
        Assert.That(large.Truncated, Is.True);
        Assert.That(large.TruncatedReason, Is.EqualTo("maxOutlineChars"));
    }

    [Test]
    public void The_wpf_tree_explains_ambiguous_and_ui_automation_xpaths()
    {
        var panel = new StackPanel { Children = { new TextBlock { Text = "First" }, new TextBlock { Text = "Second" } } };
        WithWindow(panel, (ownerId, handle) =>
        {
            var path = FindPath(ownerId, handle, "Second");
            Assert.That(path, Does.EndWith("/TextBlock[2]"));

            var ambiguous = Assert.Catch(() => Resolve(ownerId, handle, new ElementLocator(XPath: path[..^3])));
            var uia = Assert.Catch(() => Resolve(ownerId, handle, new ElementLocator(XPath: "uia:/Window/TextBlock")));

            Assert.That(ambiguous!.Message, Does.Contain($"{path} (\"Second\")").And.Contain("(\"First\")"));
            Assert.That(uia!.Message, Does.Contain("get_uia_tree"));
        });
    }

    [Test]
    public void The_summary_of_a_data_context_lists_all_properties()
    {
        var target = new TextBlock { DataContext = new Model() };
        AutomationProperties.SetAutomationId(target, "Target");
        WithWindow(target, (ownerId, handle) =>
        {
            var data = WpfVisualTreeInspector.GetDataContext(
                ownerId,
                new GetDataContextRequest(handle, new ElementLocator(AutomationId: "Target")),
                CancellationToken.None).Data!;

            Assert.That(data["Title"]!.GetValue<string>(), Is.EqualTo("Pumps"));
            Assert.That(data["Items"]!.GetValue<string>(), Does.EndWith("(2 items)"));
            Assert.That(data["Child"]!.GetValue<string>(), Does.EndWith("Child"));
        });
    }

    [Test]
    public void A_watched_collection_reports_its_items()
    {
        var target = new TextBlock { DataContext = new Model() };
        AutomationProperties.SetAutomationId(target, "Target");
        WithWindow(target, (ownerId, handle) =>
        {
            var started = WpfVisualTreeInspector.StartObserveState(
                ownerId,
                new ObserveStateStartRequest(handle, new ElementLocator(AutomationId: "Target"), DataContextPaths: ["Items", "Items.Count", "Items[1]"]),
                CancellationToken.None);

            var values = started.InitialEvents.ToDictionary(item => item.Path, item => item.NewValue.Value?.ToJsonString());
            Assert.That(values["Items"], Is.EqualTo("""{"count":2,"firstItems":["P1","P2"]}"""));
            Assert.That(values["Items.Count"], Is.EqualTo("2"));
            Assert.That(values["Items[1]"], Is.EqualTo("\"P2\""));
        });
    }

    private static string FindPath(string ownerId, long handle, string text) =>
        WpfVisualTreeInspector.FindElements(
            ownerId,
            new FindElementsWpfRequest(handle, Query: new FindElementsQuery(NameEquals: text)),
            CancellationToken.None).Matches.Single().XPath!;

    private static ElementRef Resolve(string ownerId, long handle, ElementLocator locator) =>
        WpfVisualTreeInspector.ResolveElement(ownerId, new ResolveWpfElementRequest(handle, locator), CancellationToken.None);

    private static void WithWindow(UIElement content, Action<string, long> test)
    {
        var ownerId = $"qa-feedback-{Guid.NewGuid():N}";
        var window = new Window { Width = 300, Height = 200, ShowActivated = false, ShowInTaskbar = false, Content = content };
        try
        {
            window.Show();
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            test(ownerId, new WindowInteropHelper(window).Handle.ToInt64());
        }
        finally
        {
            WpfVisualTreeInspector.ReleaseOwnerResources(ownerId);
            window.Close();
        }
    }

    public sealed class Model
    {
        public string Title { get; } = "Pumps";

        public ObservableCollection<string> Items { get; } = ["P1", "P2"];

        public Child Child { get; } = new();
    }

    public sealed class Child;
}
