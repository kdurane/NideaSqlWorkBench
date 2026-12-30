using NideaSqlWorkbench.Core.Connections;

namespace NideaSqlWorkbench.Services;

/// <summary>Dialogs and file pickers, so view models don't touch windows.</summary>
public interface IDialogService
{
    Task<(string Password, bool Save)?> AskPasswordAsync(ConnectionProfile profile, bool retry);
    /// <summary>Any other password (SSH password, key passphrase): the secret and "save in keyring", or null.</summary>
    Task<(string Secret, bool Save)?> AskSecretAsync(string title, string message, string subject, string fieldLabel, string okText = "Connect");
    Task<bool> ConfirmAsync(string title, string message, string okText = "OK", string? detail = null);
    /// <summary>A question with several answers (buttons, the first being the default); the answer's index, or null for Cancel.</summary>
    Task<int?> ChooseAsync(string title, string message, params string[] answers);
    /// <summary>A pick from a list; its index, or null for Cancel.</summary>
    Task<int?> PickAsync(string title, string message, IReadOnlyList<string> options, int selected = 0);
    Task ShowErrorAsync(string title, string message);
    Task ShowInfoAsync(string title, string message);
    Task<string?> PromptAsync(string title, string message, string initial = "");
    Task<string?> PickOpenFileAsync(string title, params (string Name, string[] Patterns)[] filters);
    Task<string?> PickSaveFileAsync(string title, string suggestedName, params (string Name, string[] Patterns)[] filters);
    Task<string?> PickFolderAsync(string title);
    /// <summary>Shows a dialog window owned by the active window; returns its result.</summary>
    Task<T?> ShowDialogAsync<T>(Avalonia.Controls.Window dialog);
}
