using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace NideaSqlWorkbench.Controls;

/// <summary>A small filled line chart of recent values (Server Status), scaled to its own maximum.</summary>
public sealed class Sparkline : Control
{
    public static readonly StyledProperty<IList<double>?> ValuesProperty =
        AvaloniaProperty.Register<Sparkline, IList<double>?>(nameof(Values));

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<Sparkline, IBrush?>(nameof(Stroke));

    public static readonly StyledProperty<double?> MaximumProperty =
        AvaloniaProperty.Register<Sparkline, double?>(nameof(Maximum));

    public IList<double>? Values { get => GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public IBrush? Stroke { get => GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public double? Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }

    private const int Capacity = 120;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ValuesProperty)
        {
            if (change.OldValue is INotifyCollectionChanged o) o.CollectionChanged -= OnValues;
            if (change.NewValue is INotifyCollectionChanged n) n.CollectionChanged += OnValues;
            InvalidateVisual();
        }
    }

    private void OnValues(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext ctx)
    {
        var b = Bounds;
        var stroke = Stroke ?? Brushes.DodgerBlue;
        if (this.TryFindResource("GridLineBrush", ActualThemeVariant, out var gl) && gl is IBrush grid)
            for (var i = 1; i < 4; i++)
                ctx.DrawLine(new Pen(grid, 1), new Point(0, b.Height * i / 4), new Point(b.Width, b.Height * i / 4));
        var values = Values;
        if (values is null || values.Count < 2) return;
        var max = Maximum ?? Math.Max(1e-9, values.Max() * 1.15);
        var step = b.Width / (Capacity - 1);
        var x0 = b.Width - (values.Count - 1) * step;
        var line = new StreamGeometry();
        var fill = new StreamGeometry();
        using (var g = line.Open())
        using (var f = fill.Open())
        {
            f.BeginFigure(new Point(x0, b.Height), true);
            for (var i = 0; i < values.Count; i++)
            {
                var p = new Point(x0 + i * step, b.Height - Math.Min(1, values[i] / max) * (b.Height - 2) - 1);
                if (i == 0) g.BeginFigure(p, false);
                else g.LineTo(p);
                f.LineTo(p);
            }
            f.LineTo(new Point(x0 + (values.Count - 1) * step, b.Height));
            f.EndFigure(true);
            g.EndFigure(false);
        }
        var fillBrush = stroke is ISolidColorBrush s ? new SolidColorBrush(s.Color, 0.18) : stroke;
        ctx.DrawGeometry(fillBrush, null, fill);
        ctx.DrawGeometry(null, new Pen(stroke, 1.5), line);
    }
}
