using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using NideaSqlWorkbench.Core.Connections;

namespace NideaSqlWorkbench.Services;

/// <summary>The user's preferences, saved as settings.json in the app's data folder.</summary>
public sealed partial class AppSettings : ObservableObject
{
    [ObservableProperty]
    public partial string Theme { get; set; } = "Dark";

    public const string DefaultEditorFont = "JetBrains Mono, Cascadia Mono, Consolas, DejaVu Sans Mono, monospace";
    [ObservableProperty]
    public partial string EditorFontFamily { get; set; } = DefaultEditorFont;

    // Text size per area (Settings > Text Sizes): applied live through resources (App.ApplySettings)
    // Font per area (Settings > Fonts); empty: the interface font (the interface's own empty: the theme's)
    [ObservableProperty]
    public partial bool BoldKeywords { get; set; } = true;

    [ObservableProperty]
    public partial string UiFontFamily { get; set; } = "";

    [ObservableProperty]
    public partial string GridFontFamily { get; set; } = "";

    [ObservableProperty]
    public partial string NavigatorFontFamily { get; set; } = "";

    [ObservableProperty]
    public partial string OutputFontFamily { get; set; } = "";

    [ObservableProperty]
    public partial double UiFontSize { get; set; } = 12.5;

    [ObservableProperty]
    public partial double EditorFontSize { get; set; } = 13;

    [ObservableProperty]
    public partial double GridFontSize { get; set; } = 12.5;

    [ObservableProperty]
    public partial double NavigatorFontSize { get; set; } = 12.5;

    [ObservableProperty]
    public partial double OutputFontSize { get; set; } = 12;

    /// <summary>LIMIT added to plain SELECTs in the SQL editor (0 = don't limit).</summary>
    [ObservableProperty]
    public partial int RowLimit { get; set; } = 1000;

    [ObservableProperty]
    public partial bool UpperCaseKeywords { get; set; } = true;

    [ObservableProperty]
    public partial bool ContinueOnError { get; set; }

    [ObservableProperty]
    public partial bool ShowLineNumbers { get; set; } = true;

    [ObservableProperty]
    public partial bool WordWrap { get; set; }

    /// <summary>Open completion automatically while typing (otherwise Ctrl+Space only).</summary>
    [ObservableProperty]
    public partial bool AutoCompletion { get; set; } = true;

    /// <summary>Underline syntax errors while typing (the server parses the statement, without running it).</summary>
    [ObservableProperty]
    public partial bool SyntaxCheck { get; set; } = true;

    /// <summary>Mark the other places the selected word is in.</summary>
    [ObservableProperty]
    public partial bool HighlightSameWord { get; set; } = true;

    /// <summary>Say what a built-in function does when the pointer rests on it (from the server's help).</summary>
    [ObservableProperty]
    public partial bool FunctionHints { get; set; } = true;

    /// <summary>Say what a table, column or routine is when the pointer rests on its name.</summary>
    [ObservableProperty]
    public partial bool HoverDetails { get; set; } = true;

    /// <summary>Marks in the margin to fold statements and blocks away.</summary>
    [ObservableProperty]
    public partial bool CodeFolding { get; set; } = true;

    /// <summary>Refuse UPDATE/DELETE without a WHERE or LIMIT on a key (sql_safe_updates), like Workbench's safe mode.</summary>
    [ObservableProperty]
    public partial bool SafeUpdates { get; set; } = true;

    /// <summary>Ping connections idle this long, so a firewall or the server doesn't drop them (0 = don't).</summary>
    [ObservableProperty]
    public partial int KeepAliveSeconds { get; set; } = 300;

    /// <summary>Save the open query tabs of each connection and reopen them on the next connect.</summary>
    [ObservableProperty]
    public partial bool RestoreTabs { get; set; } = true;

    [ObservableProperty]
    public partial int AutoSaveSeconds { get; set; } = 5;

    /// <summary>Hide information_schema, mysql, performance_schema and sys in the navigator.</summary>
    [ObservableProperty]
    public partial bool HideSystemSchemas { get; set; } = true;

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

    public void Save() => AppPaths.WriteAtomic(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
}
