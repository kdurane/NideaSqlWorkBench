using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace NideaSqlWorkbench.Controls;

/// <summary>
/// A fast grid for query results: draws only the visible cells, straight onto the screen (no control per cell), so
/// 100k rows scroll as easily as 10. Column header (click to sort, Shift+click to sort by
/// more columns, Ctrl+click to select it, drag an edge to resize, double-click an edge to
/// fit), row numbers, cell/range selection with mouse and keyboard, Ctrl+C copies (tab separated), editing in place
/// (F2, Enter, double-click or just typing) when the source allows it.
/// </summary>
public sealed class DataGridView : Grid
{
    public static readonly StyledProperty<IGridSource?> SourceProperty =
        AvaloniaProperty.Register<DataGridView, IGridSource?>(nameof(Source));

    /// <summary>The cells' font (null: the interface font).</summary>
    public static readonly StyledProperty<FontFamily?> CellFontFamilyProperty =
        AvaloniaProperty.Register<DataGridView, FontFamily?>(nameof(CellFontFamily));

    public FontFamily? CellFontFamily
    {
        get => GetValue(CellFontFamilyProperty);
        set => SetValue(CellFontFamilyProperty, value);
    }

    public static readonly StyledProperty<double> CellFontSizeProperty =
        AvaloniaProperty.Register<DataGridView, double>(nameof(CellFontSize), 12.5);

    // Looks: set by a style (Styles/AppStyles.axaml, "DataGridView"), not chosen in code.
    public static readonly StyledProperty<IBrush?> RowBackgroundProperty = AvaloniaProperty.Register<DataGridView, IBrush?>(nameof(RowBackground));
    public static readonly StyledProperty<IBrush?> AlternateRowBackgroundProperty = AvaloniaProperty.Register<DataGridView, IBrush?>(nameof(AlternateRowBackground));
    public static readonly StyledProperty<IBrush?> HoverRowBackgroundProperty = AvaloniaProperty.Register<DataGridView, IBrush?>(nameof(HoverRowBackground));
    public static readonly StyledProperty<IBrush?> SelectionBackgroundProperty = AvaloniaProperty.Register<DataGridView, IBrush?>(nameof(SelectionBackground));
    public static readonly StyledProperty<IBrush?> CurrentCellBorderBrushProperty = AvaloniaProperty.Register<DataGridView, IBrush?>(nameof(CurrentCellBorderBrush));
    public static readonly StyledProperty<IBrush?> GridLineBrushProperty = AvaloniaProperty.Register<DataGridView, IBrush?>(nameof(GridLineBrush));
    public static readonly StyledProperty<IBrush?> HeaderBackgroundProperty = AvaloniaProperty.Register<DataGridView, IBrush?>(nameof(HeaderBackground));
    public static readonly StyledProperty<IBrush?> HeaderForegroundProperty = AvaloniaProperty.Register<DataGridView, IBrush?>(nameof(HeaderForeground));
    public static readonly StyledProperty<IBrush?> NullForegroundProperty = AvaloniaProperty.Register<DataGridView, IBrush?>(nameof(NullForeground));
    public static readonly StyledProperty<IBrush?> ModifiedCellBackgroundProperty = AvaloniaProperty.Register<DataGridView, IBrush?>(nameof(ModifiedCellBackground));
    public static readonly StyledProperty<IBrush?> InsertedRowBackgroundProperty = AvaloniaProperty.Register<DataGridView, IBrush?>(nameof(InsertedRowBackground));
    public static readonly StyledProperty<IBrush?> DeletedRowBackgroundProperty = AvaloniaProperty.Register<DataGridView, IBrush?>(nameof(DeletedRowBackground));
    public static readonly StyledProperty<bool> ShowVerticalGridLinesProperty = AvaloniaProperty.Register<DataGridView, bool>(nameof(ShowVerticalGridLines), true);
    public static readonly StyledProperty<bool> ShowHorizontalGridLinesProperty = AvaloniaProperty.Register<DataGridView, bool>(nameof(ShowHorizontalGridLines));

    public static readonly StyledProperty<IBrush?> ForegroundProperty = Avalonia.Controls.Documents.TextElement.ForegroundProperty.AddOwner<DataGridView>();
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    public IBrush? RowBackground { get => GetValue(RowBackgroundProperty); set => SetValue(RowBackgroundProperty, value); }
    public IBrush? AlternateRowBackground { get => GetValue(AlternateRowBackgroundProperty); set => SetValue(AlternateRowBackgroundProperty, value); }
    public IBrush? HoverRowBackground { get => GetValue(HoverRowBackgroundProperty); set => SetValue(HoverRowBackgroundProperty, value); }
    public IBrush? SelectionBackground { get => GetValue(SelectionBackgroundProperty); set => SetValue(SelectionBackgroundProperty, value); }
    public IBrush? CurrentCellBorderBrush { get => GetValue(CurrentCellBorderBrushProperty); set => SetValue(CurrentCellBorderBrushProperty, value); }
    public IBrush? GridLineBrush { get => GetValue(GridLineBrushProperty); set => SetValue(GridLineBrushProperty, value); }
    public IBrush? HeaderBackground { get => GetValue(HeaderBackgroundProperty); set => SetValue(HeaderBackgroundProperty, value); }
    public IBrush? HeaderForeground { get => GetValue(HeaderForegroundProperty); set => SetValue(HeaderForegroundProperty, value); }
    public IBrush? NullForeground { get => GetValue(NullForegroundProperty); set => SetValue(NullForegroundProperty, value); }
    public IBrush? ModifiedCellBackground { get => GetValue(ModifiedCellBackgroundProperty); set => SetValue(ModifiedCellBackgroundProperty, value); }
    public IBrush? InsertedRowBackground { get => GetValue(InsertedRowBackgroundProperty); set => SetValue(InsertedRowBackgroundProperty, value); }
    public IBrush? DeletedRowBackground { get => GetValue(DeletedRowBackgroundProperty); set => SetValue(DeletedRowBackgroundProperty, value); }
    public bool ShowVerticalGridLines { get => GetValue(ShowVerticalGridLinesProperty); set => SetValue(ShowVerticalGridLinesProperty, value); }
    public bool ShowHorizontalGridLines { get => GetValue(ShowHorizontalGridLinesProperty); set => SetValue(ShowHorizontalGridLinesProperty, value); }

