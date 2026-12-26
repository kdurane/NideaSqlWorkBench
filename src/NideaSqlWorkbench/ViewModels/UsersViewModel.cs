using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

public sealed record UserAccount(string User, string Host)
{
    public string Account => $"{SqlQuote.String(User)}@{SqlQuote.String(Host)}";
    public string Display => $"{(User.Length == 0 ? "(anonymous)" : User)}@{Host}";
}

public sealed partial class PrivilegeItem(string name, string description) : ObservableObject
{
    public string Name { get; } = name;
    public string Description { get; } = description;
    [ObservableProperty] private bool _isChecked;
    public bool Original { get; set; }
}

public sealed partial class SchemaGrant : ObservableObject
{
    public required string Schema { get; init; }
    [ObservableProperty] private string _privileges = "";
}

/// <summary>
/// Users and Privileges: the accounts, and for the selected one its login (name, host, password), global privileges
/// as check boxes, schema privileges and resource limits. Apply shows the CREATE/ALTER/GRANT/REVOKE for review.
/// </summary>
public sealed partial class UsersViewModel : AdminPageViewModel
{
    private static readonly (string Name, string Description)[] GlobalPrivileges =
    [
        ("SELECT", "Read rows"), ("INSERT", "Add rows"), ("UPDATE", "Change rows"), ("DELETE", "Remove rows"),
        ("CREATE", "Create schemas and tables"), ("DROP", "Drop schemas and tables"), ("ALTER", "Alter tables"),
        ("INDEX", "Create and drop indexes"), ("REFERENCES", "Foreign keys"), ("CREATE TEMPORARY TABLES", "Temporary tables"),
        ("LOCK TABLES", "LOCK TABLES"), ("EXECUTE", "Run routines"), ("CREATE VIEW", "Create views"), ("SHOW VIEW", "See view definitions"),
        ("CREATE ROUTINE", "Create routines"), ("ALTER ROUTINE", "Alter and drop routines"), ("EVENT", "Events"), ("TRIGGER", "Triggers"),
        ("DELETE HISTORY", "Delete system-versioned history"), ("SHOW DATABASES", "List all schemas"), ("PROCESS", "See all processes"),
        ("RELOAD", "FLUSH"), ("SHUTDOWN", "Shut the server down"), ("FILE", "Read and write server files"), ("SUPER", "Administer the server"),
        ("REPLICATION SLAVE", "Replicate from this server"), ("REPLICATION CLIENT", "See replication status"), ("CREATE USER", "Manage users"),
        ("CREATE TABLESPACE", "Tablespaces"), ("GRANT OPTION", "Grant own privileges to others"),
    ];

    public static string[] SchemaPrivilegeNames { get; } =
        ["SELECT", "INSERT", "UPDATE", "DELETE", "CREATE", "DROP", "ALTER", "INDEX", "REFERENCES", "CREATE TEMPORARY TABLES",
         "LOCK TABLES", "EXECUTE", "CREATE VIEW", "SHOW VIEW", "CREATE ROUTINE", "ALTER ROUTINE", "EVENT", "TRIGGER", "DELETE HISTORY", "GRANT OPTION"];

    public UsersViewModel(ServerConnection connection, Shell shell) : base(connection, shell, "Users and Privileges")
    {
        foreach (var (n, d) in GlobalPrivileges) Privileges.Add(new PrivilegeItem(n, d));
        foreach (var s in connection.Schemas.SchemaNames) SchemaNames.Add(s);
        _ = LoadAccountsAsync();
    }

    public ObservableCollection<UserAccount> Accounts { get; } = [];
    public ObservableCollection<PrivilegeItem> Privileges { get; } = [];
    public ObservableCollection<SchemaGrant> SchemaGrants { get; } = [];
    public ObservableCollection<string> SchemaNames { get; } = [];
    public ObservableCollection<PrivilegeItem> NewSchemaPrivileges { get; } = new(SchemaPrivilegeNames.Select(p => new PrivilegeItem(p, "")));

