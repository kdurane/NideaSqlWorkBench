using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>Opens the administration pages (one tab per page per connection).</summary>
public static class AdminPages
{
    public static WorkbenchDocument? Open(Shell shell, ServerConnection conn, string pageId)
    {
        return pageId switch
        {
            "status" => shell.OpenOrActivate<ServerStatusViewModel>(d => d.Connection == conn, () => new ServerStatusViewModel(conn, shell)),
            "performance" => shell.OpenOrActivate<ServerStatusViewModel>(d => d.Connection == conn, () => new ServerStatusViewModel(conn, shell)),
            "connections" => shell.OpenOrActivate<ClientConnectionsViewModel>(d => d.Connection == conn, () => new ClientConnectionsViewModel(conn, shell)),
            "variables" => shell.OpenOrActivate<VariablesViewModel>(d => d.Connection == conn, () => new VariablesViewModel(conn, shell)),
            "users" => shell.OpenOrActivate<UsersViewModel>(d => d.Connection == conn, () => new UsersViewModel(conn, shell)),
            "export" => shell.OpenOrActivate<DataExportViewModel>(d => d.Connection == conn, () => new DataExportViewModel(conn, shell)),
            "import" => shell.OpenOrActivate<DataImportViewModel>(d => d.Connection == conn, () => new DataImportViewModel(conn, shell)),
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
}
