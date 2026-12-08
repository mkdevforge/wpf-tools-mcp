using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace WpfToolsMcp.TestApp.PopupProbe;

/// <summary>Has a tooltip, a menu, a drop-down list, and an area that reports mouse input.</summary>
public static class Program
{
    [STAThread]
    public static void Main()
    {
        var hover = Create<DerivedButton>("HoverTarget");
        hover.Content = "Hover";
        hover.ToolTip = "The tooltip";
        var hoverStatus = Create<TextBlock>("HoverStatus");
        hoverStatus.Text = "outside clicks=0";
        var clicks = 0;
        void ReportHover() => hoverStatus.Text = $"{(hover.IsMouseOver ? "inside" : "outside")} clicks={clicks}";
        hover.MouseEnter += (_, _) => ReportHover();
        hover.MouseLeave += (_, _) => ReportHover();
        hover.Click += (_, _) =>
        {
            clicks++;
            ReportHover();
        };

        var menuStatus = Create<TextBlock>("MenuStatus");
        menuStatus.Text = "closed";
        var file = Create<MenuItem>("FileMenu");
        file.Header = "File";
        file.Items.Add(new MenuItem { Header = "Open" });
        file.SubmenuOpened += (_, _) => menuStatus.Text = "open";
        file.SubmenuClosed += (_, _) => menuStatus.Text = "closed";
        var menu = new Menu();
        menu.Items.Add(file);

        var combo = Create<ComboBox>("Combo");
        combo.ItemsSource = new[] { "One", "Two", "Three" };
        var comboStatus = Create<TextBlock>("ComboStatus");
        void ReportCombo() => comboStatus.Text = $"{combo.SelectedItem} open={combo.IsDropDownOpen}";
        combo.SelectionChanged += (_, _) => ReportCombo();
        combo.DropDownOpened += (_, _) => ReportCombo();
        combo.DropDownClosed += (_, _) => ReportCombo();

        var area = Create<Button>("MouseArea");
        area.Height = 150;
        area.Background = Brushes.LightGray;
        var areaStatus = Create<TextBlock>("AreaStatus");
        var wheel = 0;
        var down = new Point();
        area.PreviewMouseWheel += (_, e) => areaStatus.Text = $"wheel={wheel += e.Delta / Mouse.MouseWheelDeltaForOneLine}";
        area.PreviewMouseLeftButtonDown += (_, e) => down = e.GetPosition(area);
        area.PreviewMouseLeftButtonUp += (_, e) => areaStatus.Text = $"drag={Math.Round(e.GetPosition(area).X - down.X)},{Math.Round(e.GetPosition(area).Y - down.Y)}";

        var panel = new StackPanel();
        foreach (var element in new UIElement[] { menu, menuStatus, hover, hoverStatus, combo, comboStatus, area, areaStatus })
        {
            panel.Children.Add(element);
        }

        new Application().Run(new Window { Title = "Popup probe", Width = 420, Height = 420, Content = panel });
    }

    private static T Create<T>(string id)
        where T : FrameworkElement, new()
    {
        var element = new T { Margin = new Thickness(4) };
        AutomationProperties.SetAutomationId(element, id);
        return element;
    }
}

public sealed class DerivedButton : Button;