    [ObservableProperty] private UserAccount? _selected;
    [ObservableProperty] private bool _isNew;
    [ObservableProperty] private bool _hasAccount;
    [ObservableProperty] private string _userName = "";
    [ObservableProperty] private string _host = "%";
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private string _confirmPassword = "";
    [ObservableProperty] private string _authPlugin = "";
    [ObservableProperty] private int _maxQueries;
    [ObservableProperty] private int _maxUpdates;
    [ObservableProperty] private int _maxConnections;
    [ObservableProperty] private int _maxUserConnections;
    [ObservableProperty] private string _grants = "";
    [ObservableProperty] private string _error = "";
    [ObservableProperty] private SchemaGrant? _selectedGrant;
    [ObservableProperty] private string _newGrantSchema = "";
    [ObservableProperty] private string _filter = "";

    private (int Q, int U, int C, int UC) _originalLimits;

    partial void OnFilterChanged(string value) => _ = LoadAccountsAsync();

    [RelayCommand]
    private async Task LoadAccountsAsync()
    {
        try
        {
            var rows = await Conn.Meta.QueryAsync("SELECT User, Host FROM mysql.user ORDER BY User, Host");
            Accounts.Clear();
            foreach (var r in rows)
            {
                var a = new UserAccount(r[0]?.ToString() ?? "", r[1]?.ToString() ?? "");
                if (Filter.Length == 0 || a.Display.Contains(Filter, StringComparison.OrdinalIgnoreCase)) Accounts.Add(a);
            }
            Error = "";
        }
        catch (Exception e) { Error = "Can't read accounts (needs SELECT on mysql.user): " + e.Message; }
    }

    partial void OnSelectedChanged(UserAccount? value)
    {
        if (value is not null) _ = LoadAccountAsync(value);
    }

