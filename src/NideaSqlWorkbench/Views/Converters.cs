using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using NideaSqlWorkbench.ViewModels;

namespace NideaSqlWorkbench.Views;

/// <summary>Resource lookups by key (icons and brushes named by view models).</summary>
public sealed class ResourceKeyConverter : IValueConverter
{
    public static readonly ResourceKeyConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string key && Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out var r) ? r : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class OutputStatusIconConverter : IValueConverter
{
    public static readonly OutputStatusIconConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var (icon, brush) = value switch
        {
            OutputStatus.Ok => ("Icon.Ok", "AppSuccessBrush"),
            OutputStatus.Error => ("Icon.Error", "AppErrorBrush"),
            OutputStatus.Warning => ("Icon.Warning", "AppWarningBrush"),
            OutputStatus.Running => ("Icon.Refresh", "AppAccentBrush"),
            _ => ("Icon.Info", "AppMutedForegroundBrush"),
        };
        var key = parameter as string == "brush" ? brush : icon;
        return Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out var r) ? r : null;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class SeverityBrushConverter : IValueConverter
{
    public static readonly SeverityBrushConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        "bad" => new SolidColorBrush(Color.Parse("#C0392B")),
        "medium" => new SolidColorBrush(Color.Parse("#C98A1B")),
        "good" => new SolidColorBrush(Color.Parse("#2E8B57")),
        _ => new SolidColorBrush(Color.Parse("#5A6B7B")),
    };

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public static class BoolConverters2
{
    public static readonly IValueConverter ToFontWeight = new FuncValueConverter<bool, FontWeight>(b => b ? FontWeight.Bold : FontWeight.Normal);
}
