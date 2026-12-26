using Avalonia.Threading;
using NideaSqlWorkbench.Core.Connections;

namespace NideaSqlWorkbench.Services;

/// <summary>The SSH tunnel's questions, as dialogs on the UI thread (the tunnel asks from a background thread).</summary>
public sealed class SshPrompts(IDialogService dialogs) : ISshPrompts
{
    /// <summary>The user ticked "save in keyring" when last asked.</summary>
    public bool Save { get; private set; }

    public Task<string?> PasswordAsync(ConnectionProfile p, bool retry) => Ask(
        "SSH Login",
        retry ? "The SSH server turned the login down. Please check the password." : "Please enter the SSH password for:",
        $"{(p.SshUser.Length > 0 ? p.SshUser : Environment.UserName)}@{p.SshHost}:{p.SshPort}", "SSH password");

    public Task<string?> PassphraseAsync(ConnectionProfile p, string keyFile, bool retry) => Ask(
        "SSH Key Passphrase",
        retry ? "That passphrase didn't unlock the key. Please try again." : "The SSH key file is protected by a passphrase:",
        keyFile, "Passphrase");

    public Task<bool> TrustHostKeyAsync(ConnectionProfile p, string algorithm, string fingerprint) =>
        Dispatcher.UIThread.InvokeAsync(() => dialogs.ConfirmAsync("Unknown SSH Host",
            $"This is the first connection to {p.SshHost}:{p.SshPort}. Check that the host key fingerprint is the server's " +
            "before trusting it; it will be remembered, and a different key refused.", "Trust and Connect",
            $"{algorithm}\n{fingerprint}"));

    private async Task<string?> Ask(string title, string message, string subject, string label)
    {
        var answer = await Dispatcher.UIThread.InvokeAsync(() => dialogs.AskSecretAsync(title, message, subject, label));
        if (answer is null) return null;
        Save = answer.Value.Save;
        return answer.Value.Secret;
    }
}
