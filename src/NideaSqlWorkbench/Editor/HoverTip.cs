using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using NideaSqlWorkbench.Core.Completion;

namespace NideaSqlWorkbench.Editor;

/// <summary>The popup's content for a name in the SQL editor: what it is, its facts and comment, a table's columns.</summary>
internal static class HoverTip
{
    private const int MaxColumns = 20;
    private const int MaxItems = 6;

    public static Control Build(HoverResult hover)
    {
        var panel = new StackPanel { Spacing = 8 };
        foreach (var item in hover.Items.Take(MaxItems)) panel.Children.Add(Item(item));
        if (hover.Items.Count > MaxItems) panel.Children.Add(Muted($"and {hover.Items.Count - MaxItems} more"));
        return panel;
    }

    private static StackPanel Item(HoverInfo info)
    {
        var panel = new StackPanel { Spacing = 2 };
        var heading = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
        heading.Children.Add(new TextBlock { Text = info.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, MaxWidth = 240 });
        heading.Children.Add(Type(info.Type));
        panel.Children.Add(heading);
        foreach (var line in info.Details) panel.Children.Add(Muted(line));
        if (info.Comment.Length > 0) panel.Children.Add(new TextBlock { Text = info.Comment, TextWrapping = TextWrapping.Wrap });
        if (info.Example.Length > 0)
        {
            var example = Muted(info.Example);
            example.FontFamily = new FontFamily("Cascadia Code,Consolas,DejaVu Sans Mono,monospace");
            example.Margin = new Thickness(0, 4, 0, 0);
            panel.Children.Add(example);
        }
        if (info.Columns.Count > 0) panel.Children.Add(Columns(info.Columns));
        return panel;
    }

    private static Grid Columns(IReadOnlyList<HoverColumn> columns)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto"), ColumnSpacing = 12, Margin = new Thickness(0, 4, 0, 0) };
        void Add(Control cell, int row, int column)
        {
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, column);
            grid.Children.Add(cell);
        }
        var shown = columns.Count > MaxColumns ? MaxColumns - 1 : columns.Count;   // never "and 1 more" in place of that one
        for (var i = 0; i < shown; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Add(new TextBlock { Text = columns[i].Name, FontWeight = columns[i].IsPrimaryKey ? FontWeight.SemiBold : FontWeight.Normal }, i, 0);
            Add(Type(columns[i].Type), i, 1);
        }
        if (shown < columns.Count)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Add(Muted($"and {columns.Count - shown} more"), shown, 0);
        }
        return grid;
    }

    // a long enum('a','b',...) is cut short
    private static TextBlock Type(string type)
    {
        var text = Muted(type);
        text.TextWrapping = TextWrapping.NoWrap;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.MaxWidth = 260;
        return text;
    }

    private static TextBlock Muted(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block[!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("AppMutedForegroundBrush");
        return block;
    }
}
