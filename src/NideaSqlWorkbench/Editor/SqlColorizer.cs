using Avalonia;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using NideaSqlWorkbench.Core.Sql;

namespace NideaSqlWorkbench.Editor;

/// <summary>
/// Colours SQL in the editor with our lexer, a line at a time. Each line starts in the state the previous one ended
/// in (inside a comment or string), kept in a list that's recomputed from the first changed line on each edit.
/// Colours come from the theme (SqlKeywordColor...), so they follow a theme switch.
/// </summary>
public sealed class SqlColorizer : DocumentColorizingTransformer
{
    private readonly TextDocument _document;
    private readonly List<SqlLexState> _lineStart = [SqlLexState.Normal];   // state at the start of line n (index n-1)
    private int _validLines = 1;
    private Palette _palette = Palette.Default;

    /// <summary>Keywords in bold (as Workbench shows them).</summary>
    public bool BoldKeywords { get; set; } = true;

    public SqlColorizer(TextDocument document)
    {
        _document = document;
        document.Changing += (_, e) =>
        {
            var line = document.GetLineByOffset(Math.Min(e.Offset, document.TextLength)).LineNumber;
            _validLines = Math.Min(_validLines, line);
        };
    }

    public void SetPalette(Func<string, Color?> lookup)
    {
        IBrush B(string key, Color fallback) => new SolidColorBrush(lookup(key) ?? fallback);
        _palette = new Palette(
            B("SqlKeywordColor", Colors.CornflowerBlue), B("SqlFunctionColor", Colors.Khaki), B("SqlTypeColor", Colors.Teal),
            B("SqlStringColor", Colors.Salmon), B("SqlNumberColor", Colors.LightGreen), B("SqlCommentColor", Colors.Green),
            B("SqlVersionCommentColor", Colors.OliveDrab), B("SqlQuotedNameColor", Colors.Tan), B("SqlVariableColor", Colors.LightSkyBlue),
            B("SqlOperatorColor", Colors.Gray));
    }

    private SqlLexState StateAtLine(int lineNumber)
    {
        while (_validLines < lineNumber)
        {
            var line = _document.GetLineByNumber(_validLines);
            var text = _document.GetText(line.Offset, line.Length);
            var end = SqlLexer.Lex(text, 0, text.Length, _lineStart[_validLines - 1], static _ => { });
            if (_lineStart.Count <= _validLines) _lineStart.Add(end);
            else _lineStart[_validLines] = end;
            _validLines++;
        }
        return _lineStart[lineNumber - 1];
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        if (line.Length == 0) return;
        var text = CurrentContext.Document.GetText(line.Offset, line.Length);
        var state = StateAtLine(line.LineNumber);
        var p = _palette;
        var offset = line.Offset;
        SqlToken? previous = null;
        var tokens = SqlLexer.Tokenize(text, 0, text.Length, state, out _);
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            IBrush? brush = t.Kind switch
            {
                SqlTokenKind.LineComment or SqlTokenKind.BlockComment => p.Comment,
                SqlTokenKind.VersionComment => p.VersionComment,
                SqlTokenKind.String => p.String,
                SqlTokenKind.Number or SqlTokenKind.HexOrBit => p.Number,
                SqlTokenKind.QuotedIdentifier => p.QuotedName,
                SqlTokenKind.Variable or SqlTokenKind.Placeholder => p.Variable,
                SqlTokenKind.Operator => p.Operator,
                SqlTokenKind.Word => WordBrush(text, tokens, i, previous),
                _ => null,
            };
            if (brush is not null)
            {
                var italic = t.Kind is SqlTokenKind.LineComment or SqlTokenKind.BlockComment;
                var bold = BoldKeywords && ReferenceEquals(brush, p.Keyword);
                ChangeLinePart(offset + t.Start, offset + t.End, el =>
                {
                    el.TextRunProperties.SetForegroundBrush(brush);
                    if (italic)
                        el.TextRunProperties.SetTypeface(new Typeface(el.TextRunProperties.Typeface.FontFamily, FontStyle.Italic));
                    else if (bold)
                        el.TextRunProperties.SetTypeface(new Typeface(el.TextRunProperties.Typeface.FontFamily, FontStyle.Normal, FontWeight.Bold));
                });
            }
            if (!t.IsTrivia) previous = t;
        }
    }

    private IBrush? WordBrush(string text, List<SqlToken> tokens, int i, SqlToken? previous)
    {
        var span = tokens[i].Span(text);
        if (previous is { Kind: SqlTokenKind.Dot }) return null;   // a.select is a name
        var next = tokens.Skip(i + 1).FirstOrDefault(t => !t.IsTrivia);
        var call = next.Kind == SqlTokenKind.OpenParen && next.Length > 0;
        if (call && SqlKeywords.Functions.Contains(span)) return _palette.Function;
        if (SqlKeywords.DataTypes.Contains(span) && !SqlKeywords.Reserved.Contains(span)) return _palette.Type;
        if (SqlKeywords.Reserved.Contains(span) || SqlKeywords.NonReserved.Contains(span)) return _palette.Keyword;
        if (SqlKeywords.DataTypes.Contains(span)) return _palette.Type;
        return null;
    }

    private sealed record Palette(IBrush Keyword, IBrush Function, IBrush Type, IBrush String, IBrush Number, IBrush Comment,
        IBrush VersionComment, IBrush QuotedName, IBrush Variable, IBrush Operator)
    {
        public static readonly Palette Default = new(Brushes.CornflowerBlue, Brushes.Khaki, Brushes.Teal, Brushes.Salmon, Brushes.LightGreen,
            Brushes.Green, Brushes.OliveDrab, Brushes.Tan, Brushes.LightSkyBlue, Brushes.Gray);
    }
}

