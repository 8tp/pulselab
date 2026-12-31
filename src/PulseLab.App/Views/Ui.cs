using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using PulseLab.Core;

namespace PulseLab.App.Views;

/// <summary>Helpers for rows built in code. Colours are resource references, so they follow the theme.</summary>
internal static class Ui
{
    public static TextBlock Text(string text, string color = "Text", double size = 13, bool bold = false, bool wrap = false)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, color + "Brush");
        return block;
    }

    public static TextBlock Right(string text, string color = "Text")
    {
        var block = Text(text, color);
        block.HorizontalAlignment = HorizontalAlignment.Right;
        return block;
    }

    public static Label Info(string tip) => new() { Style = (Style)Application.Current.FindResource("Info"), ToolTip = tip };

    /// <summary>The number, dimmed when the run cannot be relied on, and how it came about on hover.</summary>
    public static void ShowScore(TextBlock number, Label info, ScoreResult score)
    {
        number.Text = score.Text(Loc.CurrentCulture);
        number.SetResourceReference(TextBlock.ForegroundProperty, score.Status == ScoreStatus.Scored ? "TextBrush" : "DimBrush");
        info.ToolTip = ResultText.ScoreTip(score);
    }

    public static Button Button(string text, RoutedEventHandler click, bool enabled = true)
    {
        var button = new Button { Content = text, Style = (Style)Application.Current.FindResource("Flat"), IsEnabled = enabled, Height = 24, Padding = new(10, 0, 10, 0) };
        button.Click += click;
        return button;
    }

    /// <summary>A one-line row: label with an optional (i), then a value and its unit on the right.</summary>
    public static Grid Row(string label, string value, string unit = "", string? tip = null, string color = "Text")
    {
        var grid = new Grid { Height = 22 };
        grid.ColumnDefinitions.Add(new());
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(26) });
        var left = new DockPanel { LastChildFill = false };
        left.Children.Add(Text(label));
        if (tip != null) left.Children.Add(Info(tip));
        grid.Children.Add(left);
        Add(grid, Text(value, color), 1);
        var end = Text(unit, "Dim");
        end.Margin = new(6, 0, 0, 0);
        Add(grid, end, 2);
        return grid;
    }

    public static void Add(Grid grid, UIElement child, int column)
    {
        Grid.SetColumn(child, column);
        grid.Children.Add(child);
    }

    /// <summary>Cells in shared column widths. A width of 0 takes the rest.</summary>
    public static Grid Cells(double[] widths, params UIElement?[] cells)
    {
        var grid = new Grid { MinHeight = 26 };
        foreach (double width in widths) grid.ColumnDefinitions.Add(new() { Width = width > 0 ? new(width) : new(1, GridUnitType.Star) });
        for (int i = 0; i < cells.Length; i++)
        {
            if (cells[i] is not { } cell) continue;
            if (cell is TextBlock { HorizontalAlignment: not HorizontalAlignment.Right } text) text.Margin = new(0, 0, 12, 0);
            Add(grid, cell, i);
        }

        return grid;
    }

    /// <summary>A list also reports double clicks on its scroll bar and headings.</summary>
    public static bool OnRow(object list, RoutedEventArgs e) =>
        ItemsControl.ContainerFromElement((ItemsControl)list, (DependencyObject)e.OriginalSource) != null;

    public static Border Line()
    {
        var line = new Border { Height = 1, SnapsToDevicePixels = true };
        line.SetResourceReference(Border.BackgroundProperty, "LineBrush");
        return line;
    }
}

/// <summary>A table column bound to one property. Numbers are right-aligned under a right-aligned heading.</summary>
public sealed class Column : GridViewColumn
{
    private string _path = "";
    private bool _right;

    public string Path { get => _path; set { _path = value; Build(); } }
    public bool Right { get => _right; set { _right = value; Build(); } }

    private void Build()
    {
        if (_path.Length == 0) return;
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(_path));
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        text.SetValue(TextBlock.TextAlignmentProperty, _right ? TextAlignment.Right : TextAlignment.Left);
        // A row can ask to be dimmed, for example a gap while the mouse was at rest.
        text.SetBinding(UIElement.OpacityProperty, new Binding("Opacity") { FallbackValue = 1.0 });
        CellTemplate = new DataTemplate { VisualTree = text };
        var style = new Style(typeof(GridViewColumnHeader), (Style)Application.Current.FindResource("ColumnHeader"));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, _right ? HorizontalAlignment.Right : HorizontalAlignment.Left));
        HeaderContainerStyle = style;
    }
}
