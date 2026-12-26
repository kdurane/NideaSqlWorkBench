using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Avalonia.Threading;

namespace NideaSqlWorkbench.ViewModels;

public enum OutputStatus { Running, Ok, Warning, Error, Info }

/// <summary>One line of the action log.</summary>
public sealed partial class OutputEntry : ObservableObject
{
    public int Index { get; init; }
    public DateTime Time { get; init; } = DateTime.Now;
    public string TimeText => Time.ToString("HH:mm:ss");
    public string Connection { get; init; } = "";
    public string Action { get; init; } = "";
    [ObservableProperty]
    public partial string Message { get; set; } = "";

    [ObservableProperty]
    public partial string Duration { get; set; } = "";

    [ObservableProperty]
    public partial OutputStatus Status { get; set; }
}

/// <summary>The Output panel: every statement run and its outcome, across all connections (Workbench's Action Output).</summary>
public sealed partial class OutputViewModel : ObservableObject
{
    private int _next = 1;

    public ObservableCollection<OutputEntry> Entries { get; } = [];

    [ObservableProperty]
    public partial OutputEntry? Selected { get; set; }

    public OutputEntry Add(string connection, string action, string message, OutputStatus status, string duration = "")
    {
        var e = new OutputEntry { Index = _next++, Connection = connection, Action = OneLine(action), Message = message, Status = status, Duration = duration };
        if (Dispatcher.UIThread.CheckAccess()) Append(e);
        else Dispatcher.UIThread.Post(() => Append(e));
        return e;
    }

    private void Append(OutputEntry e)
    {
        Entries.Add(e);
        if (Entries.Count > 5000) Entries.RemoveAt(0);
        Selected = e;
    }

    private static string OneLine(string s)
    {
        s = string.Join(' ', s.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()));
        return s.Length > 300 ? s[..300] + "…" : s;
    }

    [RelayCommand]
    private void Clear() => Entries.Clear();
}
