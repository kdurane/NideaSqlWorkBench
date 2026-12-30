using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>The SQL Help panel: the server's own help (HELP 'topic'), so it's about the version connected to.</summary>
public sealed partial class SqlHelpViewModel : ObservableObject
{
    private readonly Shell _shell;
    private readonly Stack<string> _back = [];
    private string _shown = "";
    private int _asked;

    public SqlHelpViewModel(Shell shell)
    {
        _shell = shell;
        shell.Help = this;
    }

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    [ObservableProperty]
    public partial string Heading { get; set; } = "SQL Help";

    [ObservableProperty]
    public partial string Text { get; set; } = "Press F1 on a word in the SQL editor, or type a topic above and press Enter (SELECT, DATE_ADD, contents…).";

    [ObservableProperty]
    public partial string? Url { get; set; }

    /// <summary>Topics to choose from, when the search found several.</summary>
    public ObservableCollection<string> Topics { get; } = [];

    /// <summary>Show help for the word at the caret as it moves.</summary>
    [ObservableProperty]
    public partial bool FollowCaret { get; set; }

    [RelayCommand]
    private Task Go() => ShowAsync([Search.Trim()]);

    [RelayCommand]
    private Task OpenTopic(string? topic) => topic is null ? Task.CompletedTask : ShowAsync([topic]);

    [RelayCommand]
    private Task Back()
    {
        if (_back.Count > 0) _back.Pop();   // the one shown
        return _back.TryPop(out var previous) ? ShowAsync([previous]) : Task.CompletedTask;
    }

    [RelayCommand]
    private void OpenUrl()
    {
        if (Url is { } url && Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime { MainWindow: { } w })
            _ = w.Launcher.LaunchUriAsync(new Uri(url));
    }

    /// <summary>Help on the words at the caret: "CREATE TABLE" if that's a topic, else the word itself.</summary>
    public Task ShowForAsync(string text, int caret, bool activate)
    {
        var topics = TopicsAt(text, caret);
        if (activate) _shell.ShowTool(ToolIds.Help);
        return topics.Count == 0 || (!activate && topics[0] == _shown) ? Task.CompletedTask : ShowAsync(topics, quiet: !activate);
    }

    /// <summary>What to look up for a place in a script, the most particular first.</summary>
    public static List<string> TopicsAt(string text, int caret)
    {
        // a window around the caret is enough: only the words next to it count
        var from = Math.Max(0, caret - 200);
        while (from > 0 && SqlLexer.IsWordChar(text[from - 1])) from--;
        var to = Math.Min(text.Length, caret + 200);
        var tokens = SqlLexer.Tokenize(text, from, to - from, SqlLexState.Normal, out _)
            .Where(t => t.Length > 0 && SqlLexer.IsWordChar(text[t.Start]) && !char.IsDigit(text[t.Start])).ToList();
        var at = tokens.FindIndex(t => t.Start <= caret && caret <= t.Start + t.Length);
        if (at < 0) return [];
        string Word(int i) => text.Substring(tokens[i].Start, tokens[i].Length).ToUpperInvariant();
        bool Next(int i) => i + 1 < tokens.Count && string.IsNullOrWhiteSpace(text[(tokens[i].Start + tokens[i].Length)..tokens[i + 1].Start]);
        var topics = new List<string>();
        if (Next(at)) topics.Add($"{Word(at)} {Word(at + 1)}");
        if (at > 0 && Next(at - 1)) topics.Add($"{Word(at - 1)} {Word(at)}");
        topics.Add(Word(at));
        return topics;
    }

    private async Task ShowAsync(IReadOnlyList<string> topics, bool quiet = false)
    {
        if (topics is [""] || topics.Count == 0) return;
        if (_shell.ActiveConnection is not { } conn)
        {
            Text = "Connect to a server first: the help comes from it.";
            return;
        }
        var asked = ++_asked;
        try
        {
            foreach (var topic in topics)
            {
                var r = await conn.Meta.QueryTableAsync("HELP " + SqlQuote.String(topic));
                if (asked != _asked) return;   // something else was asked for since
                if (r.Error is not null) { Text = r.Error; return; }
                if (r.Rows.Count == 0) continue;
                // two shapes: the topic itself (name, description, example), or a list (…, name, is_it_category)
                var isList = r.Columns[^1].Name.Equals("is_it_category", StringComparison.OrdinalIgnoreCase);
                // several words were only a guess: a list for them isn't an answer
                if (isList && topics.Count > 1 && topic != topics[^1]) continue;
                Topics.Clear();
                Url = null;
                Heading = topic;
                _shown = topics[0];
                if (_back.Count == 0 || _back.Peek() != topic) _back.Push(topic);
                if (isList)
                {
                    foreach (var row in r.Rows) Topics.Add(row[^2] as string ?? "");
                    Text = $"{r.Rows.Count} topics:";
                    return;
                }
                var name = r.Rows[0][0] as string ?? topic;
                var body = (r.Rows[0][1] as string ?? "").Trim();
                var example = r.Rows[0].Length > 2 ? (r.Rows[0][2] as string ?? "").Trim() : "";
                Heading = name;
                var at = body.LastIndexOf("URL: ", StringComparison.Ordinal);
                if (at >= 0 && Uri.TryCreate(body[(at + 5)..].Trim(), UriKind.Absolute, out var url) && url.Scheme is "https" or "http") Url = url.AbsoluteUri;
                Text = body + (example.Length > 0 ? "\n\nExample:\n" + example : "");
                return;
            }
            if (quiet) return;
            Topics.Clear();
            Url = null;
            Heading = topics[^1];
            Text = $"The server has no help on {topics[^1]}." + (topics[^1].Contains('%') ? "" : " Try part of the name with a %, like DATE%.");
        }
        catch (Exception e) when (e is MySqlConnector.MySqlException or InvalidOperationException or IOException) { Text = e.Message; }
    }
}
