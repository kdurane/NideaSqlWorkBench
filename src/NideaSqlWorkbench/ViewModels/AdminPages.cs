using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>Opens the administration pages (one tab per page per connection).</summary>
public static class AdminPages
{
    public static WorkbenchDocument? Open(Shell shell, ServerConnection conn, string pageId)
    {
        return pageId switch
        {
            "status" => shell.OpenOrActivate(d => d.Connection == conn, () => new ServerStatusViewModel(conn, shell)),
            "performance" => shell.OpenOrActivate(d => d.Connection == conn, () => new ServerStatusViewModel(conn, shell)),
            "connections" => shell.OpenOrActivate(d => d.Connection == conn, () => new ClientConnectionsViewModel(conn, shell)),
            "variables" => shell.OpenOrActivate(d => d.Connection == conn, () => new VariablesViewModel(conn, shell)),
            "users" => shell.OpenOrActivate(d => d.Connection == conn, () => new UsersViewModel(conn, shell)),
            "export" => shell.OpenOrActivate(d => d.Connection == conn, () => new DataExportViewModel(conn, shell)),
            "import" => shell.OpenOrActivate(d => d.Connection == conn, () => new DataImportViewModel(conn, shell)),
            "logs" => shell.OpenOrActivate(d => d.Connection == conn, () => new ServerLogsViewModel(conn, shell)),
            "options" => shell.OpenOrActivate(d => d.Connection == conn, () => new OptionsFileViewModel(conn, shell)),
            "service" => shell.OpenOrActivate(d => d.Connection == conn, () => new ServiceControlViewModel(conn, shell)),
            "reports" => shell.OpenOrActivate(d => d.Connection == conn, () => new PerformanceReportsViewModel(conn, shell)),
            "perfsetup" => shell.OpenOrActivate(d => d.Connection == conn, () => new PerformanceSetupViewModel(conn, shell)),
            "search" => shell.OpenOrActivate(d => d.Connection == conn, () => new DataSearchViewModel(conn, shell)),
            "compare" => shell.OpenOrActivate(d => d.Connection == conn, () => new SchemaCompareViewModel(conn, shell)),
            "copy" => shell.OpenOrActivate(d => d.Connection == conn, () => new SchemaCopyViewModel(conn, shell)),
            "tableimport" => OpenTableImport(shell, conn, null, null),
            _ => null,
        };
    }

    /// <summary>A new Table Data Import tab (one per import: several can be set up side by side).</summary>
    public static TableDataImportViewModel OpenTableImport(Shell shell, ServerConnection conn, string? schema, string? table)
    {
        var page = new TableDataImportViewModel(conn, shell, schema, table);
        shell.OpenDocument(page);
        return page;
    }
}

/// <summary>Base for admin pages: a connection and a title "Page - Connection".</summary>
public abstract class AdminPageViewModel : WorkbenchDocument
{
    protected AdminPageViewModel(ServerConnection connection, Shell shell, string page)
    {
        Conn = connection;
        Shell = shell;
        Title = $"{page} - {connection.Name}";
        CanClose = true;
    }

    protected ServerConnection Conn { get; }
    protected Shell Shell { get; }
    public override ServerConnection Connection => Conn;

    /// <summary>What's running in this page and would be cut short by closing it ("The import"), or null.</summary>
    protected virtual string? RunningWork => null;

    protected virtual void StopWork() { }

    public override async Task<bool> ConfirmCloseAsync()
    {
        if (RunningWork is not { } what) return true;
        if (!await Shell.Dialogs.ConfirmAsync("Still running", $"{what} is still running. Stop it and close?", "Stop and close")) return false;
        StopWork();
        for (var i = 0; i < 60 && RunningWork is not null; i++) await Task.Delay(50);   // let it tidy up, but never hold up the exit
        return true;
    }
}
