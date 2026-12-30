using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using NideaSqlWorkbench.Core.Schema;
using NideaSqlWorkbench.Services;

namespace NideaSqlWorkbench.ViewModels;

/// <summary>A schema on any of the open connections (Compare Schemas, Copy Schema).</summary>
public sealed partial class SchemaPicker : ObservableObject
{
    public SchemaPicker(Shell shell, ServerConnection connection, string? schema)
    {
        Connections = shell.Connections.Open;
        Connection = connection;
        Schema = schema;
    }

    public ObservableCollection<ServerConnection> Connections { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Schemas))]
    public partial ServerConnection? Connection { get; set; }

    public IReadOnlyList<string> Schemas => [.. (Connection?.Schemas.SchemaNames ?? []).Where(s => !SchemaCache.SystemSchemas.Contains(s))];

    [ObservableProperty]
    public partial string? Schema { get; set; }

    partial void OnConnectionChanged(ServerConnection? oldValue, ServerConnection? newValue)
    {
        // the same schema on the other server, when it's there
        if (oldValue is not null && Schema is { } s && !Schemas.Contains(s)) Schema = null;
    }

    public void Reload() => OnPropertyChanged(nameof(Schemas));
}
