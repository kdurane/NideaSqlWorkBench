using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Connections;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>The Setup New Connection / Edit Connection dialog.</summary>
public sealed partial class ConnectionEditorViewModel : ObservableObject
{
    private readonly ConnectionProfile _profile;
    private readonly ConnectionManager _manager;
    private bool _passwordLoaded;

    public ConnectionEditorViewModel(ConnectionProfile profile, ConnectionManager manager, bool isNew)
    {
        _profile = profile;
        _manager = manager;
        IsNew = isNew;
        Name = profile.Name;
        Group = profile.Group;
        Host = profile.Host;
        Port = profile.Port;
        User = profile.User;
        DefaultSchema = profile.DefaultSchema;
        Ssl = profile.Ssl;
        SslCa = profile.SslCa;
        SslCert = profile.SslCert;
        SslKey = profile.SslKey;
        SavePassword = profile.SavePassword;
        Timeout = profile.ConnectTimeoutSeconds;
        SqlMode = profile.SqlMode;
        AllowLocalInfile = profile.AllowLocalInfile;
        IsProduction = profile.IsProduction;
        Socket = profile.Socket;
        MethodIndex = profile.Socket.Length > 0 ? 1 : 0;
        Notes = profile.Notes;
        UseSsh = profile.UseSsh;
        SshHost = profile.SshHost;
        SshPort = profile.SshPort;
        SshUser = profile.SshUser;
        SshKeyFile = profile.SshKeyFile;
        SshForServer = profile.SshForServer;
        StartCommand = profile.StartCommand;
        StopCommand = profile.StopCommand;
        StatusCommand = profile.StatusCommand;
        if (!isNew) _ = LoadPasswordAsync();
    }

    public bool IsNew { get; }
    public string WindowTitle => IsNew ? "Setup New Connection" : $"Edit Connection: {_profile.Name}";
    public ConnectionProfile? Result { get; private set; }
    public static SslMode[] SslModes { get; } = Enum.GetValues<SslMode>();

    [ObservableProperty]
    public partial string Name { get; set; }

    [ObservableProperty]
    public partial string Group { get; set; }

    [ObservableProperty]
    public partial string Host { get; set; }

    [ObservableProperty]
    public partial int Port { get; set; }

    [ObservableProperty]
    public partial string User { get; set; }

    [ObservableProperty]
    public partial string Password { get; set; } = "";

    [ObservableProperty]
    public partial bool SavePassword { get; set; }

    [ObservableProperty]
    public partial string DefaultSchema { get; set; }

    [ObservableProperty]
    public partial SslMode Ssl { get; set; }

    [ObservableProperty]
    public partial string SslCa { get; set; }

    [ObservableProperty]
    public partial string SslCert { get; set; }

    [ObservableProperty]
    public partial string SslKey { get; set; }

    [ObservableProperty]
    public partial int Timeout { get; set; }

    [ObservableProperty]
    public partial string SqlMode { get; set; }

    [ObservableProperty]
    public partial bool AllowLocalInfile { get; set; }

    [ObservableProperty]
    public partial bool IsProduction { get; set; }