    private readonly GridCanvas _canvas;
    // AllowAutoHide: the app's thin, grow-on-hover bars (Styles/ScrollBarStyles), as in NideaAvalonia's DataGrid
    private readonly ScrollBar _vScroll = new() { Orientation = Orientation.Vertical, AllowAutoHide = true };
    private readonly ScrollBar _hScroll = new() { Orientation = Orientation.Horizontal, AllowAutoHide = true };
    private readonly TextBox _editor = new() { IsVisible = false, BorderThickness = new Thickness(1), Padding = new Thickness(3, 0), MinHeight = 0, VerticalContentAlignment = VerticalAlignment.Center };

    public DataGridView()
    {
        ColumnDefinitions = [with("*,Auto")];
        RowDefinitions = [with("*,Auto")];
        _canvas = new GridCanvas(this);
        Children.Add(_canvas);
        Children.Add(_editor);
        SetColumn(_vScroll, 1);
        SetRow(_hScroll, 1);
        Children.Add(_vScroll);
        Children.Add(_hScroll);
        _vScroll.Scroll += (_, _) => { _canvas.VerticalOffset = _vScroll.Value; _canvas.InvalidateVisual(); PlaceEditor(); };
        _hScroll.Scroll += (_, _) => { _canvas.HorizontalOffset = _hScroll.Value; _canvas.InvalidateVisual(); PlaceEditor(); };
        _editor.KeyDown += OnEditorKeyDown;
        _editor.LostFocus += (_, _) => { if (_editor.IsVisible) CommitEdit(); };
        Focusable = true;
        ClipToBounds = true;
    }

    public IGridSource? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public double CellFontSize
    {
        get => GetValue(CellFontSizeProperty);
        set => SetValue(CellFontSizeProperty, value);
    }

    /// <summary>The current cell (row, column), -1 when none.</summary>
    public int CurrentRow => _canvas.CurrentRow;
    public int CurrentColumn => _canvas.CurrentColumn;

    /// <summary>The selected rectangle (inclusive), or the current cell.</summary>
    public (int Row1, int Col1, int Row2, int Col2) Selection => _canvas.SelectionRect;

    /// <summary>The selected rows (whole range of rows touched by the selection).</summary>
    public IEnumerable<int> SelectedRows
    {
        get
        {
            var (r1, _, r2, _) = Selection;
            if (r1 < 0) yield break;
            for (var r = r1; r <= r2; r++) yield return r;
        }
    }

    public event Action? CurrentCellChanged;

    /// <summary>The user started editing a cell that can't be edited in place (<see cref="IGridSource.CanEditInCell"/>).</summary>
    public event Action? EditInWindow;

