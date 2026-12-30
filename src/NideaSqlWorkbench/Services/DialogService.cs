using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using NideaSqlWorkbench.Core.Connections;
using NideaSqlWorkbench.Views;

namespace NideaSqlWorkbench.Services;

public sealed class DialogService : IDialogService
{
    private static Window? Owner =>
        Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d
            ? d.Windows.FirstOrDefault(w => w.IsActive) ?? d.MainWindow
            : null;

    public async Task<T?> ShowDialogAsync<T>(Window dialog)
    {
        if (Owner is { } owner) return await dialog.ShowDialog<T?>(owner);
        dialog.Show();
        return default;
    }

    public async Task<(string Password, bool Save)?> AskPasswordAsync(ConnectionProfile profile, bool retry)
    {
        var w = new PasswordWindow(profile, retry);
        var ok = await ShowDialogAsync<bool>(w);
        return ok ? (w.Password, w.Save) : null;
    }

    public async Task<(string Secret, bool Save)?> AskSecretAsync(string title, string message, string subject, string fieldLabel, string okText = "Connect")
    {
        var w = new PasswordWindow(title, message, subject, fieldLabel, okText);
        var ok = await ShowDialogAsync<bool>(w);
        return ok ? (w.Password, w.Save) : null;
    }

    public async Task<bool> ConfirmAsync(string title, string message, string okText = "OK", string? detail = null) =>
        await ShowDialogAsync<bool>(new MessageWindow(title, message, detail, okText, "Cancel"));

    public async Task<int?> ChooseAsync(string title, string message, params string[] answers) =>
        await ShowDialogAsync<int?>(new ChoiceWindow(title, message, answers));

    public async Task<int?> PickAsync(string title, string message, IReadOnlyList<string> options, int selected = 0) =>
        await ShowDialogAsync<int?>(new PickWindow(title, message, options, selected));

    public Task ShowErrorAsync(string title, string message) => ShowDialogAsync<bool>(new MessageWindow(title, message, null, "OK", null, isError: true));

    public Task ShowInfoAsync(string title, string message) => ShowDialogAsync<bool>(new MessageWindow(title, message, null, "OK", null));

    public async Task<string?> PromptAsync(string title, string message, string initial = "")
    {
        var w = new PromptWindow(title, message, initial);
        return await ShowDialogAsync<bool>(w) ? w.Value : null;
    }

    private static IStorageProvider? Storage => Owner?.StorageProvider;

    private static List<FilePickerFileType> Types((string Name, string[] Patterns)[] filters) =>
        [.. filters.Select(f => new FilePickerFileType(f.Name) { Patterns = f.Patterns })];

    public async Task<string?> PickOpenFileAsync(string title, params (string Name, string[] Patterns)[] filters)
    {
        if (Storage is not { } s) return null;
        var files = await s.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = false, FileTypeFilter = Types(filters) });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickSaveFileAsync(string title, string suggestedName, params (string Name, string[] Patterns)[] filters)
    {
        if (Storage is not { } s) return null;
        var file = await s.SaveFilePickerAsync(new FilePickerSaveOptions { Title = title, SuggestedFileName = suggestedName, FileTypeChoices = Types(filters) });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        if (Storage is not { } s) return null;
        var folders = await s.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }
}
