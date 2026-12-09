using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using WpfToolsMcp.Contracts;

namespace WpfToolsMcp.Automation;

/// <summary>
/// Menus, drop-down lists, and tooltips. WPF shows each of them in its own native window without a title,
/// so they are not part of the window that owns them.
/// </summary>
public sealed partial class AutomationController
{
    private const int ExtendedStyleIndex = -20;
    private const long PopupExtendedStyle =
        0x00000008 | // WS_EX_TOPMOST
        0x00000080 | // WS_EX_TOOLWINDOW
        0x08000000; // WS_EX_NOACTIVATE
    private const string NativeMenuClass = "#32768";

    /// <summary>Returns the open popups that belong to a window, from back to front.</summary>
    private static IReadOnlyList<PopupInfo> GetOpenPopups(IntPtr windowHandle)
    {
        _ = GetWindowThreadProcessId(windowHandle, out var processId);
        var owner = GetRootOwnerWindow(windowHandle);
        return EnumerateVisibleTopLevelWindowHandles((int)processId)
            .Where(handle => handle != windowHandle && IsPopup(handle) && (GetRootOwnerWindow(handle) == owner || IsPopupWithoutOwner(handle)))
            .Select(handle => GetWindowRect(handle, out var rect)
                ? new PopupInfo(handle.ToInt64(), new Rect(rect.Left, rect.Top, rect.Width, rect.Height))
                : null)
            .OfType<PopupInfo>()
            .Where(popup => popup.Bounds.Width > 0 && popup.Bounds.Height > 0)
            .Reverse()
            .ToArray();
    }

    /// <summary>
    /// Untitled windows that stay open, such as the glow around a custom window frame, are not topmost,
    /// so they do not count as popups.
    /// </summary>
    private static bool IsPopup(IntPtr handle)
    {
        var name = new StringBuilder(32);
        return (GetExtendedWindowStyle(handle, ExtendedStyleIndex).ToInt64() & PopupExtendedStyle) == PopupExtendedStyle ||
               (GetWindowClassName(handle, name, name.Capacity) > 0 && name.ToString() == NativeMenuClass);
    }

    /// <summary>WPF gives a popup no owner if it opens while its window is not in front.</summary>
    private static bool IsPopupWithoutOwner(IntPtr handle) => IsPopup(handle) && GetRootOwnerWindow(handle) == handle;

    /// <summary>A popup without an owner can belong to each window of its process.</summary>
    private static bool IsWindowOfPopup(IntPtr handle, IntPtr popup)
    {
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        _ = GetWindowThreadProcessId(handle, out var processId);
        _ = GetWindowThreadProcessId(popup, out var popupProcessId);
        return processId == popupProcessId &&
               (GetRootOwnerWindow(handle) == GetRootOwnerWindow(popup) || IsPopupWithoutOwner(popup));
    }

    /// <summary>
    /// A menu that opens while its window is not in front does not get the keyboard focus. Without the focus,
    /// Escape and the arrow keys do not reach it.
    /// </summary>
    private static AutomationElement? TryFocusOpenMenu(Window window, FlaUI.Core.AutomationBase automation)
    {
        foreach (var popup in GetOpenPopups(window.Properties.NativeWindowHandle.Value).Reverse())
        {
            try
            {
                var root = automation.FromHandle(new IntPtr(popup.Handle));
                var menu = root.FindFirstDescendant(condition => condition.ByControlType(ControlType.Menu))
                    ?? root.FindFirstDescendant(condition => condition.ByControlType(ControlType.MenuItem));
                if (menu is not null)
                {
                    menu.Focus();
                    return menu;
                }
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
                // The popup closed, or it does not take the focus.
            }
        }

        return null;
    }

    /// <summary>
    /// True when a screen capture shows the window and its popups, and no window of another application
    /// is in front of them.
    /// </summary>
    private static bool IsForegroundWithPopups(IntPtr windowHandle) => GetForegroundWindow() == windowHandle;

