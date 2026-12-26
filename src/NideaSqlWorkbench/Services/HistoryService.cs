using System.Collections.ObjectModel;
using Avalonia.Threading;
using NideaSqlWorkbench.Core.Connections;

namespace NideaSqlWorkbench.Services;

public sealed record HistoryEntry(DateTime Time, string Connection, string Sql)
{
    public string TimeText => Time.ToString("yyyy-MM-dd HH:mm:ss");
    public string OneLine => Sql.Length > 400 ? string.Join(' ', Sql[..400].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) + "…"
                                               : string.Join(' ', Sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

/// <summary>Every statement run, kept in a file per day (history/yyyy-MM-dd.sql) and listed in the History panel.</summary>
public sealed class HistoryService
{
    private static string Folder
    {
        get
        {
            var f = Path.Combine(AppPaths.DataFolder, "history");
            Directory.CreateDirectory(f);
            return f;
        }
    }

    public ObservableCollection<HistoryEntry> Recent { get; } = [];

    public HistoryService()
    {
        // today's and yesterday's entries, newest first
        foreach (var day in new[] { DateTime.Today.AddDays(-1), DateTime.Today })
        {
            var path = Path.Combine(Folder, $"{day:yyyy-MM-dd}.sql");
            if (!File.Exists(path)) continue;
            foreach (var e in Parse(File.ReadAllText(path))) Recent.Insert(0, e);
        }
    }

    public void Add(string connection, string sql)
    {
        var e = new HistoryEntry(DateTime.Now, connection, Core.Sql.PasswordMask.Apply(sql.Trim()));
        try
        {
            File.AppendAllText(Path.Combine(Folder, $"{e.Time:yyyy-MM-dd}.sql"),
                $"-- {e.Time:yyyy-MM-dd HH:mm:ss} [{connection.Replace("]", "")}]\n{e.Sql};\n");
        }
        catch (IOException) { }
        Dispatcher.UIThread.Post(() =>
        {
            Recent.Insert(0, e);
            if (Recent.Count > 2000) Recent.RemoveAt(Recent.Count - 1);
        });
    }

    private static IEnumerable<HistoryEntry> Parse(string text)
    {
        DateTime time = default;
        var conn = "";
        var sb = new System.Text.StringBuilder();
        foreach (var line in text.Split('\n'))
        {
            if (line.StartsWith("-- ") && line.Length > 22 && DateTime.TryParse(line[3..22], out var t))
            {
                if (sb.Length > 0) yield return new HistoryEntry(time, conn, sb.ToString().TrimEnd().TrimEnd(';'));
                sb.Clear();
                time = t;
                var open = line.IndexOf('[');
                conn = open > 0 ? line[(open + 1)..].TrimEnd(']', '\r') : "";
                continue;
            }
            sb.Append(line).Append('\n');
        }
        if (sb.Length > 0 && time != default) yield return new HistoryEntry(time, conn, sb.ToString().TrimEnd().TrimEnd(';'));
    }
}
