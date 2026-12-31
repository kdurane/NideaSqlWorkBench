using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;

namespace NideaSqlWorkbench.Editor;

/// <summary>
/// Marks the other places the selected word is in (double-click a name to see where else it's used). Whole words only,
/// in any case as SQL names are. Only the lines on screen are searched, as they're drawn, so a long script costs nothing.
/// </summary>
public sealed class SameWordRenderer : IBackgroundRenderer
{
    private const int MaxWord = 128;
    private const int MaxLine = 100_000;
    private readonly TextArea _area;
    private string? _word;

    public SameWordRenderer(TextArea area)
    {
        _area = area;
        area.SelectionChanged += (_, _) => Update();
    }

    public KnownLayer Layer => KnownLayer.Selection;
    public IBrush? Brush { get; set; }

    public bool IsEnabled
    {
        get;
        set
        {
            field = value;
            Update();
        }
    } = true;

    private void Update()
    {
        var word = SelectedWord();
        if (word is null && _word is null) return;
        _word = word;   // the same word selected elsewhere: the one left out has moved
        _area.TextView.InvalidateLayer(Layer);
    }

    private string? SelectedWord()
    {
        if (!IsEnabled || _area.Document is null || _area.Selection.IsEmpty || _area.Selection.Length > MaxWord) return null;
        var text = _area.Selection.GetText();
        return text.Length > 0 && !char.IsDigit(text[0]) && text.All(IsWordChar) ? text : null;
    }

    /// <summary>Where <paramref name="word"/> is in <paramref name="text"/> as a whole word.</summary>
    public static IEnumerable<int> Find(string text, string word)
    {
        for (var i = 0; (i = text.IndexOf(word, i, StringComparison.OrdinalIgnoreCase)) >= 0; i += word.Length)
        {
            var end = i + word.Length;
            if ((i == 0 || !IsWordChar(text[i - 1])) && (end == text.Length || !IsWordChar(text[end]))) yield return i;
        }
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

    public void Draw(TextView textView, DrawingContext ctx)
    {
        if (_word is not { } word || Brush is not { } brush || !textView.VisualLinesValid || textView.Document is not { } doc) return;
        var selected = _area.Selection.SurroundingSegment?.Offset ?? -1;
        foreach (var visual in textView.VisualLines)
        {
            Mark(visual.FirstDocumentLine);
            // a folded block shows its first line and what follows its last; what's between isn't on screen
            if (visual.LastDocumentLine != visual.FirstDocumentLine) Mark(visual.LastDocumentLine);
        }

        void Mark(DocumentLine line)
        {
            if (line.Length < word.Length || line.Length > MaxLine) return;
            foreach (var at in Find(doc.GetText(line.Offset, line.Length), word))
            {
                if (line.Offset + at == selected) continue;
                foreach (var r in BackgroundGeometryBuilder.GetRectsForSegment(textView, new SimpleSegment(line.Offset + at, word.Length)))
                    if (r.Width > 0) ctx.FillRectangle(brush, r, 2);
            }
        }
    }
}
