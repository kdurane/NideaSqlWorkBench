using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Connections;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>The Snippets panel: SQL kept to use again.</summary>
public sealed partial class SnippetsViewModel : ObservableObject
{
    private readonly Shell _shell;
    private readonly SnippetStore _store;

    public SnippetsViewModel(Shell shell, SnippetStore store)
    {
        _shell = shell;
        _store = store;
        shell.Snippets = this;
        Rebuild();
    }

    public ObservableCollection<Snippet> Shown { get; } = [];

    [ObservableProperty]
    public partial Snippet? Selected { get; set; }

    [ObservableProperty]
    public partial string Filter { get; set; } = "";

    partial void OnFilterChanged(string value) => Rebuild();

    private void Rebuild()
    {
        var keep = Selected;
        Shown.Clear();
        foreach (var s in _store.Items.Where(s => $"{s.Name}\n{s.Group}\n{s.Sql}".Contains(Filter.Trim(), StringComparison.OrdinalIgnoreCase))
                     .OrderBy(s => s.Group, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
            Shown.Add(s);
        Selected = keep is not null && Shown.Contains(keep) ? keep : null;
    }

    [RelayCommand]
    private void Insert(Snippet? snippet)
    {
        if ((snippet ?? Selected) is not { } s) return;
        var editor = _shell.ActiveDocument as SqlEditorViewModel ?? (_shell.ActiveConnection is { } c ? _shell.EditorFor(c) : null);
        if (editor is null) return;
        var (text, caret) = SnippetStore.Expand(s.Sql);
        editor.InsertAtCaret(text, caret);
    }

    [RelayCommand]
    private Task Add() => AddAsync("");

    /// <summary>A new snippet, starting from this SQL (the editor's selection).</summary>
    public async Task AddAsync(string sql)
    {
        if (await EditAsync(new Snippet("", sql)) is not { } s) return;
        _store.Items.Add(s);
        await SaveAsync(s);
    }

    [RelayCommand]
    private async Task Edit()
    {
        if (Selected is not { } old || await EditAsync(old) is not { } s) return;
        _store.Items[_store.Items.IndexOf(old)] = s;
        await SaveAsync(s);
    }

    [RelayCommand]
    private async Task Delete()
    {
        if (Selected is not { } s || !await _shell.Dialogs.ConfirmAsync("Delete Snippet", $"Delete the snippet “{s.Name}”?", "Delete", s.Sql)) return;
        _store.Items.Remove(s);
        await SaveAsync(null);
    }

    private async Task<Snippet?> EditAsync(Snippet s)
    {
        var w = new Views.SnippetWindow(s, [.. _store.Items.Select(i => i.Group).Where(g => g.Length > 0).Distinct()]);
        return await _shell.Dialogs.ShowDialogAsync<bool>(w) ? w.Result : null;
    }

    private async Task SaveAsync(Snippet? select)
    {
        try { _store.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await _shell.Dialogs.ShowErrorAsync("Snippets", "Couldn't save the snippets: " + e.Message); }
        Rebuild();
        if (select is not null) Selected = Shown.FirstOrDefault(s => s == select);
    }
}
