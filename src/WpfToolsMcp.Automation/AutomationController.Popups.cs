using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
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
            .Where(handle => handle != windowHandle && IsPopup(handle) && GetRootOwnerWindow(handle) == owner)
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
