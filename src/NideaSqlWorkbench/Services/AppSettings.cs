using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using NideaSqlWorkbench.Core.Connections;

namespace NideaSqlWorkbench.Services;

/// <summary>The user's preferences, saved as settings.json in the app's data folder.</summary>
public sealed partial class AppSettings : ObservableObject
{
    [ObservableProperty] private string _theme = "Dark";
    public const string DefaultEditorFont = "JetBrains Mono, Cascadia Mono, Consolas, DejaVu Sans Mono, monospace";
    [ObservableProperty] private string _editorFontFamily = DefaultEditorFont;
    // Text size per area (Settings > Text Sizes): applied live through resources (App.ApplySettings)
    // Font per area (Settings > Fonts); empty: the interface font (the interface's own empty: the theme's)
    [ObservableProperty] private bool _boldKeywords = true;
    [ObservableProperty] private string _uiFontFamily = "";
    [ObservableProperty] private string _gridFontFamily = "";
    [ObservableProperty] private string _navigatorFontFamily = "";
    [ObservableProperty] private string _outputFontFamily = "";
    [ObservableProperty] private double _uiFontSize = 12.5;
    [ObservableProperty] private double _editorFontSize = 13;
    [ObservableProperty] private double _gridFontSize = 12.5;
    [ObservableProperty] private double _navigatorFontSize = 12.5;
    [ObservableProperty] private double _outputFontSize = 12;
    /// <summary>LIMIT added to plain SELECTs in the SQL editor (0 = don't limit).</summary>
    [ObservableProperty] private int _rowLimit = 1000;
    [ObservableProperty] private bool _upperCaseKeywords = true;
    [ObservableProperty] private bool _continueOnError;
    [ObservableProperty] private bool _showLineNumbers = true;
    [ObservableProperty] private bool _wordWrap;
    /// <summary>Open completion automatically while typing (otherwise Ctrl+Space only).</summary>
    [ObservableProperty] private bool _autoCompletion = true;
    /// <summary>Refuse UPDATE/DELETE without a WHERE or LIMIT on a key (sql_safe_updates), like Workbench's safe mode.</summary>
    [ObservableProperty] private bool _safeUpdates;
    /// <summary>Save the open query tabs of each connection and reopen them on the next connect.</summary>
    [ObservableProperty] private bool _restoreTabs = true;
    [ObservableProperty] private int _autoSaveSeconds = 5;
    /// <summary>Hide information_schema, mysql, performance_schema and sys in the navigator.</summary>
    [ObservableProperty] private bool _hideSystemSchemas = true;

    private static string FilePath => AppPaths.File("settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch (JsonException) { }
        return new AppSettings();
    }

    public void Save() => File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
}