    public static string[] Methods { get; } = ["TCP/IP", OperatingSystem.IsWindows() ? "Named pipe" : "Local socket"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesSocket), nameof(UsesTcp))]
    public partial int MethodIndex { get; set; }

    public bool UsesSocket => MethodIndex == 1;
    public bool UsesTcp => !UsesSocket;

    [ObservableProperty]
    public partial string Socket { get; set; }

    partial void OnMethodIndexChanged(int value)
    {
        if (value != 1) return;
        if (Socket.Length == 0) Socket = WorkbenchImporter.DefaultSocket;
        UseSsh = false;   // a tunnel leads to a host and port
    }

    partial void OnUseSshChanged(bool value)
    {
        if (value) MethodIndex = 0;
    }

    [ObservableProperty]
    public partial string Notes { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSshLogin))]
    public partial bool UseSsh { get; set; }

    /// <summary>Use the SSH login for the server's logs, options file and starting and stopping it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSshLogin))]
    public partial bool SshForServer { get; set; }

    public bool HasSshLogin => UseSsh || SshForServer;

    [ObservableProperty]
    public partial string StartCommand { get; set; }

    [ObservableProperty]
    public partial string StopCommand { get; set; }

    [ObservableProperty]
    public partial string StatusCommand { get; set; }

    [ObservableProperty]
    public partial string SshHost { get; set; }

    [ObservableProperty]
    public partial int SshPort { get; set; }

    [ObservableProperty]
    public partial string SshUser { get; set; }

    [ObservableProperty]
    public partial string SshKeyFile { get; set; }

    /// <summary>SSH password, or the key file's passphrase (kept in the keyring, never in the profile).</summary>
    [ObservableProperty]
    public partial string SshPassword { get; set; } = "";

    private bool _sshPasswordLoaded;
    [ObservableProperty]
    public partial string TestMessage { get; set; } = "";

    [ObservableProperty]
    public partial bool TestFailed { get; set; }

    [ObservableProperty]
    public partial bool IsTesting { get; set; }

    public bool KeyringAvailable => _manager.Secrets.IsAvailable;

    private async Task LoadPasswordAsync()
    {
        var pw = await _manager.GetSavedPasswordAsync(_profile);
        if (pw is not null && Password.Length == 0) Password = pw;
        _passwordLoaded = true;
        if (_profile.HasSshLogin)
        {
            var ssh = await _manager.GetSshSecretAsync(_profile);
            if (ssh is not null && SshPassword.Length == 0) SshPassword = ssh;
        }
        _sshPasswordLoaded = true;
    }

    private ConnectionProfile Build()
    {
        var p = _profile.Clone();
        p.Name = Name.Trim().Length > 0 ? Name.Trim() : Host;
        p.Group = Group.Trim();
        p.Host = Host.Trim();
        p.Port = Port;
        p.User = User.Trim();
        p.DefaultSchema = DefaultSchema.Trim();
        p.Ssl = Ssl;
        p.SslCa = SslCa.Trim();
        p.SslCert = SslCert.Trim();
        p.SslKey = SslKey.Trim();
        p.SavePassword = SavePassword;
        p.ConnectTimeoutSeconds = Math.Max(1, Timeout);
        p.SqlMode = SqlMode.Trim();
        p.AllowLocalInfile = AllowLocalInfile;
        p.Notes = Notes;
        p.IsProduction = IsProduction;
        p.Socket = UsesSocket ? Socket.Trim() : "";
        p.UseSsh = UseSsh;
        p.SshHost = SshHost.Trim();
        p.SshPort = SshPort;
        p.SshUser = SshUser.Trim();
        p.SshKeyFile = SshKeyFile.Trim();
        p.SshForServer = SshForServer;
        p.StartCommand = StartCommand.Trim();
        p.StopCommand = StopCommand.Trim();
        p.StatusCommand = StatusCommand.Trim();
        return p;
    }

    [RelayCommand]
    private async Task BrowseKeyFile()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var path = await _manager.Dialogs.PickOpenFileAsync("SSH private key", ("All files", ["*"]));
        if (path is null) return;
        SshKeyFile = path.StartsWith(home + "/", StringComparison.Ordinal) ? "~/" + path[(home.Length + 1)..] : path;
    }

    [RelayCommand]
    private async Task Test()
    {
        IsTesting = true;
        TestMessage = "Connecting…";
        TestFailed = false;
        try
        {
            var version = await _manager.TestAsync(Build(), Password, SshPassword.Length > 0 ? SshPassword : null);
            TestMessage = $"Connected. Server: {version}";
        }
        catch (SshCancelledException)
        {
            TestMessage = "Test cancelled.";
        }
        catch (Exception e)
        {
            TestFailed = true;
            TestMessage = e.Message;
        }
        finally { IsTesting = false; }
    }

    /// <summary>OK: saves the password to the keyring (or removes it), returns true to close the dialog.</summary>
    public async Task<bool> SaveAsync()
    {
        var p = Build();
        if (p.SavePassword && Password.Length > 0) await _manager.SavePasswordAsync(p, Password);
        else if (!p.SavePassword || (_passwordLoaded && Password.Length == 0)) await _manager.ForgetPasswordAsync(p);
        // host/port/user changed: the old keyring entry is stale
        if (!IsNew && p.SecretKey != _profile.SecretKey) await _manager.ForgetPasswordAsync(_profile);
        if (p.HasSshLogin && SshPassword.Length > 0) await _manager.SaveSshSecretAsync(p, SshPassword);
        else if (_sshPasswordLoaded && SshPassword.Length == 0) await _manager.ForgetSshSecretAsync(p);
        Result = p;
        return true;
    }
}
