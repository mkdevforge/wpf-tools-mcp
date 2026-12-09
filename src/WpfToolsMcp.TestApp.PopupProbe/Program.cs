using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace WpfToolsMcp.TestApp.PopupProbe;

/// <summary>Has a tooltip, menus, a drop-down list, shapes, and an area that reports mouse input.</summary>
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

        // The menu opens from code, as with many toolbar buttons.
        var contextStatus = Create<TextBlock>("ContextStatus");
        contextStatus.Text = "closed";
        var contextItem = new MenuItem { Header = "Context item" };
        AutomationProperties.SetAutomationId(contextItem, "ContextItem");
        var contextItemClicked = false;
        contextItem.Click += (_, _) => contextItemClicked = true;
        var contextButton = Create<Button>("ContextButton");
        contextButton.Content = "Context menu";
        contextButton.ContextMenu = new ContextMenu { PlacementTarget = contextButton, Items = { contextItem } };
        contextButton.ContextMenu.Opened += (_, _) => contextStatus.Text = "open";
        contextButton.ContextMenu.Closed += (_, _) => contextStatus.Text = contextItemClicked ? "clicked" : "closed";
        contextButton.Click += (_, _) => contextButton.ContextMenu.IsOpen = true;

        // The center of the corner shape belongs to the square. The cover hides the whole button.
        var shapeStatus = Create<TextBlock>("ShapeStatus");
        var corner = Create<Polygon>("Corner");
        corner.Margin = default;
        corner.Fill = Brushes.SteelBlue;
        corner.Points = [new(0, 0), new(60, 0), new(60, 10), new(10, 10), new(10, 60), new(0, 60)];
        var square = new Rectangle { Width = 40, Height = 40, Fill = Brushes.Orange };
        Canvas.SetLeft(square, 15);
        Canvas.SetTop(square, 15);
        var covered = Create<Button>("CoveredButton");
        covered.Margin = default;
        covered.Content = "Covered";
        covered.Width = 80;
        covered.Height = 30;
        Canvas.SetLeft(covered, 100);
        var cover = new Border { Width = 80, Height = 30, Background = Brushes.Gray };
        AutomationProperties.SetAutomationId(cover, "Cover");
        Canvas.SetLeft(cover, 100);
        corner.MouseEnter += (_, _) => shapeStatus.Text = "corner";
        square.MouseEnter += (_, _) => shapeStatus.Text = "square";
        var canvas = new Canvas { Height = 64, Children = { corner, square, covered, cover } };

        // Two elements have the same ID, and one of them is hidden.
        var twins = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var visibility in new[] { Visibility.Collapsed, Visibility.Visible })
        {
            var twin = Create<TextBlock>("Twin");
            twin.Text = visibility.ToString();
            twin.Visibility = visibility;
            twins.Children.Add(twin);
        }

        var hidden = Create<Button>("HiddenButton");
        hidden.Visibility = Visibility.Collapsed;

        var panel = new StackPanel();
        foreach (var element in new UIElement[] { menu, menuStatus, hover, hoverStatus, combo, comboStatus, area, areaStatus, contextButton, contextStatus, canvas, shapeStatus, twins, hidden })
        {
            panel.Children.Add(element);
        }

        new Application().Run(new Window { Title = "Popup probe", Width = 420, Height = 640, Content = panel });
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
