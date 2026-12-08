namespace WpfToolsMcp.SnapshotTests;

internal static class TestAppPaths
{
    public static string FindExecutable(string projectFolderName, string exeName, string targetFramework = "net8.0-windows")
    {
        var repoRoot = RepoRoot.Find();
        var binRoot = Path.Combine(repoRoot, "src", projectFolderName, "bin");
        if (!Directory.Exists(binRoot))
        {
            throw new DirectoryNotFoundException($"Could not find test app output directory: '{binRoot}'.");
        }

        var candidates = Directory.EnumerateFiles(binRoot, $"{exeName}.exe", SearchOption.AllDirectories)
            .Where(p => p.Contains(targetFramework, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (candidates.Length == 0)
        {
            throw new FileNotFoundException($"Could not find {exeName}.exe under '{binRoot}'.");
        }

        var executable = candidates
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .First();
        return RemoteTestTarget.Enabled ? RemoteTestTarget.CopyApplication(executable) : executable;
    }

    public static string FindTestAppExecutable() => FindExecutable("WpfToolsMcp.TestApp", "WpfToolsMcp.TestApp");

    public static string FindTabsTestAppExecutable() => FindExecutable("WpfToolsMcp.TestApp.Tabs", "WpfToolsMcp.TestApp.Tabs");

    public static string FindTreeViewTestAppExecutable() => FindExecutable("WpfToolsMcp.TestApp.TreeView", "WpfToolsMcp.TestApp.TreeView");

    public static string FindVirtualizedItemsTestAppExecutable() =>
        FindExecutable("WpfToolsMcp.TestApp.VirtualizedItems", "WpfToolsMcp.TestApp.VirtualizedItems");

    public static string FindViewportProbeTestAppExecutable() =>
        FindExecutable("WpfToolsMcp.TestApp.ViewportProbe", "WpfToolsMcp.TestApp.ViewportProbe");

    /// <summary>This application runs on .NET 10. The others run on .NET 8, the oldest version that the agent supports.</summary>
    public static string FindMinimalTestAppExecutable() =>
        FindExecutable("WpfToolsMcp.TestApp.Minimal", "WpfToolsMcp.TestApp.Minimal", "net10.0-windows");

    public static string FindPopupProbeTestAppExecutable() =>
        FindExecutable("WpfToolsMcp.TestApp.PopupProbe", "WpfToolsMcp.TestApp.PopupProbe");

    public static string FindFocusProbeTestAppExecutable() =>
        FindExecutable("WpfToolsMcp.TestApp.FocusProbe", "WpfToolsMcp.TestApp.FocusProbe");

    public static string FindLifecycleProbeTestAppExecutable() =>
        FindExecutable("WpfToolsMcp.TestApp.LifecycleProbe", "WpfToolsMcp.TestApp.LifecycleProbe");

    public static string FindLayoutProbeTestAppExecutable() =>
        FindExecutable("WpfToolsMcp.TestApp.LayoutProbe", "WpfToolsMcp.TestApp.LayoutProbe");

    public static string FindObservationProbeTestAppExecutable() =>
        FindExecutable("WpfToolsMcp.TestApp.ObservationProbe", "WpfToolsMcp.TestApp.ObservationProbe");

    public static string FindProvenanceProbeTestAppExecutable() =>
        FindExecutable("WpfToolsMcp.TestApp.ProvenanceProbe", "WpfToolsMcp.TestApp.ProvenanceProbe");

    public static string FindDataGridTestAppExecutable() => FindExecutable("WpfToolsMcp.TestApp.DataGrid", "WpfToolsMcp.TestApp.DataGrid");

    public static string FindDialogsTestAppExecutable() => FindExecutable("WpfToolsMcp.TestApp.Dialogs", "WpfToolsMcp.TestApp.Dialogs");

    public static string FindDynamicContentTestAppExecutable() =>
        FindExecutable("WpfToolsMcp.TestApp.DynamicContent", "WpfToolsMcp.TestApp.DynamicContent");

    public static string FindDeeplyNestedTestAppExecutable() =>
        FindExecutable("WpfToolsMcp.TestApp.DeeplyNested", "WpfToolsMcp.TestApp.DeeplyNested");

    public static string FindCustomControlsTestAppExecutable() =>
        FindExecutable("WpfToolsMcp.TestApp.CustomControls", "WpfToolsMcp.TestApp.CustomControls");

    public static string FindScrollTestAppExecutable() => FindExecutable("WpfToolsMcp.TestApp.Scroll", "WpfToolsMcp.TestApp.Scroll");

    public static string FindScreenshotCorrelationProbeTestAppExecutable() =>
        FindExecutable(
            "WpfToolsMcp.TestApp.ScreenshotCorrelationProbe",
            "WpfToolsMcp.TestApp.ScreenshotCorrelationProbe");

    public static string FindBrokenAutomationTestAppExecutable() =>
        FindExecutable("WpfToolsMcp.TestApp.BrokenAutomation", "WpfToolsMcp.TestApp.BrokenAutomation");

    public static string FindBindingErrorsTestAppExecutable() =>
        FindExecutable("WpfToolsMcp.TestApp.BindingErrors", "WpfToolsMcp.TestApp.BindingErrors");
}