    private async Task LoadAccountAsync(UserAccount a)
    {
        IsNew = false;
        HasAccount = true;
        UserName = a.User;
        Host = a.Host;
        Password = ConfirmPassword = "";
        try
        {
            var grants = await Conn.Meta.QueryAsync($"SHOW GRANTS FOR {a.Account}");
            Grants = string.Join(";\n", grants.Select(g => g[0]?.ToString())) + ";";

            var grantee = $"'{a.User.Replace("'", "''")}'@'{a.Host.Replace("'", "''")}'";
            var global = (await Conn.Meta.QueryAsync("SELECT PRIVILEGE_TYPE, IS_GRANTABLE FROM information_schema.USER_PRIVILEGES WHERE GRANTEE = @g", default, ("@g", grantee)))
                .Select(r => r[0]?.ToString() ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var grantable = (await Conn.Meta.QueryAsync("SELECT 1 FROM information_schema.USER_PRIVILEGES WHERE GRANTEE = @g AND IS_GRANTABLE = 'YES' LIMIT 1", default, ("@g", grantee))).Count > 0;
            foreach (var p in Privileges)
            {
                p.IsChecked = p.Name == "GRANT OPTION" ? grantable : global.Contains(p.Name);
                p.Original = p.IsChecked;
            }

            SchemaGrants.Clear();
            foreach (var g in (await Conn.Meta.QueryAsync("SELECT TABLE_SCHEMA, PRIVILEGE_TYPE FROM information_schema.SCHEMA_PRIVILEGES WHERE GRANTEE = @g ORDER BY TABLE_SCHEMA", default, ("@g", grantee)))
                         .GroupBy(r => r[0]?.ToString() ?? ""))
                SchemaGrants.Add(new SchemaGrant { Schema = g.Key, Privileges = string.Join(", ", g.Select(r => r[1])) });

            var limits = await Conn.Meta.QueryAsync("SELECT max_questions, max_updates, max_connections, max_user_connections, plugin FROM mysql.user WHERE User = @u AND Host = @h",
                default, ("@u", a.User), ("@h", a.Host));
            if (limits.Count > 0)
            {
                MaxQueries = Convert.ToInt32(limits[0][0] ?? 0);
                MaxUpdates = Convert.ToInt32(limits[0][1] ?? 0);
                MaxConnections = Convert.ToInt32(limits[0][2] ?? 0);
                MaxUserConnections = Convert.ToInt32(limits[0][3] ?? 0);
                AuthPlugin = limits[0][4]?.ToString() ?? "";
            }
            _originalLimits = (MaxQueries, MaxUpdates, MaxConnections, MaxUserConnections);
            Error = "";
        }
        catch (Exception e) { Error = e.Message; }
    }

    [RelayCommand]
    private void AddAccount()
    {
        Selected = null;
        IsNew = true;
        HasAccount = true;
        UserName = "newuser";
        Host = "%";
        Password = ConfirmPassword = "";
        Grants = "";
        AuthPlugin = "";
        MaxQueries = MaxUpdates = MaxConnections = MaxUserConnections = 0;
        _originalLimits = default;
        foreach (var p in Privileges) p.IsChecked = p.Original = false;
        SchemaGrants.Clear();
    }

    [RelayCommand]
    private async Task DeleteAccount()
    {
        if (Selected is not { } a) return;
        var sql = $"DROP USER {a.Account}";
        if (!await Shell.Dialogs.ConfirmAsync("Delete account", $"Delete the account {a.Display}?", "Delete", sql)) return;
        if (await RunAsync([sql])) await LoadAccountsAsync();
    }

    [RelayCommand]
    private void AddSchemaGrant()
    {
        if (NewGrantSchema.Length == 0) return;
        var privs = NewSchemaPrivileges.Where(p => p.IsChecked).Select(p => p.Name).ToList();
        if (privs.Count == 0) return;
        var existing = SchemaGrants.FirstOrDefault(g => g.Schema == NewGrantSchema);
        if (existing is not null) existing.Privileges = string.Join(", ", privs);
        else SchemaGrants.Add(new SchemaGrant { Schema = NewGrantSchema, Privileges = string.Join(", ", privs) });
    }

    [RelayCommand]
    private void RemoveSchemaGrant()
    {
        if (SelectedGrant is { } g) SchemaGrants.Remove(g);
    }

    [RelayCommand]
    private void SelectAllSchemaPrivileges()
    {
        foreach (var p in NewSchemaPrivileges) p.IsChecked = p.Name != "GRANT OPTION";
    }

    [RelayCommand]
    private void SelectDba()
    {
        foreach (var p in Privileges) p.IsChecked = true;
    }

    [RelayCommand]
    private void SelectNoGlobal()
    {
        foreach (var p in Privileges) p.IsChecked = false;
    }

    [RelayCommand]
    private async Task Apply()
    {
        if (Password != ConfirmPassword)
        {
            Error = "The passwords don't match.";
            return;
        }
        var account = new UserAccount(UserName.Trim(), Host.Trim().Length == 0 ? "%" : Host.Trim());
        var sql = new List<string>();
        if (IsNew)
            sql.Add($"CREATE USER {account.Account}" + (Password.Length > 0 ? $" IDENTIFIED BY {SqlQuote.String(Password)}" : ""));
        else if (Selected is { } old)
        {
            if (old != account) sql.Add($"RENAME USER {old.Account} TO {account.Account}");
            if (Password.Length > 0) sql.Add($"ALTER USER {account.Account} IDENTIFIED BY {SqlQuote.String(Password)}");
        }

        var add = Privileges.Where(p => p.IsChecked && !p.Original && p.Name != "GRANT OPTION").Select(p => p.Name).ToList();
        var remove = Privileges.Where(p => !p.IsChecked && p.Original && p.Name != "GRANT OPTION").Select(p => p.Name).ToList();
        var grantOption = Privileges.First(p => p.Name == "GRANT OPTION");
        if (add.Count > 0) sql.Add($"GRANT {string.Join(", ", add)} ON *.* TO {account.Account}" + (grantOption.IsChecked && !grantOption.Original ? " WITH GRANT OPTION" : ""));
        else if (grantOption.IsChecked && !grantOption.Original) sql.Add($"GRANT USAGE ON *.* TO {account.Account} WITH GRANT OPTION");
        if (remove.Count > 0) sql.Add($"REVOKE {string.Join(", ", remove)} ON *.* FROM {account.Account}");
        if (!grantOption.IsChecked && grantOption.Original) sql.Add($"REVOKE GRANT OPTION ON *.* FROM {account.Account}");

        // schema grants: compare with what the server has
        if (!IsNew && Selected is not null)
        {
            var grantee = $"'{Selected.User.Replace("'", "''")}'@'{Selected.Host.Replace("'", "''")}'";
            var current = (await Conn.Meta.QueryAsync("SELECT TABLE_SCHEMA, PRIVILEGE_TYPE FROM information_schema.SCHEMA_PRIVILEGES WHERE GRANTEE = @g", default, ("@g", grantee)))
                .GroupBy(r => r[0]?.ToString() ?? "").ToDictionary(g => g.Key, g => g.Select(r => r[1]?.ToString() ?? "").ToHashSet());
            foreach (var schema in current.Keys.Where(s => SchemaGrants.All(g => g.Schema != s)))
                sql.Add($"REVOKE ALL PRIVILEGES ON {SqlQuote.Identifier(schema)}.* FROM {account.Account}");
            foreach (var g in SchemaGrants)
            {
                var want = g.Privileges.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet();
                var have = current.GetValueOrDefault(g.Schema) ?? [];
                if (want.SetEquals(have)) continue;
                if (have.Count > 0) sql.Add($"REVOKE ALL PRIVILEGES ON {SqlQuote.Identifier(g.Schema)}.* FROM {account.Account}");
                if (want.Count > 0) sql.Add(SchemaGrantSql(g.Schema, want, account));
            }
        }
        else
        {
            foreach (var g in SchemaGrants)
                sql.Add(SchemaGrantSql(g.Schema, g.Privileges.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet(), account));
        }

        if ((MaxQueries, MaxUpdates, MaxConnections, MaxUserConnections) != _originalLimits)
            sql.Add($"ALTER USER {account.Account} WITH MAX_QUERIES_PER_HOUR {MaxQueries} MAX_UPDATES_PER_HOUR {MaxUpdates} " +
                    $"MAX_CONNECTIONS_PER_HOUR {MaxConnections} MAX_USER_CONNECTIONS {MaxUserConnections}");

        if (sql.Count == 0)
        {
            await Shell.Dialogs.ShowInfoAsync("Users and Privileges", "No changes to apply.");
            return;
        }
        var review = string.Join(";\n", sql.Select(s => s.Contains("IDENTIFIED BY") ? s[..(s.IndexOf("IDENTIFIED BY", StringComparison.Ordinal) + 13)] + " '********'" : s)) + ";";
        if (!await Shell.Dialogs.ConfirmAsync("Apply account changes", "These statements will be run:", "Apply", review)) return;
        if (await RunAsync(sql))
        {
            await LoadAccountsAsync();
            Selected = Accounts.FirstOrDefault(a => a == account);
        }
    }

    private static string SchemaGrantSql(string schema, HashSet<string> privs, UserAccount account)
    {
        var withGrant = privs.Remove("GRANT OPTION");
        var list = privs.Count == 0 ? "USAGE" : string.Join(", ", privs);
        return $"GRANT {list} ON {SqlQuote.Identifier(schema)}.* TO {account.Account}" + (withGrant ? " WITH GRANT OPTION" : "");
    }

    private async Task<bool> RunAsync(IEnumerable<string> statements)
    {
        foreach (var s in statements)
        {
            var shown = s.Contains("IDENTIFIED BY") ? s[..s.IndexOf("IDENTIFIED BY", StringComparison.Ordinal)] + "IDENTIFIED BY '********'" : s;
            try
            {
                await Conn.Meta.ExecuteAsync(s);
                Shell.Output.Add(Conn.Name, shown, "OK", OutputStatus.Ok);
            }
            catch (Exception e)
            {
                Shell.Output.Add(Conn.Name, shown, e.Message, OutputStatus.Error);
                Error = e.Message;
                return false;
            }
        }
        Error = "";
        return true;
    }

    [RelayCommand]
    private void Revert()
    {
        if (Selected is { } a) _ = LoadAccountAsync(a);
        else if (IsNew) AddAccount();
    }
}
