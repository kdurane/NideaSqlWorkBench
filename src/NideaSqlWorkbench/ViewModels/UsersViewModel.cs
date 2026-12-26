using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

public sealed record UserAccount(string User, string Host)
{
    public string Account => GrantSql.Account(User, Host);
    public string Grantee => GrantSql.Grantee(User, Host);
    public string Display => $"{(User.Length == 0 ? "(anonymous)" : User)}@{Host}";
}

public sealed partial class PrivilegeItem(string name, string description) : ObservableObject
{
    public string Name { get; } = name;
    public string Description { get; } = description;
    [ObservableProperty]
    public partial bool IsChecked { get; set; }
    public bool Original { get; set; }
}

public sealed partial class SchemaGrant : ObservableObject
{
    /// <summary>The schema as the grant stores it: a pattern, '_' and '%' escaped when it means one schema.</summary>
    public required string Schema { get; init; }
    public string Display => GrantSql.DisplaySchema(Schema);
    [ObservableProperty]
    public partial string Privileges { get; set; } = "";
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
        ("REPLICATION SLAVE", "Replicate from this server"), ("REPLICATION CLIENT", "See replication status"),
        ("BINLOG MONITOR", "See binary log and replication status"), ("BINLOG ADMIN", "Purge binary logs"),
        ("BINLOG REPLAY", "Replay mariadb-binlog output"), ("SLAVE MONITOR", "See replica status"),
        ("REPLICATION MASTER ADMIN", "Monitor connected replicas"), ("REPLICATION SLAVE ADMIN", "Start and stop replication"),
        ("CONNECTION ADMIN", "Bypass connection limits, kill others' connections"), ("READ_ONLY ADMIN", "Write while read_only is on"),
        ("SET USER", "Create objects with another definer"), ("FEDERATED ADMIN", "CREATE/ALTER/DROP SERVER"),
        ("SHOW CREATE ROUTINE", "See any routine's code"), ("CREATE USER", "Manage users"),
        ("CREATE TABLESPACE", "Tablespaces"), ("GRANT OPTION", "Grant own privileges to others"),
    ];

    public static string[] SchemaPrivilegeNames { get; } =
        ["SELECT", "INSERT", "UPDATE", "DELETE", "CREATE", "DROP", "ALTER", "INDEX", "REFERENCES", "CREATE TEMPORARY TABLES",
         "LOCK TABLES", "EXECUTE", "CREATE VIEW", "SHOW VIEW", "CREATE ROUTINE", "ALTER ROUTINE", "EVENT", "TRIGGER", "DELETE HISTORY", "SHOW CREATE ROUTINE", "GRANT OPTION"];

    public UsersViewModel(ServerConnection connection, Shell shell) : base(connection, shell, "Users and Privileges")
    {
        foreach (var (n, d) in GlobalPrivileges) Privileges.Add(new PrivilegeItem(n, d));
        foreach (var s in connection.Schemas.SchemaNames) SchemaNames.Add(s);
        _ = LoadAccountsAsync();
        _ = LoadServerPrivilegesAsync();
    }

    /// <summary>
    /// Keeps only the privileges this server knows (SHOW PRIVILEGES): MariaDB 10.5 renamed REPLICATION CLIENT to
    /// BINLOG MONITOR and split SUPER, 11.3 added SHOW CREATE ROUTINE; granting a name the server lacks is an error.
    /// </summary>
    private async Task LoadServerPrivilegesAsync()
    {
        try
        {
            var known = (await Conn.Meta.QueryAsync("SHOW PRIVILEGES")).Select(r => r[0]?.ToString() ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (known.Count == 0) return;
            foreach (var p in Privileges.Where(p => !known.Contains(p.Name)).ToList()) Privileges.Remove(p);
            foreach (var p in NewSchemaPrivileges.Where(p => !known.Contains(p.Name)).ToList()) NewSchemaPrivileges.Remove(p);
        }
        catch { /* keep the full list */ }
    }

    public ObservableCollection<UserAccount> Accounts { get; } = [];
    public ObservableCollection<PrivilegeItem> Privileges { get; } = [];
    public ObservableCollection<SchemaGrant> SchemaGrants { get; } = [];
    public ObservableCollection<string> SchemaNames { get; } = [];
    public ObservableCollection<PrivilegeItem> NewSchemaPrivileges { get; } = [with(SchemaPrivilegeNames.Select(p => new PrivilegeItem(p, "")))];

    [ObservableProperty]
    public partial UserAccount? Selected { get; set; }

    [ObservableProperty]
    public partial bool IsNew { get; set; }

    [ObservableProperty]
    public partial bool HasAccount { get; set; }

    [ObservableProperty]
    public partial string UserName { get; set; } = "";

    [ObservableProperty]
    public partial string Host { get; set; } = "%";

    [ObservableProperty]
    public partial string Password { get; set; } = "";

    [ObservableProperty]
    public partial string ConfirmPassword { get; set; } = "";

    [ObservableProperty]
    public partial string AuthPlugin { get; set; } = "";

    [ObservableProperty]
    public partial int MaxQueries { get; set; }

    [ObservableProperty]
    public partial int MaxUpdates { get; set; }

    [ObservableProperty]
    public partial int MaxConnections { get; set; }

    [ObservableProperty]
    public partial int MaxUserConnections { get; set; }

    [ObservableProperty]
    public partial string Grants { get; set; } = "";

    [ObservableProperty]
    public partial string Error { get; set; } = "";

    [ObservableProperty]
    public partial SchemaGrant? SelectedGrant { get; set; }

    [ObservableProperty]
    public partial string NewGrantSchema { get; set; } = "";

    [ObservableProperty]
    public partial string Filter { get; set; } = "";

    private (int Q, int U, int C, int UC) _originalLimits;

    partial void OnFilterChanged(string value) => _ = LoadAccountsAsync();

    [RelayCommand]
    private async Task LoadAccountsAsync()
    {
        try
        {
            var rows = await Conn.Meta.QueryAsync("SELECT User, Host FROM mysql.user WHERE is_role <> 'Y' ORDER BY User, Host");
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

    private int _loadVersion;

    private async Task LoadAccountAsync(UserAccount a)
    {
        var version = ++_loadVersion;
        IsNew = false;
        HasAccount = true;
        UserName = a.User;
        Host = a.Host;
        Password = ConfirmPassword = "";
        try
        {
            var grants = await Conn.Meta.QueryAsync($"SHOW GRANTS FOR {a.Account}");
            var globalRows = await Conn.Meta.QueryAsync("SELECT PRIVILEGE_TYPE, IS_GRANTABLE FROM information_schema.USER_PRIVILEGES WHERE GRANTEE = @g", default, ("@g", a.Grantee));
            var schemaRows = await ReadSchemaGrantsAsync(a);
            var limits = await Conn.Meta.QueryAsync("SELECT max_questions, max_updates, max_connections, max_user_connections, plugin FROM mysql.user WHERE User = @u AND Host = @h",
                default, ("@u", a.User), ("@h", a.Host));
            if (version != _loadVersion) return;   // another account was picked meanwhile

            Grants = string.Join(";\n", grants.Select(g => g[0]?.ToString())) + ";";
            var global = globalRows.Select(r => r[0]?.ToString() ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var grantable = globalRows.Any(r => r[1]?.ToString() == "YES");
            foreach (var p in Privileges)
            {
                p.IsChecked = p.Name == "GRANT OPTION" ? grantable : global.Contains(p.Name);
                p.Original = p.IsChecked;
            }

            SchemaGrants.Clear();
            foreach (var (schema, privs) in schemaRows)
                SchemaGrants.Add(new SchemaGrant { Schema = schema, Privileges = string.Join(", ", privs) });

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
        catch (Exception e) { if (version == _loadVersion) Error = e.Message; }
    }

    /// <summary>The account's schema grants by stored pattern; WITH GRANT OPTION shows as "GRANT OPTION".</summary>
    private async Task<SortedDictionary<string, HashSet<string>>> ReadSchemaGrantsAsync(UserAccount a)
    {
        var result = new SortedDictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var r in await Conn.Meta.QueryAsync("SELECT TABLE_SCHEMA, PRIVILEGE_TYPE, IS_GRANTABLE FROM information_schema.SCHEMA_PRIVILEGES WHERE GRANTEE = @g", default, ("@g", a.Grantee)))
        {
            var schema = r[0]?.ToString() ?? "";
            if (!result.TryGetValue(schema, out var set)) result[schema] = set = [];
            set.Add(r[1]?.ToString() ?? "");
            if (r[2]?.ToString() == "YES") set.Add("GRANT OPTION");
        }
        return result;
    }

    [RelayCommand]
    private void AddAccount()
    {
        Selected = null;
        _loadVersion++;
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
        // an existing grant on this schema: the escaped form, or the bare name someone granted by hand
        var existing = SchemaGrants.FirstOrDefault(g => g.Schema == GrantSql.EscapeSchema(NewGrantSchema))
                       ?? SchemaGrants.FirstOrDefault(g => g.Schema == NewGrantSchema);
        if (existing is not null) existing.Privileges = string.Join(", ", privs);
        else SchemaGrants.Add(new SchemaGrant { Schema = GrantSql.EscapeSchema(NewGrantSchema), Privileges = string.Join(", ", privs) });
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
        if (UserName.Trim().Length == 0)
        {
            Error = "Enter a user name.";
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

        // schema grants: compare with what the server has (a new account has none)
        var current = !IsNew && Selected is not null ? await ReadSchemaGrantsAsync(Selected) : new SortedDictionary<string, HashSet<string>>();
        var wanted = SchemaGrants.ToDictionary(g => g.Schema,
            g => g.Privileges.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet());
        sql.AddRange(GrantSql.SchemaChanges(account.Account, current, wanted));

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
            if (Selected is null) IsNew = HasAccount = false;   // hidden by the filter: don't leave a "new" form that would CREATE it again
        }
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
