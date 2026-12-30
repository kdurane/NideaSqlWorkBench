using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using NideaSqlWorkbench.Core.Db;
using Geometry = NideaSqlWorkbench.Core.Db.Geometry;

namespace NideaSqlWorkbench.Controls;

/// <summary>
/// Draws geometry values to scale (x right, y up, no map projection): drag to move, wheel to zoom, double-click to fit.
/// The row under the pointer is named in the corner.
/// </summary>
public sealed class GeometryMap : Control
{
    public static readonly StyledProperty<IBrush?> ShapeBrushProperty = AvaloniaProperty.Register<GeometryMap, IBrush?>(nameof(ShapeBrush));
    public static readonly StyledProperty<IBrush?> SelectedBrushProperty = AvaloniaProperty.Register<GeometryMap, IBrush?>(nameof(SelectedBrush));
    public static readonly StyledProperty<IBrush?> TextBrushProperty = AvaloniaProperty.Register<GeometryMap, IBrush?>(nameof(TextBrush));
    public static readonly StyledProperty<IBrush?> LineBrushProperty = AvaloniaProperty.Register<GeometryMap, IBrush?>(nameof(LineBrush));
    public IBrush? ShapeBrush { get => GetValue(ShapeBrushProperty); set => SetValue(ShapeBrushProperty, value); }
    public IBrush? SelectedBrush { get => GetValue(SelectedBrushProperty); set => SetValue(SelectedBrushProperty, value); }
    public IBrush? TextBrush { get => GetValue(TextBrushProperty); set => SetValue(TextBrushProperty, value); }
    public IBrush? LineBrush { get => GetValue(LineBrushProperty); set => SetValue(LineBrushProperty, value); }

    private sealed record Shape(int Row, string Label, Geometry Geometry);

    private List<Shape> _shapes = [];
    private Rect _world;
    private double _scale;      // pixels per unit; 0: fit at the next draw
    private Point _centre;      // in the shapes' units
    private Point? _drag;
    private int _hover = -1;
    private Point _pointer;

    public GeometryMap()
    {
        ClipToBounds = true;
        Focusable = true;
        AffectsRender<GeometryMap>(ShapeBrushProperty, SelectedBrushProperty, TextBrushProperty, LineBrushProperty);
    }

    /// <summary>The user clicked a shape: its row.</summary>
    public event Action<int>? RowPicked;

    public void Show(IEnumerable<(int Row, string Label, Geometry Geometry)> shapes)
    {
        _shapes = [.. shapes.Select(s => new Shape(s.Row, s.Label, s.Geometry))];
        double x1 = double.MaxValue, y1 = double.MaxValue, x2 = double.MinValue, y2 = double.MinValue;
        foreach (var (x, y) in _shapes.SelectMany(s => s.Geometry.Simple()).SelectMany(g => g.Rings).SelectMany(r => r))
        {
            if (!double.IsFinite(x) || !double.IsFinite(y)) continue;
            x1 = Math.Min(x1, x); x2 = Math.Max(x2, x);
            y1 = Math.Min(y1, y); y2 = Math.Max(y2, y);
        }
        _world = x1 > x2 ? default : new Rect(x1, y1, x2 - x1, y2 - y1);
        _hover = -1;
        Fit();
    }

    public void Fit()
    {
        _scale = 0;
        InvalidateVisual();
    }