    internal void RaiseCurrentCellChanged() => CurrentCellChanged?.Invoke();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty)
        {
            if (change.OldValue is IGridSource old) old.Changed -= OnSourceChanged;
            if (change.NewValue is IGridSource src) src.Changed += OnSourceChanged;
            CancelEdit();
            _canvas.Reset();
            UpdateScrollBars();
        }
        else if (change.Property == CellFontSizeProperty || change.Property == CellFontFamilyProperty)
        {
            _canvas.Reset();
            UpdateScrollBars();
        }
        else if (change.Property.OwnerType == typeof(DataGridView))
            _canvas.InvalidateVisual();   // a look changed (theme switch, style)
    }

    private void OnSourceChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            _canvas.ClampCurrent();
            UpdateScrollBars();
            _canvas.InvalidateVisual();
        });
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);
        UpdateScrollBars();
        PlaceEditor();
        return size;
    }

    /// <summary>
    /// Empty space to scroll to after the last column, so its resize edge can be grabbed: the vertical bar grows
    /// 8 px over the cells on hover (Styles/ScrollBarStyles), and the edge itself is 4 px either side.
    /// </summary>
    private const double EndSpace = 20;

    internal void UpdateScrollBars()
    {
        var viewW = Math.Max(0, _canvas.Bounds.Width - _canvas.RowHeaderWidth);
        var viewH = Math.Max(0, _canvas.Bounds.Height - _canvas.HeaderHeight);
        var contentW = _canvas.ContentWidth is > 0 and var w ? w + EndSpace : 0;
        var contentH = _canvas.ContentHeight;
        _hScroll.Maximum = Math.Max(0, contentW - viewW);
        _hScroll.ViewportSize = viewW;
        _hScroll.LargeChange = viewW;
        _hScroll.SmallChange = 40;
        _hScroll.IsVisible = contentW > viewW + 0.5;
        _vScroll.Maximum = Math.Max(0, contentH - viewH);
        _vScroll.ViewportSize = viewH;
        _vScroll.LargeChange = Math.Max(_canvas.RowHeight, viewH - _canvas.RowHeight);
        _vScroll.SmallChange = _canvas.RowHeight * 3;
        _vScroll.IsVisible = contentH > viewH + 0.5;
        if (_canvas.VerticalOffset > _vScroll.Maximum) _canvas.VerticalOffset = _vScroll.Maximum;
        if (_canvas.HorizontalOffset > _hScroll.Maximum) _canvas.HorizontalOffset = _hScroll.Maximum;
        _vScroll.Value = _canvas.VerticalOffset;
        _hScroll.Value = _canvas.HorizontalOffset;
    }

    internal void ScrollBy(double dx, double dy)
    {
        _canvas.HorizontalOffset = Math.Clamp(_canvas.HorizontalOffset + dx, 0, _hScroll.Maximum);
        _canvas.VerticalOffset = Math.Clamp(_canvas.VerticalOffset + dy, 0, _vScroll.Maximum);
        _hScroll.Value = _canvas.HorizontalOffset;
        _vScroll.Value = _canvas.VerticalOffset;
        _canvas.InvalidateVisual();
        PlaceEditor();
    }

    internal void ScrollTo(double x, double y)
    {
        _canvas.HorizontalOffset = Math.Clamp(x, 0, _hScroll.Maximum);
        _canvas.VerticalOffset = Math.Clamp(y, 0, _vScroll.Maximum);
        _hScroll.Value = _canvas.HorizontalOffset;
        _vScroll.Value = _canvas.VerticalOffset;
        _canvas.InvalidateVisual();
        PlaceEditor();
    }

    // ------------------------------------------------------------------ editing

    public bool IsEditing => _editor.IsVisible;

    // the cell being edited: the record, not its row number, which a sort or filter may change meanwhile
    private object? _editKey;
    private int _editColumn;

    public void BeginEdit(string? initialText = null)
    {
        var src = Source;
        if (src is null || !src.CanEdit || CurrentRow < 0 || CurrentColumn < 0) return;
        if (src.GetRowState(CurrentRow) == GridRowState.Deleted) return;
        _canvas.EnsureVisible(CurrentRow, CurrentColumn);
        if (!src.CanEditInCell(CurrentRow, CurrentColumn))
        {
            // once the click or key that asked for it is over
            Dispatcher.UIThread.Post(() => EditInWindow?.Invoke(), DispatcherPriority.Background);
            return;
        }
        _editKey = src.RowKey(CurrentRow);
        _editColumn = CurrentColumn;
        var value = src.GetValue(CurrentRow, CurrentColumn);
        _editor.Text = initialText ?? (value is null ? "" : src.FormatValue(value));
        _editor.FontSize = CellFontSize;
        if (CellFontFamily is { } cff) _editor.FontFamily = cff;
        _editor.IsVisible = true;
        PlaceEditor();
        _editor.Focus();
        if (initialText is null) _editor.SelectAll();
        else _editor.CaretIndex = _editor.Text?.Length ?? 0;
    }

    public void CommitEdit()
    {
        if (!_editor.IsVisible) return;
        var src = Source;
        _editor.IsVisible = false;
        if (src is not null && EditedRow(src) is var row and >= 0)
        {
            if (row != CurrentRow) _canvas.SetCurrent(row, _editColumn, extend: false);
            var old = src.GetValue(row, _editColumn);
            var text = _editor.Text ?? "";
            // a NULL cell left empty stays NULL: opening it and leaving isn't an edit ('' can be set in View Value)
            if (text != (old is null ? "" : src.FormatValue(old)))
                src.TrySetValue(row, _editColumn, text);
        }
        _editKey = null;
        _canvas.InvalidateVisual();
        Focus();
    }

    /// <summary>Where the record being edited is now, or -1 if it's no longer shown.</summary>
    private int EditedRow(IGridSource src)
    {
        if (_editKey is null) return -1;
        if (CurrentRow >= 0 && CurrentRow < src.RowCount && _editKey.Equals(src.RowKey(CurrentRow))) return CurrentRow;
        for (var r = 0; r < src.RowCount; r++)
            if (_editKey.Equals(src.RowKey(r))) return r;
        return -1;
    }

    public void CancelEdit()
    {
        if (!_editor.IsVisible) return;
        _editor.IsVisible = false;
        Focus();
    }

    /// <summary>Sets the current cell to NULL.</summary>
    public void SetCurrentNull()
    {
        if (Source is { CanEdit: true } src && CurrentRow >= 0 && CurrentColumn >= 0)
        {
            src.TrySetValue(CurrentRow, CurrentColumn, null);
            _canvas.InvalidateVisual();
        }
    }

    private void PlaceEditor()
    {
        if (!_editor.IsVisible) return;
        var rect = _canvas.CellRect(CurrentRow, CurrentColumn);
        _editor.Margin = new Thickness(rect.X, rect.Y, 0, 0);
        _editor.Width = Math.Max(40, rect.Width + 1);
        _editor.Height = rect.Height + 1;
        _editor.HorizontalAlignment = HorizontalAlignment.Left;
        _editor.VerticalAlignment = VerticalAlignment.Top;
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when !e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                CommitEdit();
                _canvas.MoveCurrent(1, 0, false);
                e.Handled = true;
                break;
            case Key.Tab:
                CommitEdit();
                _canvas.MoveCurrent(0, e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1, false);
                e.Handled = true;
                break;
            case Key.Escape:
                CancelEdit();
                e.Handled = true;
                break;
        }
    }

    // ------------------------------------------------------------------ copy

    /// <summary>
    /// The selection as tab-separated text (with a header line if <paramref name="withHeaders"/>), as spreadsheets
    /// paste it: a value with a tab, line break or quote goes in quotes (inner quotes doubled), so it stays one cell;
    /// blobs as their content (text, or hex), not the grid's "BLOB 1.2 KiB".
    /// </summary>
    public string SelectionAsText(bool withHeaders = false)
    {
        var src = Source;
        var (r1, c1, r2, c2) = Selection;
        if (src is null || r1 < 0) return "";
        var sb = new StringBuilder();
        if (withHeaders)
        {
            for (var c = c1; c <= c2; c++) { if (c > c1) sb.Append('\t'); sb.Append(Cell(src.ColumnHeader(c))); }
            sb.Append('\n');
        }
        for (var r = r1; r <= r2; r++)
        {
            for (var c = c1; c <= c2; c++)
            {
                if (c > c1) sb.Append('\t');
                var v = src.GetValue(r, c);
                sb.Append(v is null ? "NULL" : Cell(v is byte[] ? Services.ValueFormatter.FormatFull(v) : src.FormatValue(v)));
            }
            if (r < r2) sb.Append('\n');
        }
        return sb.ToString();
    }

    private static string Cell(string s) =>
        s.AsSpan().IndexOfAny('\t', '\n', '\r') >= 0 || s.StartsWith('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    public async Task CopyAsync(bool withHeaders = false)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(SelectionAsText(withHeaders));
    }

    public void SelectAll() => _canvas.SelectAll();

    public void SelectCell(int row, int column) => _canvas.SetCurrent(row, column, extend: false);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!IsEditing) _canvas.HandleKey(e);
        base.OnKeyDown(e);
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (!IsEditing && !string.IsNullOrEmpty(e.Text) && !char.IsControl(e.Text[0]) && Source is { CanEdit: true })
        {
            BeginEdit(e.Text);
            e.Handled = true;
        }
    }

    // ================================================================== the drawing surface

    private sealed class GridCanvas : Control
    {
        private readonly DataGridView _owner;
        private double[] _widths = [];
        private double[] _lefts = [];   // column x positions (content coordinates)
        private Typeface _typeface;
        private Typeface _italic;
        private double _fontSize;
        private readonly Dictionary<(string, bool, bool), FormattedText> _textCache = [];
        private readonly List<GridSort> _sort = [];
        private int _anchorRow = -1, _anchorCol = -1;
        private bool _dragging;
        private int _resizeColumn = -1;
        private double _resizeStartX, _resizeStartWidth;
        private const double CellPadding = 6;

        public GridCanvas(DataGridView owner)
        {
            _owner = owner;
            ClipToBounds = true;
            Focusable = false;
            Reset();
        }

        public double VerticalOffset { get; set; }
        public double HorizontalOffset { get; set; }
        public int CurrentRow { get; private set; } = -1;
        public int CurrentColumn { get; private set; } = -1;
        public double RowHeight { get; private set; } = 22;
        public double HeaderHeight => RowHeight + 2;
        public double RowHeaderWidth { get; private set; } = 40;

        public double ContentWidth => _lefts.Length == 0 ? 0 : _lefts[^1] + _widths[^1];
        public double ContentHeight => (_owner.Source?.RowCount ?? 0) * RowHeight;

        public (int, int, int, int) SelectionRect
        {
            get
            {
                if (CurrentRow < 0) return (-1, -1, -1, -1);
                var ar = _anchorRow < 0 ? CurrentRow : _anchorRow;
                var ac = _anchorCol < 0 ? CurrentColumn : _anchorCol;
                return (Math.Min(ar, CurrentRow), Math.Min(ac, CurrentColumn), Math.Max(ar, CurrentRow), Math.Max(ac, CurrentColumn));
            }
        }

        private int _hoverRow = -1;

        public void Reset()
        {
            _fontSize = _owner.CellFontSize;
            var family = _owner.CellFontFamily
                         ?? (_owner.TryFindResource("ContentControlThemeFontFamily", out var f) && f is FontFamily ff ? ff : FontFamily.Default);
            _typeface = new Typeface(family);
            _italic = new Typeface(family, FontStyle.Italic);
            _textCache.Clear();
            RowHeight = Math.Ceiling(_fontSize * 1.75);
            _sort.Clear();
            VerticalOffset = HorizontalOffset = 0;
            CurrentRow = CurrentColumn = -1;
            _anchorRow = _anchorCol = -1;
            MeasureColumns();
            if (_owner.Source is { RowCount: > 0, ColumnCount: > 0 })
            {
                CurrentRow = 0;
                CurrentColumn = 0;
            }
            InvalidateVisual();
        }

        public void ClampCurrent()
        {
            var src = _owner.Source;
            if (src is null) return;
            if (_widths.Length != src.ColumnCount) MeasureColumns();
            RowHeaderWidth = Math.Max(40, Measure(src.RowCount.ToString(CultureInfo.InvariantCulture), false, false).Width + CellPadding * 2);
            if (CurrentRow >= src.RowCount) CurrentRow = src.RowCount - 1;
            if (_anchorRow >= src.RowCount) _anchorRow = src.RowCount - 1;
            if (CurrentRow < 0 && src.RowCount > 0 && src.ColumnCount > 0) { CurrentRow = 0; CurrentColumn = 0; }
        }

        private void MeasureColumns()
        {
            var src = _owner.Source;
            var n = src?.ColumnCount ?? 0;
            _widths = new double[n];
            _lefts = new double[n];
            if (src is null) return;
            RowHeaderWidth = Math.Max(40, Measure(src.RowCount.ToString(CultureInfo.InvariantCulture), false, false).Width + CellPadding * 2);
            var sample = Math.Min(src.RowCount, 300);
            for (var c = 0; c < n; c++)
            {
                var w = Measure(src.ColumnHeader(c), true, false).Width + CellPadding * 2 + 14;
                for (var r = 0; r < sample; r++)
                {
                    var v = src.GetValue(r, c);
                    var text = v is null ? "NULL" : OneLine(src.FormatValue(v));
                    if (text.Length * _fontSize * 0.62 + CellPadding * 2 < w) continue;   // clearly narrower: skip measuring
                    w = Math.Max(w, Measure(text, false, v is null).Width + CellPadding * 2);
                    if (w > 360) break;
                }
                _widths[c] = src.SavedColumnWidth(c) ?? Math.Clamp(Math.Ceiling(w), 40, 360);
            }
            Relayout();
        }

        private void Relayout()
        {
            double x = 0;
            for (var c = 0; c < _widths.Length; c++)
            {
                _lefts[c] = x;
                x += _widths[c];
            }
        }

        private static string OneLine(string s)
        {
            // one line, at most 200 characters on screen
            var nl = s.AsSpan().IndexOfAny('\r', '\n');
            if (nl >= 0) s = s[..nl] + " …";
            return s.Length > 200 ? s[..200] + "…" : s;
        }

        private FormattedText Measure(string text, bool bold, bool italic)
        {
            var key = (text, bold, italic);
            if (_textCache.TryGetValue(key, out var ft)) return ft;
            if (_textCache.Count > 20000) _textCache.Clear();
            var tf = italic ? _italic : bold ? new Typeface(_typeface.FontFamily, weight: FontWeight.SemiBold) : _typeface;
            ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, _fontSize, null);
            _textCache[key] = ft;
            return ft;
        }

        public Rect CellRect(int row, int col)
        {
            if (row < 0 || col < 0 || col >= _lefts.Length) return default;
            var x = RowHeaderWidth + _lefts[col] - HorizontalOffset;
            var y = HeaderHeight + row * RowHeight - VerticalOffset;
            return new Rect(x, y, _widths[col], RowHeight);
        }

        public override void Render(DrawingContext ctx)
        {
            var src = _owner.Source;
            var bounds = Bounds;
            ctx.FillRectangle(_owner.Background ?? Brushes.Transparent, new Rect(bounds.Size));
            if (src is null) return;

            var o = _owner;
            var fg = o.Foreground ?? Brushes.Black;
            var rowBgBrush = o.RowBackground;
            var alt = o.AlternateRowBackground;
            var hover = o.HoverRowBackground;
            var line = new Pen(o.GridLineBrush ?? Brushes.LightGray, 1);
            var headerBg = o.HeaderBackground ?? Brushes.LightGray;
            var headerFg = o.HeaderForeground ?? fg;
            var selBg = o.SelectionBackground ?? Brushes.LightBlue;
            var current = new Pen(o.CurrentCellBorderBrush ?? Brushes.Blue, 1.5);
            var nullFg = o.NullForeground ?? Brushes.Gray;
            var modBg = o.ModifiedCellBackground ?? Brushes.LightYellow;
            var insBg = o.InsertedRowBackground ?? Brushes.LightGreen;
            var delBg = o.DeletedRowBackground ?? Brushes.MistyRose;
            var muted = nullFg;
            var vLines = o.ShowVerticalGridLines;
            var hLines = o.ShowHorizontalGridLines;

            var rowCount = src.RowCount;
            var firstRow = Math.Max(0, (int)(VerticalOffset / RowHeight));
            var lastRow = Math.Min(rowCount - 1, (int)((VerticalOffset + bounds.Height - HeaderHeight) / RowHeight));
            var (s1r, s1c, s2r, s2c) = SelectionRect;
            var firstCol = FirstVisibleColumn();
            var dataLeft = RowHeaderWidth;
            var dataTop = HeaderHeight;

            // rows
            using (ctx.PushClip(new Rect(dataLeft, dataTop, Math.Max(0, bounds.Width - dataLeft), Math.Max(0, bounds.Height - dataTop))))
            {
                for (var r = firstRow; r <= lastRow; r++)
                {
                    var y = dataTop + r * RowHeight - VerticalOffset;
                    var state = src.GetRowState(r);
                    // whole rows only: inserted / deleted, the hover row, else the alternating stripe
                    var rowBg = state switch
                    {
                        GridRowState.Inserted => insBg,
                        GridRowState.Deleted => delBg,
                        _ when r == _hoverRow => hover ?? (r % 2 == 1 ? alt : rowBgBrush),
                        _ => r % 2 == 1 ? alt : rowBgBrush,
                    };
                    if (rowBg is not null) ctx.FillRectangle(rowBg, new Rect(dataLeft, y, bounds.Width, RowHeight));

                    for (var c = firstCol; c < _widths.Length; c++)
                    {
                        var x = dataLeft + _lefts[c] - HorizontalOffset;
                        if (x > bounds.Width) break;
                        var cell = new Rect(x, y, _widths[c], RowHeight);
                        var selected = r >= s1r && r <= s2r && c >= s1c && c <= s2c;
                        var value = src.GetValue(r, c);
                        if (selected) ctx.FillRectangle(selBg, cell);
                        else if (state == GridRowState.Modified && src.IsCellModified(r, c)) ctx.FillRectangle(modBg, cell);

                        var text = value is null ? "NULL" : OneLine(src.FormatValue(value));
                        var ft = Measure(text, false, value is null);
                        ft.SetForegroundBrush(value is null ? nullFg : fg);
                        var tx = src.IsRightAligned(c) && value is not null ? cell.Right - CellPadding - ft.Width : cell.X + CellPadding;
                        using (ctx.PushClip(cell.Deflate(new Thickness(2, 0))))
                            ctx.DrawText(ft, new Point(tx, y + (RowHeight - ft.Height) / 2));
                        if (state == GridRowState.Deleted)
                            ctx.DrawLine(new Pen(fg, 1), new Point(cell.X + 2, y + RowHeight / 2), new Point(cell.Right - 2, y + RowHeight / 2));
                        if (vLines) ctx.DrawLine(line, new Point(cell.Right - 0.5, y), new Point(cell.Right - 0.5, y + RowHeight));
                    }
                    if (hLines)
                        ctx.DrawLine(line, new Point(dataLeft, y + RowHeight - 0.5), new Point(Math.Min(bounds.Width, dataLeft + ContentWidth - HorizontalOffset), y + RowHeight - 0.5));
                }

                if (CurrentRow >= firstRow && CurrentRow <= lastRow && CurrentColumn >= 0 && _owner.IsKeyboardFocusWithin)
                    ctx.DrawRectangle(null, current, CellRect(CurrentRow, CurrentColumn).Deflate(1));
            }

            // header
            ctx.FillRectangle(headerBg, new Rect(0, 0, bounds.Width, HeaderHeight));
            using (ctx.PushClip(new Rect(dataLeft, 0, Math.Max(0, bounds.Width - dataLeft), HeaderHeight)))
            {
                for (var c = firstCol; c < _widths.Length; c++)
                {
                    var x = dataLeft + _lefts[c] - HorizontalOffset;
                    if (x > bounds.Width) break;
                    var cell = new Rect(x, 0, _widths[c], HeaderHeight);
                    if (c >= s1c && c <= s2c && s1r >= 0) ctx.FillRectangle(selBg, cell);
                    var ft = Measure(src.ColumnHeader(c), true, false);
                    ft.SetForegroundBrush(headerFg);
                    var sorted = _sort.FindIndex(s => s.Column == c);
                    // sorted by several columns: each arrow has its place in the order beside it
                    FormattedText? place = null;
                    if (sorted >= 0 && _sort.Count > 1)
                    {
                        place = new FormattedText((sorted + 1).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, _fontSize * 0.8, muted);
                        ctx.DrawText(place, new Point(cell.Right - 3 - place.Width, (HeaderHeight - place.Height) / 2));
                    }
                    var placeWidth = place is null ? 0 : place.Width + 1;
                    using (ctx.PushClip(cell.Deflate(new Thickness(2, 0, 14 + placeWidth, 0))))
                        ctx.DrawText(ft, new Point(cell.X + CellPadding, (HeaderHeight - ft.Height) / 2));
                    if (sorted >= 0)
                    {
                        var cx = cell.Right - 9 - placeWidth;
                        var cy = HeaderHeight / 2;
                        var geo = new StreamGeometry();
                        using (var g = geo.Open())
                        {
                            var d = _sort[sorted].Direction > 0 ? -1 : 1;
                            g.BeginFigure(new Point(cx - 4, cy - 2 * d), true);
                            g.LineTo(new Point(cx + 4, cy - 2 * d));
                            g.LineTo(new Point(cx, cy + 3 * d));
                            g.EndFigure(true);
                        }
                        ctx.DrawGeometry(muted, null, geo);
                    }
                    ctx.DrawLine(line, new Point(cell.Right - 0.5, 0), new Point(cell.Right - 0.5, HeaderHeight));
                }
            }
            ctx.DrawLine(line, new Point(0, HeaderHeight - 0.5), new Point(bounds.Width, HeaderHeight - 0.5));

            // row numbers
            ctx.FillRectangle(headerBg, new Rect(0, dataTop, RowHeaderWidth, bounds.Height));
            using (ctx.PushClip(new Rect(0, dataTop, RowHeaderWidth, Math.Max(0, bounds.Height - dataTop))))
            {
                for (var r = firstRow; r <= lastRow; r++)
                {
                    var y = dataTop + r * RowHeight - VerticalOffset;
                    if (r >= s1r && r <= s2r) ctx.FillRectangle(selBg, new Rect(0, y, RowHeaderWidth, RowHeight));
                    var state = src.GetRowState(r);
                    var label = state switch { GridRowState.Inserted => "*", _ => (r + 1).ToString(CultureInfo.InvariantCulture) };
                    var ft = Measure(label, false, false);
                    ft.SetForegroundBrush(muted);
                    ctx.DrawText(ft, new Point(RowHeaderWidth - CellPadding - ft.Width, y + (RowHeight - ft.Height) / 2));
                }
            }
            ctx.DrawLine(line, new Point(RowHeaderWidth - 0.5, 0), new Point(RowHeaderWidth - 0.5, bounds.Height));

            if (rowCount == 0 && src.ColumnCount > 0)
            {
                var ft = Measure("No rows", false, true);
                ft.SetForegroundBrush(muted);
                ctx.DrawText(ft, new Point(RowHeaderWidth + CellPadding, HeaderHeight + 6));
            }
        }

        private int FirstVisibleColumn()
        {
            // binary search for the column at HorizontalOffset
            int lo = 0, hi = _lefts.Length - 1, ans = 0;
            while (lo <= hi)
            {
                var mid = (lo + hi) / 2;
                if (_lefts[mid] <= HorizontalOffset) { ans = mid; lo = mid + 1; }
                else hi = mid - 1;
            }
            return ans;
        }

        // ------------------------------------------------------------------ hit testing

        private (int Row, int Col, bool InHeader, bool InRowHeader) HitTest(Point p)
        {
            var inHeader = p.Y < HeaderHeight;
            var inRowHeader = p.X < RowHeaderWidth;
            var row = inHeader ? -1 : (int)Math.Floor((p.Y - HeaderHeight + VerticalOffset) / RowHeight);
            var col = -1;
            if (!inRowHeader)
            {
                var x = p.X - RowHeaderWidth + HorizontalOffset;
                for (var c = FirstVisibleColumn(); c < _lefts.Length; c++)
                {
                    if (x >= _lefts[c] && x < _lefts[c] + _widths[c]) { col = c; break; }
                    if (_lefts[c] > x) break;
                }
            }
            var src = _owner.Source;
            if (src is not null && row >= src.RowCount) row = -2;   // below the last row
            return (row, col, inHeader, inRowHeader);
        }

        private int ResizeEdgeAt(Point p)
        {
            if (p.Y >= HeaderHeight) return -1;
            var x = p.X - RowHeaderWidth + HorizontalOffset;
            for (var c = 0; c < _lefts.Length; c++)
            {
                var right = _lefts[c] + _widths[c];
                if (Math.Abs(x - right) <= 4) return c;
            }
            return -1;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var src = _owner.Source;
            if (src is null) return;
            if (_owner.IsEditing) _owner.CommitEdit();
            _owner.Focus();
            var p = e.GetPosition(this);
            var props = e.GetCurrentPoint(this).Properties;

            var edge = ResizeEdgeAt(p);
            if (edge >= 0 && props.IsLeftButtonPressed)
            {
                if (e.ClickCount == 2)
                {
                    FitColumn(edge);
                    return;
                }
                _resizeColumn = edge;
                _resizeStartX = p.X;
                _resizeStartWidth = _widths[edge];
                e.Pointer.Capture(this);
                return;
            }

            var (row, col, inHeader, inRowHeader) = HitTest(p);
            if (inHeader && col >= 0 && props.IsLeftButtonPressed)
            {
                if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
                {
                    // select the whole column
                    _anchorRow = 0; _anchorCol = col;
                    SetCurrentRaw(Math.Max(0, src.RowCount - 1), col);
                }
                else
                {
                    // ascending, descending, off: for this column alone, or (Shift) keeping the others
                    var at = _sort.FindIndex(s => s.Column == col);
                    if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift) && (at < 0 || _sort.Count > 1))
                    {
                        _sort.Clear();
                        at = -1;
                    }
                    if (at < 0) _sort.Add(new GridSort(col, 1));
                    else if (_sort[at].Direction > 0) _sort[at] = new GridSort(col, -1);
                    else _sort.RemoveAt(at);
                    src.Sort([.. _sort]);
                }
                InvalidateVisual();
                return;
            }
            if (inHeader && inRowHeader)
            {
                SelectAll();
                return;
            }
            if (row < 0) return;
            var extend = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            if (props.IsRightButtonPressed)
            {
                // keep a selection the click falls inside
                var (r1, c1, r2, c2) = SelectionRect;
                if (row >= r1 && row <= r2 && (inRowHeader || (col >= c1 && col <= c2))) return;
            }
            if (inRowHeader)
            {
                if (!extend) { _anchorRow = row; _anchorCol = 0; }
                SetCurrentRaw(row, Math.Max(0, src.ColumnCount - 1));
                if (!extend) _anchorCol = 0;
                InvalidateVisual();
                _owner.RaiseCurrentCellChanged();
                _dragging = true;
                e.Pointer.Capture(this);
                return;
            }
            if (col < 0) return;
            if (e.ClickCount == 2 && props.IsLeftButtonPressed)
            {
                SetCurrent(row, col, false);
                _owner.BeginEdit();
                return;
            }
            SetCurrent(row, col, extend);
            if (props.IsLeftButtonPressed)
            {
                _dragging = true;
                e.Pointer.Capture(this);
            }
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var p = e.GetPosition(this);
            if (_resizeColumn >= 0)
            {
                _widths[_resizeColumn] = Math.Max(24, _resizeStartWidth + p.X - _resizeStartX);
                Relayout();
                _owner.UpdateScrollBars();
                InvalidateVisual();
                return;
            }
            Cursor = ResizeEdgeAt(p) >= 0 ? new Cursor(StandardCursorType.SizeWestEast) : Cursor.Default;
            var hoverRow = p.Y >= HeaderHeight ? HitTest(p).Row : -1;
            if (hoverRow != _hoverRow)
            {
                _hoverRow = hoverRow;
                InvalidateVisual();
            }
            if (!_dragging) return;
            var (row, col, _, inRowHeader) = HitTest(p);
            var src = _owner.Source;
            if (src is null) return;
            if (row == -2) row = src.RowCount - 1;
            if (row < 0) row = Math.Max(0, (int)(VerticalOffset / RowHeight) - 1);
            if (inRowHeader || _anchorCol == 0 && CurrentColumn == src.ColumnCount - 1 && col < 0) col = src.ColumnCount - 1;
            if (col < 0) col = p.X < RowHeaderWidth ? 0 : src.ColumnCount - 1;
            if (row != CurrentRow || col != CurrentColumn)
            {
                SetCurrentRaw(row, col);
                EnsureVisible(row, col);
                InvalidateVisual();
            }
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (_resizeColumn >= 0 && _widths[_resizeColumn] != _resizeStartWidth) _owner.Source?.ColumnWidthChanged(_resizeColumn, _widths[_resizeColumn]);
            if (_dragging || _resizeColumn >= 0) _owner.RaiseCurrentCellChanged();
            _dragging = false;
            _resizeColumn = -1;
            e.Pointer.Capture(null);
        }

        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            _hoverRow = -1;
            InvalidateVisual();
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            var dx = -e.Delta.X * 40;
            var dy = -e.Delta.Y * RowHeight * 3;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) (dx, dy) = (dy, 0);
            _owner.ScrollBy(dx, dy);
            e.Handled = true;
        }

        private void FitColumn(int c)
        {
            var src = _owner.Source;
            if (src is null) return;
            var w = Measure(src.ColumnHeader(c), true, false).Width + CellPadding * 2 + 14;
            var first = Math.Max(0, (int)(VerticalOffset / RowHeight));
            var last = Math.Min(src.RowCount - 1, first + 200);
            for (var r = first; r <= last; r++)
            {
                var v = src.GetValue(r, c);
                w = Math.Max(w, Measure(v is null ? "NULL" : OneLine(src.FormatValue(v)), false, v is null).Width + CellPadding * 2);
            }
            _widths[c] = Math.Min(Math.Ceiling(w), 1200);
            src.ColumnWidthChanged(c, _widths[c]);
            Relayout();
            _owner.UpdateScrollBars();
            InvalidateVisual();
        }

        // ------------------------------------------------------------------ current cell & keyboard

        private void SetCurrentRaw(int row, int col)
        {
            CurrentRow = row;
            CurrentColumn = col;
        }

        public void SetCurrent(int row, int col, bool extend)
        {
            var src = _owner.Source;
            if (src is null || src.RowCount == 0 || src.ColumnCount == 0) return;
            row = Math.Clamp(row, 0, src.RowCount - 1);
            col = Math.Clamp(col, 0, src.ColumnCount - 1);
            if (!extend)
            {
                _anchorRow = row;
                _anchorCol = col;
            }
            else if (_anchorRow < 0)
            {
                _anchorRow = CurrentRow;
                _anchorCol = CurrentColumn;
            }
            SetCurrentRaw(row, col);
            EnsureVisible(row, col);
            InvalidateVisual();
            _owner.RaiseCurrentCellChanged();
        }

        public void SelectAll()
        {
            var src = _owner.Source;
            if (src is null || src.RowCount == 0 || src.ColumnCount == 0) return;
            _anchorRow = 0;
            _anchorCol = 0;
            SetCurrentRaw(src.RowCount - 1, src.ColumnCount - 1);
            InvalidateVisual();
            _owner.RaiseCurrentCellChanged();
        }

        public void MoveCurrent(int dRow, int dCol, bool extend) => SetCurrent(CurrentRow + dRow, CurrentColumn + dCol, extend);

        public void EnsureVisible(int row, int col)
        {
            var viewH = Bounds.Height - HeaderHeight;
            var viewW = Bounds.Width - RowHeaderWidth;
            var y = row * RowHeight;
            var v = VerticalOffset;
            if (y < v) v = y;
            else if (y + RowHeight > v + viewH) v = y + RowHeight - viewH;
            var h = HorizontalOffset;
            if (col >= 0 && col < _lefts.Length)
            {
                if (_lefts[col] < h) h = _lefts[col];
                else if (_lefts[col] + _widths[col] > h + viewW) h = Math.Min(_lefts[col], _lefts[col] + _widths[col] - viewW);
            }
            if (v != VerticalOffset || h != HorizontalOffset) _owner.ScrollTo(h, v);
        }

        public void HandleKey(KeyEventArgs e)
        {
            var src = _owner.Source;
            if (src is null) return;
            var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
            var page = Math.Max(1, (int)((Bounds.Height - HeaderHeight) / RowHeight) - 1);
            switch (e.Key)
            {
                case Key.Up: MoveCurrent(ctrl ? -CurrentRow : -1, 0, shift); break;
                case Key.Down: MoveCurrent(ctrl ? src.RowCount : 1, 0, shift); break;
                case Key.Left: MoveCurrent(0, ctrl ? -CurrentColumn : -1, shift); break;
                case Key.Right: MoveCurrent(0, ctrl ? src.ColumnCount : 1, shift); break;
                case Key.PageUp: MoveCurrent(-page, 0, shift); break;
                case Key.PageDown: MoveCurrent(page, 0, shift); break;
                case Key.Home: SetCurrent(ctrl ? 0 : CurrentRow, 0, shift); break;
                case Key.End: SetCurrent(ctrl ? src.RowCount - 1 : CurrentRow, src.ColumnCount - 1, shift); break;
                case Key.Tab: MoveCurrent(0, shift ? -1 : 1, false); break;
                case Key.A when ctrl: SelectAll(); break;
                case Key.C when ctrl: _ = _owner.CopyAsync(shift); break;
                case Key.F2 or Key.Enter when src.CanEdit: _owner.BeginEdit(); break;
                default: return;
            }
            e.Handled = true;
        }
    }
}
