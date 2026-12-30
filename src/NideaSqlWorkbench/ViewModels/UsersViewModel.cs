using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NideaSqlWorkbench.Core.Sql;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

public sealed record UserAccount(string User, string Host, bool IsRole = false)
{
    public string Account => IsRole ? SqlQuote.Identifier(User) : GrantSql.Account(User, Host);
    public string Grantee => GrantSql.Grantee(User, Host);
    public string Display => IsRole ? $"{User}  (role)" : $"{(User.Length == 0 ? "(anonymous)" : User)}@{Host}";
    public string IconKey => IsRole ? "Icon.Key" : "Icon.User";
}

/// <summary>A role the account can be given.</summary>
public sealed partial class RoleItem(string name) : ObservableObject
{
    public string Name { get; } = name;
    [ObservableProperty]
    public partial bool IsGranted { get; set; }
    /// <summary>WITH ADMIN OPTION: may give the role to others.</summary>
    [ObservableProperty]
    public partial bool IsAdmin { get; set; }
    public bool WasGranted { get; set; }
    public bool WasAdmin { get; set; }

    partial void OnIsAdminChanged(bool value) { if (value) IsGranted = true; }
    partial void OnIsGrantedChanged(bool value) { if (!value) IsAdmin = false; }
}

/// <summary>Privileges on one table, view or routine; column ones are written as in a GRANT: SELECT (`name`).</summary>
public sealed record ObjectGrant(string Kind, string Schema, string Name, IReadOnlySet<string> Privileges)
{
    /// <summary>What follows ON in a GRANT.</summary>
    public string On => (Kind == "TABLE" ? "" : Kind + " ") + SqlQuote.Qualified(Schema, Name);
    public string Display => $"{Schema}.{Name}" + (Kind == "TABLE" ? "" : $"  ({Kind.ToLowerInvariant()})");
    public string Text => string.Join(", ", Privileges);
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
        ShowObjectPrivileges();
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
    [NotifyPropertyChangedFor(nameof(IsExistingUser), nameof(IsNewUser))]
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

    /// <summary>The selected (or new) entry is a role: a name and privileges, no login.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUser), nameof(IsExistingUser), nameof(IsNewUser))]
    public partial bool IsRole { get; set; }

    public bool IsUser => !IsRole;
    public bool IsNewUser => IsNew && !IsRole;
    public bool IsExistingUser => !IsNew && !IsRole;

    public static string[] NewAuthOptions { get; } = ["Password", "Password, ed25519 (stronger; needs the server's plugin)", "Operating system user of the same name (unix_socket)"];

    [ObservableProperty]
    public partial int NewAuthIndex { get; set; }

    [ObservableProperty]
    public partial bool IsLocked { get; set; }

    public static string[] RequireOptions { get; } = ["No", "TLS (REQUIRE SSL)", "A valid client certificate (REQUIRE X509)", "Specific certificate (as set)"];

    [ObservableProperty]
    public partial int RequireIndex { get; set; }

