using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using NideaSqlWorkbench.Core.Completion;

namespace NideaSqlWorkbench.Editor;

/// <summary>One completion entry in the editor's list: an icon for its kind, the name, and a muted detail.</summary>
public sealed class SqlCompletionData(CompletionItem item) : ICompletionData
{
    public CompletionItem Item { get; } = item;
    public IImage? Image => null;
    public string Text => Item.Label;
    public double Priority => -Item.Priority;
    public object Description => Item.Detail;

    public object Content
    {
        get
        {
            var (icon, brush) = Item.Kind switch
            {
                CompletionKind.Keyword => ("Icon.Info", "IconForegroundBrush"),
                CompletionKind.Schema => ("Icon.Schema", "IconSchemaBrush"),
                CompletionKind.Table or CompletionKind.Alias => ("Icon.Table", "IconTableBrush"),
                CompletionKind.View => ("Icon.View", "IconViewBrush"),
                CompletionKind.Column => ("Icon.Column", "IconColumnBrush"),
                CompletionKind.Function => ("Icon.Function", "IconRoutineBrush"),
                CompletionKind.Procedure => ("Icon.Procedure", "IconRoutineBrush"),
                CompletionKind.Variable => ("Icon.Variables", "IconColumnBrush"),
                CompletionKind.DataType => ("Icon.Column", "IconViewBrush"),
                _ => ("Icon.Settings", "IconForegroundBrush"),
            };
            var app = Application.Current!;
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            panel.Children.Add(new PathIcon
            {
                Width = 12,
                Height = 12,
                Data = app.TryGetResource(Item.Kind == CompletionKind.Keyword ? "Icon.Minus" : icon, null, out var d) ? d as Geometry : null,
                Foreground = app.TryGetResource(brush, app.ActualThemeVariant, out var b) ? b as IBrush : null,
            });
            panel.Children.Add(new TextBlock { Text = Item.Label, VerticalAlignment = VerticalAlignment.Center });
            if (Item.Detail.Length > 0 && Item.Kind != CompletionKind.Keyword)
                panel.Children.Add(new TextBlock
                {
                    Text = Item.Detail,
                    Opacity = 0.6,
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            return panel;
        }
    }

    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
    {
        var text = Item.InsertText;
        if (Item.Kind == CompletionKind.Function && text.EndsWith('('))
        {
            textArea.Document.Replace(completionSegment, text + ")");
            textArea.Caret.Offset = completionSegment.Offset + text.Length;
            return;
        }
        textArea.Document.Replace(completionSegment, text);
    }
}
