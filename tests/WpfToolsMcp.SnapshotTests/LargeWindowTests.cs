using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using WpfToolsMcp.Agent;
using WpfToolsMcp.Contracts;

namespace WpfToolsMcp.SnapshotTests;

[TestFixture]
[Category("Wpf")]
[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class LargeWindowTests
{
    private const int Groups = 1_000;
    private const int ElementsPerGroup = 100;
    private readonly string _ownerId = $"large-window-{Guid.NewGuid():N}";
    private Window _window = null!;
    private long _windowHandle;

    [OneTimeSetUp]
    public void OpenWindow()
    {
        var root = new StackPanel();
        for (var group = 0; group < Groups; group++)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            for (var i = 0; i < ElementsPerGroup; i++)
            {
                panel.Children.Add(new Border { Width = 2, Height = 2 });
            }

            root.Children.Add(panel);
        }

        var last = new TextBlock { Text = "Last" };
        AutomationProperties.SetAutomationId(last, "LastElement");
        root.Children.Add(last);
        _window = new Window
        {
            Title = "Large window",
            Width = 300,
            Height = 180,
            ShowActivated = false,
            ShowInTaskbar = false,
            Content = root
        };
        _window.Show();
        _window.UpdateLayout();
        _window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
        _windowHandle = new WindowInteropHelper(_window).Handle.ToInt64();
    }

    [OneTimeTearDown]
    public void CloseWindow()
    {
        WpfVisualTreeInspector.ReleaseOwnerResources(_ownerId);
        _window.Close();
    }

    [Test]
    public void A_locator_finds_the_last_of_100_000_elements()
    {
        var element = Measure(() => WpfVisualTreeInspector.ResolveElement(
            _ownerId,
            new ResolveWpfElementRequest(_windowHandle, new ElementLocator(AutomationId: "LastElement")),
            CancellationToken.None));

        Assert.That(element.AutomationId, Is.EqualTo("LastElement"));
        Assert.That(element.XPath, Does.EndWith("/StackPanel/TextBlock"));
    }

    [Test]
    public void An_observation_starts_on_the_last_of_100_000_elements()
    {
        var observation = Measure(() => WpfVisualTreeInspector.StartObserveState(
            _ownerId,
            new ObserveStateStartRequest(
                _windowHandle,
                new ElementLocator(AutomationId: "LastElement"),
                DependencyProperties: ["Text"]),
            CancellationToken.None));

        Assert.That(observation.Element.AutomationId, Is.EqualTo("LastElement"));
    }

    [Test]
    public void Find_elements_searches_all_100_000_elements()
    {
        var response = Measure(() => WpfVisualTreeInspector.FindElements(
            _ownerId,
            new FindElementsWpfRequest(
                WindowHandle: _windowHandle,
                Query: new FindElementsQuery(AutomationIdEquals: "LastElement"),
                MaxNodes: int.MaxValue),
            CancellationToken.None));

        Assert.That(response.Matches, Has.Count.EqualTo(1));
        Assert.That(response.Truncated, Is.False);
        Assert.That(response.ScannedNodes, Is.GreaterThan(Groups * ElementsPerGroup));
    }

    [Test]
    public void The_error_scans_report_whether_they_read_the_whole_window()
    {
        var bindings = Measure(() => WpfVisualTreeInspector.GetBindingErrors(
            _ownerId, new GetBindingErrorsRequest(_windowHandle), CancellationToken.None));
        var validation = Measure(() => WpfVisualTreeInspector.GetValidationErrors(
            _ownerId, new GetValidationErrorsRequest(_windowHandle), CancellationToken.None));

        Assert.That(bindings.ScanComplete, Is.True, string.Join(",", bindings.TruncatedReasons ?? []));
        Assert.That(validation.ScanComplete, Is.True, string.Join(",", validation.TruncatedReasons ?? []));
    }

    private static T Measure<T>(Func<T> search)
    {
        var started = Stopwatch.GetTimestamp();
        var result = search();
        TestContext.Out.WriteLine($"{typeof(T).Name}: {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms");
        return result;
    }
}