    public static string[] ExpiryOptions { get; } = ["As the server's default", "Never", "After a number of days"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExpiryDays))]
    public partial int ExpiryIndex { get; set; }

    [ObservableProperty]
    public partial int ExpiryDays { get; set; } = 90;

    public bool HasExpiryDays => ExpiryIndex == 2;

    private (bool Locked, int Require, int Expiry, int Days) _originalLogin = (false, 0, 0, 90);
    private string _createUser = "";
    private string _self = "";

    public ObservableCollection<RoleItem> Roles { get; } = [];
    public ObservableCollection<string> DefaultRoles { get; } = [];

    [ObservableProperty]
    public partial string DefaultRole { get; set; } = NoRole;
    private const string NoRole = "(none)";
    private string _originalDefaultRole = NoRole;

    public ObservableCollection<ObjectGrant> ObjectGrants { get; } = [];

    [ObservableProperty]
    public partial ObjectGrant? SelectedObjectGrant { get; set; }

    public ObservableCollection<string> ObjectNames { get; } = [];
    public ObservableCollection<string> ColumnNames { get; } = [];
    public ObservableCollection<PrivilegeItem> ObjectPrivileges { get; } = [];
    private const string WholeTable = "(all columns)";

    [ObservableProperty]
    public partial string? ObjectSchema { get; set; }

    [ObservableProperty]
    public partial string? ObjectName { get; set; }

    [ObservableProperty]
    public partial string? ObjectColumn { get; set; }

    private const string ProcedureSuffix = "  (procedure)", FunctionSuffix = "  (function)";

    private (string Kind, string Name) PickedObject() =>
        ObjectName is not { Length: > 0 } n ? ("TABLE", "")
        : n.EndsWith(ProcedureSuffix, StringComparison.Ordinal) ? ("PROCEDURE", n[..^ProcedureSuffix.Length])
        : n.EndsWith(FunctionSuffix, StringComparison.Ordinal) ? ("FUNCTION", n[..^FunctionSuffix.Length]) : ("TABLE", n);

    partial void OnObjectSchemaChanged(string? value) => _ = LoadObjectNamesAsync(value);

    private async Task LoadObjectNamesAsync(string? schema)
    {
        ObjectNames.Clear();
        if (string.IsNullOrEmpty(schema)) return;
        try
        {
            var info = await Conn.Schemas.GetSchemaAsync(schema);
            if (schema != ObjectSchema) return;
            foreach (var t in info.Tables) ObjectNames.Add(t.Name);
            foreach (var r in info.Routines) ObjectNames.Add(r.Name + (r.IsFunction ? FunctionSuffix : ProcedureSuffix));
        }
        catch (Exception e) { Error = e.Message; }
    }

    partial void OnObjectNameChanged(string? value) => _ = LoadColumnNamesAsync();

    private async Task LoadColumnNamesAsync()
    {
        ColumnNames.Clear();
        var (kind, name) = PickedObject();
        if (kind == "TABLE" && name.Length > 0 && ObjectSchema is { Length: > 0 } schema)
        {
            ColumnNames.Add(WholeTable);
            var info = await Conn.Schemas.GetSchemaAsync(schema);
            foreach (var c in info.FindTable(name)?.Columns ?? []) ColumnNames.Add(c.Name);
            ObjectColumn = WholeTable;
        }
        ShowObjectPrivileges();
    }

    partial void OnObjectColumnChanged(string? value) => ShowObjectPrivileges();

    /// <summary>The boxes for the picked table, column or routine, ticked as granted.</summary>
    private void ShowObjectPrivileges()
    {
        var (kind, name) = PickedObject();
        var column = kind == "TABLE" && ObjectColumn is { Length: > 0 } c && c != WholeTable ? c : null;
        string[] names = kind != "TABLE" ? ["EXECUTE", "ALTER ROUTINE", "GRANT OPTION"]
            : column is not null ? ["SELECT", "INSERT", "UPDATE", "REFERENCES"]
            : ["SELECT", "INSERT", "UPDATE", "DELETE", "CREATE", "DROP", "ALTER", "INDEX", "REFERENCES", "CREATE VIEW", "SHOW VIEW", "TRIGGER", "DELETE HISTORY", "GRANT OPTION"];
        var have = ObjectGrants.FirstOrDefault(g => g.Kind == kind && g.Schema == ObjectSchema && g.Name == name)?.Privileges;
        ObjectPrivileges.Clear();
        foreach (var n in names)
            ObjectPrivileges.Add(new PrivilegeItem(n, "") { IsChecked = have?.Contains(column is null ? n : ColumnPrivilege(n, column)) == true });
    }

    private static string ColumnPrivilege(string privilege, string column) => $"{privilege} ({SqlQuote.Identifier(column)})";

    [RelayCommand]
    private void SetObjectGrant()
    {
        var (kind, name) = PickedObject();
        if (name.Length == 0 || ObjectSchema is not { Length: > 0 } schema) return;
        var column = kind == "TABLE" && ObjectColumn is { Length: > 0 } c && c != WholeTable ? c : null;
        var old = ObjectGrants.FirstOrDefault(g => g.Kind == kind && g.Schema == schema && g.Name == name);
        // the boxes stand for this column (or the table as a whole); privileges on the others stay
        var set = new HashSet<string>(old?.Privileges.Where(p => !ObjectPrivileges.Any(b => p == (column is null ? b.Name : ColumnPrivilege(b.Name, column)))) ?? []);
        foreach (var b in ObjectPrivileges.Where(b => b.IsChecked)) set.Add(column is null ? b.Name : ColumnPrivilege(b.Name, column));
        var at = old is null ? ObjectGrants.Count : ObjectGrants.IndexOf(old);
        if (old is not null) ObjectGrants.RemoveAt(at);
        if (set.Count > 0) ObjectGrants.Insert(at, new ObjectGrant(kind, schema, name, set));
    }

    [RelayCommand]
    private void RemoveObjectGrant()
    {
        if (SelectedObjectGrant is { } g) ObjectGrants.Remove(g);
        ShowObjectPrivileges();
    }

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
            List<object?[]> rows;
            // MySQL's roles are accounts like the others: no is_role column
            try { rows = await Conn.Meta.QueryAsync("SELECT User, Host, is_role = 'Y' FROM mysql.user ORDER BY is_role = 'Y', User, Host"); }
            catch (MySqlConnector.MySqlException e) when (e.ErrorCode == MySqlConnector.MySqlErrorCode.BadFieldError) { rows = await Conn.Meta.QueryAsync("SELECT User, Host, 0 FROM mysql.user ORDER BY User, Host"); }
            _self = (await Conn.Meta.ScalarAsync("SELECT CURRENT_USER()"))?.ToString() ?? "";
            _roleNames = [.. rows.Where(r => Convert.ToInt32(r[2]) != 0).Select(r => r[0]?.ToString() ?? "")];
            Accounts.Clear();
            foreach (var r in rows)
            {
                var a = new UserAccount(r[0]?.ToString() ?? "", r[1]?.ToString() ?? "", Convert.ToInt32(r[2]) != 0);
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
    private List<string> _roleNames = [];
    private bool IsSelf(UserAccount a) => !a.IsRole && $"{a.User}@{a.Host}" == _self;

    private async Task LoadAccountAsync(UserAccount a)
    {
        var version = ++_loadVersion;
        IsNew = false;
        HasAccount = true;
        IsRole = a.IsRole;
        UserName = a.User;
        Host = a.Host;
        Password = ConfirmPassword = "";
        try
        {
            var grants = await Conn.Meta.QueryAsync($"SHOW GRANTS FOR {a.Account}");
            var globalRows = await Conn.Meta.QueryAsync("SELECT PRIVILEGE_TYPE, IS_GRANTABLE FROM information_schema.USER_PRIVILEGES WHERE GRANTEE = @g", default, ("@g", a.Grantee));
            var schemaRows = await ReadSchemaGrantsAsync(a);
            var objects = await ReadObjectGrantsAsync(a);
            var createUser = "";
            if (!a.IsRole)
                try { createUser = (await Conn.Meta.ScalarAsync($"SHOW CREATE USER {a.Account}"))?.ToString() ?? ""; }
                catch (MySqlConnector.MySqlException) { }   // needs SELECT on mysql: the login options just show their defaults
            var mapped = await ReadRolesAsync(a);
            var defaultRole = NoRole;
            if (!a.IsRole && _roleNames.Count > 0)
                defaultRole = (await Conn.Meta.ScalarAsync("SELECT default_role FROM mysql.user WHERE User = @u AND Host = @h", default, ("@u", a.User), ("@h", a.Host)))?.ToString() is { Length: > 0 } dr ? dr : NoRole;
            var limits = await Conn.Meta.QueryAsync("SELECT max_questions, max_updates, max_connections, max_user_connections, plugin FROM mysql.user WHERE User = @u AND Host = @h",
                default, ("@u", a.User), ("@h", a.Host));
            if (version != _loadVersion) return;   // another account was picked meanwhile

            Grants = string.Join(";\n", grants.Select(g => g[0]?.ToString())) + ";";
            var global = globalRows.Select(r => r[0]?.ToString() ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var grantable = globalRows.Any(r => r[1]?.ToString() == "YES");
            // USER_PRIVILEGES leaves roles out: read them from the role's own GRANT … ON *.* line
            if (a.IsRole && grants.Select(g => g[0]?.ToString() ?? "").FirstOrDefault(g => g.Contains(" ON *.* TO ", StringComparison.Ordinal)) is { } line)
            {
                var list = line["GRANT ".Length..line.IndexOf(" ON *.* TO ", StringComparison.Ordinal)].Split(',', StringSplitOptions.TrimEntries);
                global = list is ["ALL PRIVILEGES"] ? Privileges.Select(p => p.Name).ToHashSet() : list.ToHashSet(StringComparer.OrdinalIgnoreCase);
                grantable = line.EndsWith("WITH GRANT OPTION", StringComparison.Ordinal);
            }
            _createUser = createUser;
            ShowLogin(createUser);
            ShowRoles(a.IsRole ? a.User : null, mapped, defaultRole);
            ObjectGrants.Clear();
            foreach (var g in objects) ObjectGrants.Add(g);
            ShowObjectPrivileges();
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
                AuthPlugin = AuthMethods.Parse(createUser) is { Count: > 0 } m ? string.Join(" or ", m.Select(x => x.Plugin)) : limits[0][4]?.ToString() ?? "";
                if (createUser.Length > 0 && AuthMethods.IsPasswordless(createUser)) AuthPlugin += "  — NO PASSWORD SET";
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

    private void ShowLogin(string createUser)
    {
        IsLocked = createUser.Contains(" ACCOUNT LOCK", StringComparison.Ordinal);
        RequireIndex = createUser.Contains(" REQUIRE SSL", StringComparison.Ordinal) ? 1 : createUser.Contains(" REQUIRE X509", StringComparison.Ordinal) ? 2
            : createUser.Contains(" REQUIRE ", StringComparison.Ordinal) && !createUser.Contains(" REQUIRE NONE", StringComparison.Ordinal) ? 3 : 0;
        var days = System.Text.RegularExpressions.Regex.Match(createUser, @" PASSWORD EXPIRE INTERVAL (\d+) DAY");
        ExpiryIndex = days.Success ? 2 : createUser.Contains(" PASSWORD EXPIRE NEVER", StringComparison.Ordinal) ? 1 : 0;
        ExpiryDays = days.Success ? int.Parse(days.Groups[1].Value) : 90;
        _originalLogin = (IsLocked, RequireIndex, ExpiryIndex, ExpiryDays);
    }

    /// <summary>The statements for the login options that were changed.</summary>
    private IEnumerable<string> LoginChanges(string account)
    {
        if (RequireIndex != _originalLogin.Require && RequireIndex < 3) yield return $"ALTER USER {account} REQUIRE {(RequireIndex == 0 ? "NONE" : RequireIndex == 1 ? "SSL" : "X509")}";
        if ((ExpiryIndex, ExpiryIndex == 2 ? ExpiryDays : 0) != (_originalLogin.Expiry, _originalLogin.Expiry == 2 ? _originalLogin.Days : 0))
            yield return $"ALTER USER {account} PASSWORD EXPIRE " + (ExpiryIndex == 0 ? "DEFAULT" : ExpiryIndex == 1 ? "NEVER" : $"INTERVAL {Math.Max(1, ExpiryDays)} DAY");
        if (IsLocked != _originalLogin.Locked) yield return $"ALTER USER {account} ACCOUNT {(IsLocked ? "LOCK" : "UNLOCK")}";
    }

    private async Task<Dictionary<string, bool>> ReadRolesAsync(UserAccount a)
    {
        if (_roleNames.Count == 0) return [];
        var rows = await Conn.Meta.QueryAsync("SELECT Role, Admin_option FROM mysql.roles_mapping WHERE User = @u AND Host = @h", default, ("@u", a.User), ("@h", a.Host));
        return rows.ToDictionary(r => r[0]?.ToString() ?? "", r => r[1]?.ToString() == "Y");
    }

    private void ShowRoles(string? self, Dictionary<string, bool> granted, string defaultRole)
    {
        Roles.Clear();
        DefaultRoles.Clear();
        DefaultRoles.Add(NoRole);
        foreach (var r in _roleNames.Where(r => r != self))
        {
            var has = granted.TryGetValue(r, out var admin);
            Roles.Add(new RoleItem(r) { IsGranted = has, IsAdmin = admin, WasGranted = has, WasAdmin = admin });
            DefaultRoles.Add(r);
        }
        if (!DefaultRoles.Contains(defaultRole)) DefaultRoles.Add(defaultRole);
        DefaultRole = _originalDefaultRole = defaultRole;
    }

    private IEnumerable<string> RoleChanges(string account)
    {
        foreach (var r in Roles.Where(r => r.IsGranted && (!r.WasGranted || (r.IsAdmin && !r.WasAdmin))))
            yield return $"GRANT {SqlQuote.Identifier(r.Name)} TO {account}" + (r.IsAdmin ? " WITH ADMIN OPTION" : "");
        if (IsUser && DefaultRole != _originalDefaultRole)
            yield return $"SET DEFAULT ROLE {(DefaultRole == NoRole ? "NONE" : SqlQuote.Identifier(DefaultRole))} FOR {account}";
        foreach (var r in Roles.Where(r => r.WasGranted && r.IsGranted && r.WasAdmin && !r.IsAdmin)) yield return $"REVOKE ADMIN OPTION FOR {SqlQuote.Identifier(r.Name)} FROM {account}";
        foreach (var r in Roles.Where(r => r.WasGranted && !r.IsGranted)) yield return $"REVOKE {SqlQuote.Identifier(r.Name)} FROM {account}";
    }

    /// <summary>The account's privileges on single tables, columns and routines.</summary>
    private async Task<List<ObjectGrant>> ReadObjectGrantsAsync(UserAccount a)
    {
        var found = new SortedDictionary<(string Schema, string Name, string Kind), HashSet<string>>();
        void Add(string kind, object? schema, object? name, string privilege, bool grantable)
        {
            var key = (schema?.ToString() ?? "", name?.ToString() ?? "", kind);
            if (!found.TryGetValue(key, out var set)) found[key] = set = [];
            if (privilege != "USAGE") set.Add(privilege);
            if (grantable) set.Add("GRANT OPTION");
        }
        foreach (var r in await Conn.Meta.QueryAsync("SELECT TABLE_SCHEMA, TABLE_NAME, PRIVILEGE_TYPE, IS_GRANTABLE FROM information_schema.TABLE_PRIVILEGES WHERE GRANTEE = @g", default, ("@g", a.Grantee)))
            Add("TABLE", r[0], r[1], r[2]?.ToString() ?? "", r[3]?.ToString() == "YES");
        foreach (var r in await Conn.Meta.QueryAsync("SELECT TABLE_SCHEMA, TABLE_NAME, PRIVILEGE_TYPE, COLUMN_NAME, IS_GRANTABLE FROM information_schema.COLUMN_PRIVILEGES WHERE GRANTEE = @g", default, ("@g", a.Grantee)))
            Add("TABLE", r[0], r[1], ColumnPrivilege(r[2]?.ToString() ?? "", r[3]?.ToString() ?? ""), r[4]?.ToString() == "YES");
        foreach (var r in await Conn.Meta.QueryAsync("SELECT Db, Routine_name, Routine_type, Proc_priv FROM mysql.procs_priv WHERE User = @u AND Host = @h", default, ("@u", a.User), ("@h", a.Host)))
        {
            if (r[2]?.ToString() is not ("PROCEDURE" or "FUNCTION") and not null) continue;   // packages: left as they are
            foreach (var priv in (r[3]?.ToString() ?? "").ToUpperInvariant().Split(',', StringSplitOptions.RemoveEmptyEntries))
                Add(r[2]!.ToString()!, r[0], r[1], priv == "GRANT" ? "GRANT OPTION" : priv, false);
        }
        return [.. found.Where(f => f.Value.Count > 0).Select(f => new ObjectGrant(f.Key.Kind, f.Key.Schema, f.Key.Name, f.Value))];
    }

    [RelayCommand]
    private void AddRole()
    {
        AddAccount();
        IsRole = true;
        UserName = "newrole";
        Host = "";
        ShowRoles(null, [], NoRole);
    }

    /// <summary>Takes every privilege away (the account stays).</summary>
    [RelayCommand]
    private async Task RevokeAll()
    {
        if (Selected is not { } a) return;
        var sql = $"REVOKE ALL PRIVILEGES, GRANT OPTION FROM {a.Account}";
        if (!await Shell.Dialogs.ConfirmAsync("Revoke all privileges", $"Take every privilege away from {a.Display} on {Conn.Where}? The account can still log in, but do nothing." +
                (IsSelf(a) ? "\n\nTHIS IS THE ACCOUNT YOU ARE USING: you couldn't undo it." : ""), "Revoke All", sql)) return;
        if (await RunAsync([sql])) await LoadAccountAsync(a);
    }

    /// <summary>The account has to choose a new password when it next logs in.</summary>
    [RelayCommand]
    private async Task ExpirePassword()
    {
        if (Selected is not { IsRole: false } a) return;
        var sql = $"ALTER USER {a.Account} PASSWORD EXPIRE";
        if (!await Shell.Dialogs.ConfirmAsync("Expire password", $"{a.Display} will have to set a new password before it can do anything else. Programs that log in with this account will stop working." +
                (IsSelf(a) ? "\n\nThis is the account you are using." : ""), "Expire", sql)) return;
        if (await RunAsync([sql])) await LoadAccountAsync(a);
    }

    [RelayCommand]
    private void AddAccount()
    {
        Selected = null;
        IsRole = false;
        _createUser = "";
        NewAuthIndex = 0;
        ShowLogin("");
        ShowRoles(null, [], NoRole);
        ObjectGrants.Clear();
        ShowObjectPrivileges();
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
        var sql = $"DROP {(a.IsRole ? "ROLE" : "USER")} {a.Account}";
        if (!await Shell.Dialogs.ConfirmAsync("Delete account", $"Delete {(a.IsRole ? "the role" : "the account")} {a.Display} on {Conn.Where}?" +
                (a.IsRole ? " Everyone who has it loses what it gives." : "") + (IsSelf(a) ? "\n\nTHIS IS THE ACCOUNT YOU ARE USING." : ""), "Delete", sql)) return;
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
        var account = IsRole ? new UserAccount(UserName.Trim(), "", true) : new UserAccount(UserName.Trim(), Host.Trim().Length == 0 ? "%" : Host.Trim());
        if (IsRole && !IsNew && Selected is { } was && was.User != account.User)
        {
            Error = "A role can't be renamed: create one with the new name.";
            return;
        }
        if (IsNew && !IsRole && Password.Length == 0 && NewAuthIndex < 2 &&
            !await Shell.Dialogs.ConfirmAsync("No password", $"{account.Display} has no password: ANYONE who can reach the server" +
                (account.Host is "localhost" or "127.0.0.1" or "::1" ? " from its own computer" : account.Host == "%" ? ", from anywhere," : $" from {account.Host}") + " can log in as it. Create it like that?", "Create without a password"))
            return;
        var sql = new List<string>();
        if (IsNew && IsRole) sql.Add($"CREATE ROLE {account.Account}");
        else if (IsNew)
            sql.Add($"CREATE USER {account.Account}" + (NewAuthIndex == 2 ? " IDENTIFIED VIA unix_socket"
                : Password.Length == 0 ? "" : NewAuthIndex == 1 ? $" IDENTIFIED VIA ed25519 USING PASSWORD({SqlQuote.String(Password)})" : $" IDENTIFIED BY {SqlQuote.String(Password)}"));
        else if (Selected is { } old)
        {
            if (old != account) sql.Add($"RENAME USER {old.Account} TO {account.Account}");
            if (Password.Length > 0) sql.Add(AuthMethods.SetPassword(account.Account, _createUser, Password));
        }
        if (IsUser) sql.AddRange(LoginChanges(account.Account));
        if (IsLocked && !_originalLogin.Locked && Selected is { } locking && IsSelf(locking) &&
            !await Shell.Dialogs.ConfirmAsync("Lock account", "This locks the account you are using: you won't be able to connect again.", "Lock it"))
            return;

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
        // …and single tables, columns and routines
        var haveObjects = !IsNew && Selected is not null ? await ReadObjectGrantsAsync(Selected) : [];
        var grants = new List<string>();
        var revokes = new List<string>();
        foreach (var on in haveObjects.Concat(ObjectGrants).Select(g => g.On).Distinct())
            GrantSql.Changes(on, account.Account, haveObjects.FirstOrDefault(g => g.On == on)?.Privileges ?? new HashSet<string>(),
                ObjectGrants.FirstOrDefault(g => g.On == on)?.Privileges ?? new HashSet<string>(), grants, revokes);
        var schemaSql = GrantSql.SchemaChanges(account.Account, current, wanted);
        // every GRANT first: nothing is taken away before what replaces it is there
        sql.AddRange(schemaSql.Where(s => s.StartsWith("GRANT", StringComparison.Ordinal)));
        sql.AddRange(grants);
        sql.AddRange(RoleChanges(account.Account));
        sql.AddRange(schemaSql.Where(s => !s.StartsWith("GRANT", StringComparison.Ordinal)));
        sql.AddRange(revokes);

        if (IsUser && (MaxQueries, MaxUpdates, MaxConnections, MaxUserConnections) != _originalLimits)
            sql.Add($"ALTER USER {account.Account} WITH MAX_QUERIES_PER_HOUR {MaxQueries} MAX_UPDATES_PER_HOUR {MaxUpdates} " +
                    $"MAX_CONNECTIONS_PER_HOUR {MaxConnections} MAX_USER_CONNECTIONS {MaxUserConnections}");

        if (sql.Count == 0)
        {
            await Shell.Dialogs.ShowInfoAsync("Users and Privileges", "No changes to apply.");
            return;
        }
        var review = string.Join(";\n", sql.Select(PasswordMask.Apply)) + ";";
        if (!await Shell.Dialogs.ConfirmAsync("Apply account changes", $"These statements will be run on {Conn.Where}:", "Apply", review)) return;
        if (await RunAsync(sql))
        {
            Password = ConfirmPassword = "";
            Selected = null;   // so choosing it again reads it again
            await LoadAccountsAsync();
            Selected = Accounts.FirstOrDefault(a => a == account);
            if (Selected is null) IsNew = HasAccount = false;   // hidden by the filter: don't leave a "new" form that would CREATE it again
        }
    }

    private async Task<bool> RunAsync(IEnumerable<string> statements)
    {
        foreach (var s in statements)
        {
            var shown = PasswordMask.Apply(s);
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
