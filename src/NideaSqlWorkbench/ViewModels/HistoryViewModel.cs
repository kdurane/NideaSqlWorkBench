using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>The History panel: statements run recently; double-click sends one to the active editor.</summary>
public sealed partial class HistoryViewModel(HistoryService history, Shell shell) : ObservableObject
{
    public ObservableCollection<HistoryEntry> Entries => history.Recent;

    [ObservableProperty]
    public partial HistoryEntry? Selected { get; set; }

    [RelayCommand]
    private void SendToEditor(HistoryEntry? entry)
    {
        entry ??= Selected;
        if (entry is null) return;
        var editor = shell.ActiveDocument as SqlEditorViewModel;
        if (editor is null && shell.ActiveConnection is { } c) editor = shell.EditorFor(c);
        editor?.InsertAtCaret(entry.Sql + ";\n");
    }

    [RelayCommand]
    private async Task Copy(HistoryEntry? entry)
    {
        entry ??= Selected;
        if (entry is not null) await App.CopyToClipboardAsync(entry.Sql);
    }
}
