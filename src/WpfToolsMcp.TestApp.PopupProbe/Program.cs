using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace WpfToolsMcp.TestApp.PopupProbe;

/// <summary>Has a tooltip, menus, a drop-down list, shapes, an overlay, and an area that reports mouse input.</summary>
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

        // Opens its menu on the mouse press, as some toolbar buttons do. A semantic click raises only Click.
        var dropDownStatus = Create<TextBlock>("DropDownStatus");
        dropDownStatus.Text = "closed";
        var dropDown = Create<DropDownButton>("DropDown");
        dropDown.Content = "Drop-down";
        dropDown.ContextMenu = new ContextMenu { PlacementTarget = dropDown, Items = { new MenuItem { Header = "Drop-down item" } } };
        dropDown.ContextMenu.Opened += (_, _) => dropDownStatus.Text = "open";
        dropDown.ContextMenu.Closed += (_, _) => dropDownStatus.Text = "closed";
        var buttonRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { contextButton, dropDown, dropDownStatus } };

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

        // The first in the tree is the lower one on the screen.
        var pairs = new[] { ("First", 30.0), ("Second", 0.0) }.Select(pair =>
        {
            var element = Create<TextBlock>("Pair");
            element.Margin = default;
            element.Text = pair.Item1;
            Canvas.SetLeft(element, 200);
            Canvas.SetTop(element, pair.Item2);
            return element;
        });

        // The overlay covers the button, but it does not take the mouse, as an empty dialog layer. UI Automation
        // finds the overlay at the point, because it uses the bounds.
        var underOverlay = Create<Button>("UnderOverlay");
        underOverlay.Margin = default;
        underOverlay.Content = "Under overlay";
        var overlay = new UserControl { IsHitTestVisible = false };
        AutomationProperties.SetAutomationId(overlay, "Overlay");
        var overlayStatus = Create<TextBlock>("OverlayStatus");
        overlayStatus.Text = "outside";
        underOverlay.MouseEnter += (_, _) => overlayStatus.Text = "inside";
        // The row is in the upper part of the window, so that the taskbar cannot cover it.
        var overlayArea = new Grid { Width = 120, Height = 30, Children = { underOverlay, overlay } };
        Canvas.SetLeft(overlayArea, 260);
        // The figure is far from the corner of the canvas, where its layout box starts.
        var figure = Create<Path>("Figure");
        figure.Margin = default;
        figure.Fill = Brushes.Green;
        figure.Data = Geometry.Parse("M 300,34 L 340,34 L 340,60 Z");
        var canvas = new Canvas { Height = 64, Children = { corner, square, covered, cover, figure } };
        foreach (var pair in pairs)
        {
            canvas.Children.Add(pair);
        }

        canvas.Children.Add(overlayArea);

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

        // The items have a template, so their automation name is the name of the type.
        var orders = Create<ListBox>("Orders");
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(nameof(Order.Title)));
        orders.ItemTemplate = new DataTemplate { VisualTree = text };
        orders.ItemsSource = new[] { new Order("First order"), new Order("Second order") };

        // Scrolled out of view, but the scroll area cannot move.
        var clipped = Create<Button>("ClippedButton");
        clipped.Margin = new Thickness(200, 0, 0, 0);
        clipped.Content = "Clipped";
        var clip = new Canvas { Width = 100, Height = 20, ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left, Children = { clipped } };

        var panel = new StackPanel { Background = Brushes.White };
        foreach (var element in new UIElement[] { menu, menuStatus, hover, hoverStatus, combo, comboStatus, area, areaStatus, buttonRow, contextStatus, canvas, shapeStatus, overlayStatus, twins, hidden, orders, clip })
        {
            panel.Children.Add(element);
        }

        new Application().Run(new Window { Title = "Popup probe", Width = 420, Height = 740, Content = panel });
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

public sealed class DropDownButton : Button
{
    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        if (ContextMenu is { } menu)
        {
            menu.IsOpen = true;
            e.Handled = true;
        }
    }
}

public sealed class Order(string title)
{
    public string Title { get; } = title;
}
