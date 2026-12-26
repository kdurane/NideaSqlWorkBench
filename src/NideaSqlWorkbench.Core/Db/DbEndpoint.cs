using NideaSqlWorkbench.Core.Connections;
using MySqlConnector;

namespace NideaSqlWorkbench.Core.Db;

/// <summary>
/// Where to open extra connections for a profile (dumps, restores, imports): the password it was opened with, and the
/// local end of its SSH tunnel when it has one (<see cref="Host"/>/<see cref="Port"/> replace the profile's).
/// </summary>
public sealed record DbEndpoint(ConnectionProfile Profile, string? Password, string? Host = null, int? Port = null,
    Func<CancellationToken, Task>? BeforeConnect = null)
{
    /// <summary>Call before opening a connection from <see cref="Build"/> (brings a dropped SSH tunnel back).</summary>
    public Task PrepareAsync(CancellationToken ct) => BeforeConnect?.Invoke(ct) ?? Task.CompletedTask;

    public MySqlConnectionStringBuilder Build(string? database = null) =>
        ConnectionFactory.Build(Profile, Password, database, Host, Port);

    public DbSession NewSession() => new(Profile, Password, Host, Port, BeforeConnect);
}