/// <summary>Wavy red underlines under statements that failed, with the error as a tooltip (Views/SqlEditorView).</summary>
public sealed class ErrorMarkerRenderer(TextView view, TextDocument document) : IBackgroundRenderer
{
    // tied to the document, so the markers move with edits
    private readonly TextSegmentCollection<ErrorMarker> _markers = [with(document)];

    public KnownLayer Layer => KnownLayer.Selection;
    public IBrush Brush { get; set; } = Brushes.Red;

    public void Add(int start, int length, string message)
    {
        start = Math.Clamp(start, 0, document.TextLength);
        length = Math.Clamp(length, 0, document.TextLength - start);
        _markers.Add(new ErrorMarker { StartOffset = start, Length = Math.Max(1, length), Message = message });
        view.InvalidateLayer(Layer);
    }

    public void Clear()
    {
        _markers.Clear();
        view.InvalidateLayer(Layer);
    }

    public string? MessageAt(int offset) => _markers.FindSegmentsContaining(offset).FirstOrDefault()?.Message;

    public void Draw(TextView textView, DrawingContext ctx)
    {
        if (_markers.Count == 0 || !textView.VisualLinesValid) return;
        var lines = textView.VisualLines;
        if (lines.Count == 0) return;
        var from = lines[0].FirstDocumentLine.Offset;
        var to = lines[^1].LastDocumentLine.EndOffset;
        var pen = new Pen(Brush, 1);
        foreach (var m in _markers.FindOverlappingSegments(from, to - from))
        {
            foreach (var r in BackgroundGeometryBuilder.GetRectsForSegment(textView, m))
            {
                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    var y = r.Bottom - 1;
                    var x = r.Left;
                    g.BeginFigure(new Point(x, y), false);
                    var up = true;
                    while (x < r.Right)
                    {
                        x += 2;
                        g.LineTo(new Point(x, up ? y - 2 : y));
                        up = !up;
                    }
                    g.EndFigure(false);
                }
                ctx.DrawGeometry(null, pen, geo);
            }
        }
    }

    public sealed class ErrorMarker : TextSegment
    {
        public string Message { get; init; } = "";
    }
}
