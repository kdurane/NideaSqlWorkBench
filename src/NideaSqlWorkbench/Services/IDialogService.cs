using NideaSqlWorkbench.Core.Connections;

namespace NideaSqlWorkbench.Services;

/// <summary>Dialogs and file pickers, so view models don't touch windows.</summary>
public interface IDialogService
{
    Task<(string Password, bool Save)?> AskPasswordAsync(ConnectionProfile profile, bool retry);
    Task<bool> ConfirmAsync(string title, string message, string okText = "OK", string? detail = null);
    Task ShowErrorAsync(string title, string message);
    Task ShowInfoAsync(string title, string message);
    Task<string?> PromptAsync(string title, string message, string initial = "");
    Task<string?> PickOpenFileAsync(string title, params (string Name, string[] Patterns)[] filters);
    Task<string?> PickSaveFileAsync(string title, string suggestedName, params (string Name, string[] Patterns)[] filters);
    Task<string?> PickFolderAsync(string title);
    /// <summary>Shows a dialog window owned by the active window; returns its result.</summary>
    Task<T?> ShowDialogAsync<T>(Avalonia.Controls.Window dialog);
}
