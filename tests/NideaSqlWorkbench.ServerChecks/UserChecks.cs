using NideaSqlWorkbench.ViewModels;
using static NideaSqlWorkbench.ServerChecks.CheckContext;

namespace NideaSqlWorkbench.ServerChecks;

/// <summary>Users and Privileges: what Apply does to accounts, roles and grants.</summary>
internal static class UserChecks
{
    private const string A = Prefix + "a", B = Prefix + "b", R = Prefix + "role";

    public static void Run(CheckContext c)
    {
        void Clean() => c.Sql($"DROP USER IF EXISTS {A}, {B}, {B}2; DROP ROLE IF EXISTS {R}");
        Clean();
        c.Sql("CREATE TABLE t(a int, b int); CREATE PROCEDURE p() SELECT 1");
        try { Checks(c); }
        finally { Clean(); }
    }

    private static void Checks(CheckContext c)
    {
        c.Sql($"CREATE USER {A} IDENTIFIED VIA unix_socket OR mysql_native_password USING PASSWORD('old')");
        c.Sql($"GRANT SELECT, INSERT ON {c.Schema}.* TO {A}");
        var page = new UsersViewModel(c.Connection, c.Shell);
        PumpUntil(() => page.Accounts.Any(a => a.User == A));
        Pump(200);
        string Grants(string who) => string.Join("\n", c.Rows($"SHOW GRANTS FOR {who}").Select(r => r[0]));
        void Select(string user)
        {
            page.Selected = null;
            page.Selected = page.Accounts.First(a => a.User == user);
            PumpUntil(() => page.UserName == user && page.Grants.Contains(user));
            Pump(200);
        }
        List<string> Apply()
        {
            c.Dialogs.Details.Clear();
            c.Dialogs.Questions.Clear();
            Await(page.ApplyCommand.ExecuteAsync(null));
            Pump(300);
            c.Check("  (no error)", page.Error.Length == 0, page.Error);
            return [.. (c.Dialogs.Details.LastOrDefault() ?? "").Split('\n').Where(l => l.EndsWith(';'))];
        }

        Select(A);
        page.Password = page.ConfirmPassword = "new'pw";
        var sql = Apply();
        var create = c.Value($"SHOW CREATE USER {A}");
        c.Check("a new password keeps the other ways in", create.Contains("VIA unix_socket OR mysql_native_password USING '*") && c.Value($"SELECT PASSWORD('new''pw')") is { } hash && create.Contains(hash), create);
        c.Check("  and isn't shown", !string.Join("\n", c.Dialogs.Details).Contains("new'") && !string.Join("\n", c.Dialogs.Details).Contains("new''"), string.Join("\n", c.Dialogs.Details));

        page.NewGrantSchema = c.Schema;
        foreach (var p in page.NewSchemaPrivileges) p.IsChecked = p.Name is "SELECT" or "INSERT" or "UPDATE";
        page.AddSchemaGrantCommand.Execute(null);
        sql = Apply();
        c.Check("adding a schema privilege revokes nothing", sql is [var only] && only.StartsWith("GRANT UPDATE ON "), string.Join("\n", sql));
        foreach (var p in page.NewSchemaPrivileges) p.IsChecked = p.Name is "SELECT" or "DELETE";
        page.AddSchemaGrantCommand.Execute(null);
        sql = Apply();
        c.Check("a change grants first and revokes just the difference", sql is [var g, var r] && g.StartsWith("GRANT DELETE ON ") && r.StartsWith("REVOKE INSERT, UPDATE ON "), string.Join("\n", sql));
        c.Check("  as wanted", Grants(A).Contains("GRANT SELECT, DELETE ON "), Grants(A));

        // objects
        page.ObjectSchema = c.Schema;
        PumpUntil(() => page.ObjectNames.Count >= 2);
        page.ObjectName = "t";
        PumpUntil(() => page.ColumnNames.Count == 3);
        page.ObjectColumn = "a";
        page.ObjectPrivileges.First(p => p.Name == "UPDATE").IsChecked = true;
        page.SetObjectGrantCommand.Execute(null);
        page.ObjectColumn = "(all columns)";
        page.ObjectPrivileges.First(p => p.Name == "INSERT").IsChecked = true;
        page.SetObjectGrantCommand.Execute(null);
        page.ObjectName = "p  (procedure)";
        Pump(100);
        page.ObjectPrivileges.First(p => p.Name == "EXECUTE").IsChecked = true;
        page.SetObjectGrantCommand.Execute(null);
        Apply();
        c.Check("table, column and routine privileges", Grants(A).Contains($"INSERT, UPDATE (`a`) ON `{c.Schema}`.`t`") && Grants(A).Contains($"EXECUTE ON PROCEDURE `{c.Schema}`.`p`"), Grants(A));
        Select(A);
        c.Dialogs.Questions.Clear();
        Await(page.ApplyCommand.ExecuteAsync(null));
        c.Check("  read back the same (nothing to apply)", c.Dialogs.Questions is ["Users and Privileges"], string.Join("\n", c.Dialogs.Details));
        page.SelectedObjectGrant = page.ObjectGrants.First(x => x.Kind == "TABLE");
        page.RemoveObjectGrantCommand.Execute(null);
        Apply();
        c.Check("  and revoked", !Grants(A).Contains($"`{c.Schema}`.`t`"), Grants(A));

        // roles
        page.AddRoleCommand.Execute(null);
        page.UserName = R;
        page.Privileges.First(p => p.Name == "PROCESS").IsChecked = true;
        Apply();
        c.Check("a role is created with its privileges", Grants(R).Contains($"GRANT PROCESS ON *.* TO `{R}`"), Grants(R));
        Select(R);
        c.Check("  and read back", page.IsRole && page.Privileges.First(p => p.Name == "PROCESS").IsChecked && page.Privileges.Count(p => p.IsChecked) == 1);
        Select(A);
        page.Roles.First(x => x.Name == R).IsAdmin = true;
        page.DefaultRole = R;
        Apply();
        c.Check("  given with admin option, as default", Grants(A).Contains($"GRANT `{R}` TO `{A}`@`%` WITH ADMIN OPTION") && Grants(A).Contains($"SET DEFAULT ROLE `{R}`"), Grants(A));
        Select(A);
        page.Roles.First(x => x.Name == R).IsAdmin = false;
        Apply();
        c.Check("  admin option taken back alone", Grants(A).Contains($"GRANT `{R}` TO `{A}`@`%`") && !Grants(A).Contains("ADMIN"), Grants(A));

        // login options
        Select(A);
        page.IsLocked = true;
        page.RequireIndex = 1;
        page.ExpiryIndex = 2;
        page.ExpiryDays = 30;
        Apply();
        create = c.Value($"SHOW CREATE USER {A}");
        c.Check("locked, TLS required, password expires", create.Contains("REQUIRE SSL") && create.Contains("ACCOUNT LOCK") && create.Contains("INTERVAL 30 DAY") && create.Contains("unix_socket"), create);
        Select(A);
        c.Check("  read back", page is { IsLocked: true, RequireIndex: 1, ExpiryIndex: 2, ExpiryDays: 30 });

        // no password
        page.AddAccountCommand.Execute(null);
        page.UserName = B;
        c.Dialogs.Answer = q => q != "No password";
        c.Dialogs.Questions.Clear();
        Await(page.ApplyCommand.ExecuteAsync(null));
        c.Check("an account without a password asks first", c.Dialogs.Questions is ["No password"] && c.Value($"SELECT COUNT(*) FROM mysql.user WHERE User = '{B}'") == "0");
        c.Dialogs.Answer = _ => true;
        page.Password = page.ConfirmPassword = "back\\slash";
        Apply();
        c.Check("  a password with a backslash is the one typed", c.Value($"SHOW CREATE USER {B}").Contains(c.Value(@"SELECT PASSWORD('back\\slash')")));
        Select(B);
        page.UserName = B + "2";
        Apply();
        c.Same("  renamed", "1", c.Value($"SELECT COUNT(*) FROM mysql.user WHERE User = '{B}2'"));
        Select(A);
        Await(page.RevokeAllCommand.ExecuteAsync(null));
        c.Check("revoke all", !Grants(A).Contains(c.Schema), Grants(A));
        Select(R);
        Await(page.DeleteAccountCommand.ExecuteAsync(null));
        c.Same("drop role", "0", c.Value($"SELECT COUNT(*) FROM mysql.user WHERE User = '{R}'"));
    }
}
