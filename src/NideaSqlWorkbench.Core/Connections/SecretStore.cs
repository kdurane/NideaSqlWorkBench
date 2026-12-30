using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace NideaSqlWorkbench.Core.Connections;

/// <summary>
/// Passwords in the operating system's keyring: libsecret (via secret-tool) on Linux, the Keychain (via security) on
/// macOS, Credential Manager on Windows. If none is available, nothing is saved and the user is asked on connect.
/// </summary>
public interface ISecretStore
{
    bool IsAvailable { get; }
    Task<string?> GetAsync(string service, string account);
    Task<bool> SetAsync(string service, string account, string secret, string label);
    Task RemoveAsync(string service, string account);
}

public static class SecretStores
{
    public const string AppService = "NideaSqlWorkbench";
    /// <summary>The keyring service passwords were saved under before the rename (moved on first use).</summary>
    public const string OldAppService = "MariaDBWorkBench";

    public static ISecretStore ForThisOs()
    {
        if (OperatingSystem.IsWindows()) return new WindowsCredentialStore();
        if (OperatingSystem.IsMacOS()) return new MacKeychainStore();
        return new SecretToolStore();
    }
}

internal static class Proc
{
    public static async Task<(int Exit, string Out)> RunAsync(string file, IEnumerable<string> args, string? stdin = null)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardInput = stdin is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi)!;
            if (stdin is not null)
            {
                await p.StandardInput.WriteAsync(stdin);
                p.StandardInput.Close();
            }
            var output = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            return (p.ExitCode, output);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return (-1, "");
        }
    }

    public static bool OnPath(string file) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Any(dir => File.Exists(Path.Combine(dir, file)));
}

internal sealed class SecretToolStore : ISecretStore
{
    public bool IsAvailable { get; } = Proc.OnPath("secret-tool");

    public async Task<string?> GetAsync(string service, string account)
    {
        if (!IsAvailable) return null;
        var (exit, output) = await Proc.RunAsync("secret-tool", ["lookup", "service", service, "account", account]);
        return exit == 0 ? output : null;   // secret-tool prints the secret with no trailing newline
    }

    public async Task<bool> SetAsync(string service, string account, string secret, string label)
    {
        if (!IsAvailable) return false;
        var (exit, _) = await Proc.RunAsync("secret-tool", ["store", "--label", label, "service", service, "account", account], secret);
        return exit == 0;
    }

    public async Task RemoveAsync(string service, string account)
    {
        if (IsAvailable) await Proc.RunAsync("secret-tool", ["clear", "service", service, "account", account]);
    }
}

internal sealed class MacKeychainStore : ISecretStore
{
    public bool IsAvailable => true;

    public async Task<string?> GetAsync(string service, string account)
    {
        var (exit, output) = await Proc.RunAsync("security", ["find-generic-password", "-s", service, "-a", account, "-w"]);
        return exit == 0 ? output.TrimEnd('\n') : null;
    }

    public async Task<bool> SetAsync(string service, string account, string secret, string label)
    {
        // through its command prompt: on the command line the password would show in the process list to every user
        if (secret.AsSpan().IndexOfAny('\n', '\r', '\0') >= 0) return false;   // it reads one command per line
        static string Q(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        await Proc.RunAsync("security", ["-i"], $"add-generic-password -U -s {Q(service)} -a {Q(account)} -l {Q(label.ReplaceLineEndings(" "))} -w {Q(secret)}\n");
        return await GetAsync(service, account) == secret;   // the prompt's exit code doesn't say whether the command worked
    }

    public Task RemoveAsync(string service, string account) =>
        Proc.RunAsync("security", ["delete-generic-password", "-s", service, "-a", account]);
}

internal sealed partial class WindowsCredentialStore : ISecretStore
{
    public bool IsAvailable => true;

    private static string Target(string service, string account) => $"{service}/{account}";

    public Task<string?> GetAsync(string service, string account)
    {
        if (!CredRead(Target(service, account), 1, 0, out var ptr)) return Task.FromResult<string?>(null);
        try
        {
            var cred = Marshal.PtrToStructure<Credential>(ptr);
            var secret = cred.CredentialBlobSize == 0 ? "" : Marshal.PtrToStringUni(cred.CredentialBlob, (int)cred.CredentialBlobSize / 2);
            return Task.FromResult<string?>(secret);
        }
        finally { CredFree(ptr); }
    }

    public Task<bool> SetAsync(string service, string account, string secret, string label)
    {
        var bytes = Encoding.Unicode.GetBytes(secret);
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var cred = new Credential
            {
                Type = 1, // generic
                TargetName = Target(service, account),
                CredentialBlobSize = (uint)bytes.Length,
                CredentialBlob = blob,
                Persist = 2, // local machine
                UserName = account,
                Comment = label,
            };
            return Task.FromResult(CredWrite(ref cred, 0));
        }
        finally { Marshal.FreeHGlobal(blob); }
    }

    public Task RemoveAsync(string service, string account)
    {
        CredDelete(Target(service, account), 1, 0);
        return Task.CompletedTask;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string Comment;
        public long LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CredReadW")]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CredWriteW")]
    private static extern bool CredWrite(ref Credential credential, uint flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CredDeleteW")]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}