    private Point ToScreen(double x, double y) => new((x - _centre.X) * _scale + Bounds.Width / 2, Bounds.Height / 2 - (y - _centre.Y) * _scale);
    private Point ToWorld(Point p) => new((p.X - Bounds.Width / 2) / _scale + _centre.X, (Bounds.Height / 2 - p.Y) / _scale + _centre.Y);

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));   // so the pointer is noticed everywhere
        if (_shapes.Count == 0 || Bounds.Width < 20 || Bounds.Height < 20) return;
        if (_scale <= 0)
        {
            _centre = _world.Center;
            var w = _world.Width > 0 ? (Bounds.Width - 60) / _world.Width : double.MaxValue;
            var h = _world.Height > 0 ? (Bounds.Height - 60) / _world.Height : double.MaxValue;
            _scale = Math.Min(w, h) is var s and < double.MaxValue and > 0 ? s : 1;
        }
        var normal = ShapeBrush ?? Brushes.SteelBlue;
        var selected = SelectedBrush ?? Brushes.Orange;
        foreach (var s in _shapes.Where(s => s.Row != _hover)) Draw(context, s, normal, 1.2);
        foreach (var s in _shapes.Where(s => s.Row == _hover)) Draw(context, s, selected, 2);

        var text = TextBrush ?? Brushes.Gray;
        Write(context, text, new Point(8, Bounds.Height - 20), string.Create(CultureInfo.InvariantCulture, $"{ToWorld(_pointer).X:0.######}, {ToWorld(_pointer).Y:0.######}"));
        if (_hover >= 0 && _shapes.FirstOrDefault(s => s.Row == _hover) is { } on) Write(context, text, new Point(8, 6), on.Label);
    }

    private static void Write(DrawingContext context, IBrush brush, Point at, string text) =>
        context.DrawText(new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 12, brush), at);

    private void Draw(DrawingContext context, Shape shape, IBrush brush, double width)
    {
        var pen = new Pen(brush, width);
        foreach (var g in shape.Geometry.Simple())
        {
            if (g.Kind == GeometryKind.Point)
            {
                foreach (var (x, y) in g.Rings.SelectMany(r => r)) context.DrawEllipse(brush, null, ToScreen(x, y), 3 + width / 2, 3 + width / 2);
                continue;
            }
            var path = new StreamGeometry();
            using (var c = path.Open())
            {
                c.SetFillRule(FillRule.EvenOdd);   // a polygon's inner rings are holes
                foreach (var ring in g.Rings.Where(r => r.Length > 0))
                {
                    c.BeginFigure(ToScreen(ring[0].X, ring[0].Y), g.Kind == GeometryKind.Polygon);
                    foreach (var (x, y) in ring.Skip(1)) c.LineTo(ToScreen(x, y));
                    c.EndFigure(g.Kind == GeometryKind.Polygon);
                }
            }
            if (g.Kind == GeometryKind.Polygon)
                using (context.PushOpacity(0.25)) context.DrawGeometry(brush, null, path);
            context.DrawGeometry(null, pen, path);
        }
    }

    /// <summary>The shape at a place: inside a polygon, or within a few pixels of a point or line.</summary>
    private int RowAt(Point p)
    {
        if (_scale <= 0) return -1;
        var best = (Row: -1, Distance: 6.0);
        foreach (var s in _shapes)
            foreach (var g in s.Geometry.Simple())
            {
                var inside = false;
                foreach (var ring in g.Rings)
                    for (var i = 0; i < ring.Length; i++)
                    {
                        var a = ToScreen(ring[i].X, ring[i].Y);
                        if (g.Kind == GeometryKind.Point || i + 1 == ring.Length)
                        {
                            if (Distance(p, a, a) is var one && one < best.Distance) best = (s.Row, one);
                            continue;
                        }
                        var b = ToScreen(ring[i + 1].X, ring[i + 1].Y);
                        if (a.Y > p.Y != b.Y > p.Y && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
                        if (Distance(p, a, b) is var d && d < best.Distance) best = (s.Row, d);
                    }
                if (g.Kind == GeometryKind.Polygon && inside && best.Row < 0) best = (s.Row, 5.9);
            }
        return best.Row;
    }

    private static double Distance(Point p, Point a, Point b)
    {
        var d = b - a;
        var len = d.X * d.X + d.Y * d.Y;
        var t = len == 0 ? 0 : Math.Clamp(((p.X - a.X) * d.X + (p.Y - a.Y) * d.Y) / len, 0, 1);
        return Point.Distance(p, new Point(a.X + t * d.X, a.Y + t * d.Y));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (e.ClickCount == 2) { Fit(); return; }
        _drag = e.GetPosition(this);
        if (RowAt(_drag.Value) is var row and >= 0) RowPicked?.Invoke(row);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _pointer = e.GetPosition(this);
        if (_drag is { } from && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && _scale > 0)
        {
            _centre = new Point(_centre.X - (_pointer.X - from.X) / _scale, _centre.Y + (_pointer.Y - from.Y) / _scale);
            _drag = _pointer;
        }
        else _hover = _shapes.Count <= 20_000 ? RowAt(_pointer) : -1;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _drag = null;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_scale <= 0) return;
        var p = e.GetPosition(this);
        var under = ToWorld(p);
        _scale *= Math.Pow(1.25, e.Delta.Y);
        // what's under the pointer stays there
        _centre = new Point(under.X - (p.X - Bounds.Width / 2) / _scale, under.Y - (Bounds.Height / 2 - p.Y) / _scale);
        e.Handled = true;
        InvalidateVisual();
    }
}
