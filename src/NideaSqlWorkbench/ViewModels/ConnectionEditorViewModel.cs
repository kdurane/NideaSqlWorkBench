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
        _name = profile.Name;
        _group = profile.Group;
        _host = profile.Host;
        _port = profile.Port;
        _user = profile.User;
        _defaultSchema = profile.DefaultSchema;
        _ssl = profile.Ssl;
        _sslCa = profile.SslCa;
        _sslCert = profile.SslCert;
        _sslKey = profile.SslKey;
        _savePassword = profile.SavePassword;
        _timeout = profile.ConnectTimeoutSeconds;
        _sqlMode = profile.SqlMode;
        _notes = profile.Notes;
        _useSsh = profile.UseSsh;
        _sshHost = profile.SshHost;
        _sshPort = profile.SshPort;
        _sshUser = profile.SshUser;
        _sshKeyFile = profile.SshKeyFile;
        if (!isNew) _ = LoadPasswordAsync();
    }

    public bool IsNew { get; }
    public string WindowTitle => IsNew ? "Setup New Connection" : $"Edit Connection: {_profile.Name}";
    public ConnectionProfile? Result { get; private set; }
    public static SslMode[] SslModes { get; } = Enum.GetValues<SslMode>();

    [ObservableProperty] private string _name;
    [ObservableProperty] private string _group;
    [ObservableProperty] private string _host;
    [ObservableProperty] private int _port;
    [ObservableProperty] private string _user;
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private bool _savePassword;
    [ObservableProperty] private string _defaultSchema;
    [ObservableProperty] private SslMode _ssl;
    [ObservableProperty] private string _sslCa;
    [ObservableProperty] private string _sslCert;
    [ObservableProperty] private string _sslKey;
    [ObservableProperty] private int _timeout;
    [ObservableProperty] private string _sqlMode;
    [ObservableProperty] private string _notes;
    [ObservableProperty] private bool _useSsh;
    [ObservableProperty] private string _sshHost;
    [ObservableProperty] private int _sshPort;
    [ObservableProperty] private string _sshUser;
    [ObservableProperty] private string _sshKeyFile;
    /// <summary>SSH password, or the key file's passphrase (kept in the keyring, never in the profile).</summary>
    [ObservableProperty] private string _sshPassword = "";
    private bool _sshPasswordLoaded;
    [ObservableProperty] private string _testMessage = "";
    [ObservableProperty] private bool _testFailed;
    [ObservableProperty] private bool _isTesting;

    public bool KeyringAvailable => _manager.Secrets.IsAvailable;

    private async Task LoadPasswordAsync()
    {
        var pw = await _manager.GetSavedPasswordAsync(_profile);
        if (pw is not null && Password.Length == 0) Password = pw;
        _passwordLoaded = true;
        if (_profile.UseSsh)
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
        p.Notes = Notes;
        p.UseSsh = UseSsh;
        p.SshHost = SshHost.Trim();
        p.SshPort = SshPort;
        p.SshUser = SshUser.Trim();
        p.SshKeyFile = SshKeyFile.Trim();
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
        if (p.UseSsh && SshPassword.Length > 0) await _manager.SaveSshSecretAsync(p, SshPassword);
        else if (_sshPasswordLoaded && SshPassword.Length == 0) await _manager.ForgetSshSecretAsync(p);
        Result = p;
        return true;
    }
}
