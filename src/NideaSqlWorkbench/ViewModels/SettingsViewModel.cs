using CommunityToolkit.Mvvm.ComponentModel;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>The Settings window: edits AppSettings directly (changes apply as made), saved when the window closes.</summary>
public sealed partial class SettingsViewModel(AppSettings settings) : ObservableObject
{
    public AppSettings Settings { get; } = settings;
    public static string[] Themes { get; } = ["Dark", "Light"];
    public static int[] RowLimits { get; } = [0, 10, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 50000];
    public static double[] FontSizes { get; } = [9, 10, 10.5, 11, 11.5, 12, 12.5, 13, 13.5, 14, 15, 16, 18, 20, 22, 24];

    /// <summary>The fonts installed on this machine, for the font boxes.</summary>
    public static IReadOnlyList<string> InstalledFonts { get; } = LoadFonts();

    private static List<string> LoadFonts()
    {
        try { return Avalonia.Media.FontManager.Current.SystemFonts.Select(f => f.Name).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList(); }
        catch { return []; }
    }

    /// <summary>Fonts and sizes back to how they started.</summary>
    public void ResetTextSizes()
    {
        Settings.UiFontFamily = Settings.GridFontFamily = Settings.NavigatorFontFamily = Settings.OutputFontFamily = "";
        Settings.EditorFontFamily = AppSettings.DefaultEditorFont;
        Settings.UiFontSize = 12.5;
        Settings.EditorFontSize = 13;
        Settings.GridFontSize = 12.5;
        Settings.NavigatorFontSize = 12.5;
        Settings.OutputFontSize = 12;
    }
}