    /// <summary>
    /// A popup does not take the foreground from its window. Its elements are not in the UI Automation
    /// tree of the window, although their input goes through the window.
    /// </summary>
    private static bool IsElementInPopupOfWindow(Window window, AutomationElement element)
    {
        try
        {
            var handle = window.Properties.NativeWindowHandle.Value;
            return GetForegroundWindow() == handle &&
                   element.Properties.ProcessId.Value == window.Properties.ProcessId.Value &&
                   GetOpenPopups(handle).Count > 0;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or FlaUI.Core.Exceptions.PropertyNotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Returns the popup with the element if the window does not have it. A popup has a new window handle
    /// each time it opens, so a client would have to list the windows first.
    /// </summary>
    private async Task<Window> FindWindowOfLocatorAsync(Window window, ElementLocator locator, CancellationToken cancellationToken)
    {
        var handle = window.Properties.NativeWindowHandle.Value;
        if (!string.IsNullOrWhiteSpace(locator.XPath) || IsPopup(handle) || GetOpenPopups(handle) is not { Count: > 0 } popups)
        {
            return window;
        }

        var application = EnsureAttached();
        var automation = EnsureAutomation();
        var controlWalker = automation.TreeWalkerFactory.GetControlViewWalker();
        var rawWalker = automation.TreeWalkerFactory.GetRawViewWalker();
        var wpfSearchedWindow = false;
        if (IsAgentConnected && GetAutoBackendRoute(window, locator) != AutoBackendRoute.Uia)
        {
            try
            {
                var search = await SearchWpfLocatorTargetForAutoAsync(
                    window,
                    locator,
                    timeoutMs: 0,
                    pollIntervalMs: 100,
                    stableMs: 0,
                    visibleOnly: true,
                    includeOffViewport: true,
                    interactiveOnly: false,
                    interactiveMode: InteractiveMode.Heuristic,
                    cancellationToken).ConfigureAwait(false);
                if (search.Target is not null)
                {
                    return window;
                }

                // Only a completed search without a match lets the popups go first. After a failed or skipped
                // search, UI Automation checks the window first.
                wpfSearchedWindow = search.SearchedWindow;
            }
            catch (ElementResolutionAmbiguityException)
            {
                return window;
            }
        }

        // Without the WPF search, the window keeps its priority, as UI Automation searches all of it.
        if (!wpfSearchedWindow && HasMatch(window))
        {
            return window;
        }

        // A search of a popup takes milliseconds, and a UI Automation search of a large window takes seconds. When
        // the WPF agent did not find the element in the window, it is most likely in a popup. The last popup is in
        // front.
        foreach (var popup in popups.Reverse())
        {
            try
            {
                var popupWindow = FindWindowByHandle(application, automation, popup.Handle);
                if (HasMatch(popupWindow))
                {
                    return popupWindow;
                }
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
                // The popup closed.
            }
        }

        // The caller searches the window. It also has elements that only UI Automation shows.
        return window;

        bool HasMatch(Window candidate)
        {
            try
            {
                return TryResolveWithMissingAsNull(candidate, locator, controlWalker, rawWalker, ActionKind.Inspect) is not null;
            }
            catch (UiaLocatorAmbiguousException)
            {
                return true;
            }
        }
    }

    private static Rect GetUnion(Rect first, Rect second)
    {
        var left = Math.Min(first.X, second.X);
        var top = Math.Min(first.Y, second.Y);
        return new Rect(
            left,
            top,
            Math.Max(first.X + first.Width, second.X + second.Width) - left,
            Math.Max(first.Y + first.Height, second.Y + second.Height) - top);
    }

    private IEnumerable<WindowInfo> GetPopupWindows(Application application) =>
        EnumerateVisibleTopLevelWindowHandles(application.ProcessId)
            .Where(IsPopup)
            .Select(handle => GetWindowRect(handle, out var rect) && rect.Width > 0 && rect.Height > 0
                ? new WindowInfo("", handle.ToInt64(), new Rect(rect.Left, rect.Top, rect.Width, rect.Height), IsVisible: true, IsEnabled: true)
                {
                    OwnerHandle = TryGetOwnerHandle(handle),
                    IsPopup = true
                }
                : null)
            .OfType<WindowInfo>();

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetExtendedWindowStyle(IntPtr windowHandle, int index);

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)]
    private static extern int GetWindowClassName(IntPtr windowHandle, StringBuilder name, int capacity);
}
