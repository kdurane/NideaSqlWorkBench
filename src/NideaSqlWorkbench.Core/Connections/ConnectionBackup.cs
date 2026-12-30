using System.Text.Json;
using System.Text.Json.Serialization;

namespace NideaSqlWorkbench.Core.Connections;

/// <summary>Saves the connection list to a file and reads it back (another computer, a backup). Passwords are never in it.</summary>
public static class ConnectionBackup
{
    private const string Format = "nidea-sql-workbench-connections";

    private sealed record Contents(string Format, int Version, List<ConnectionProfile> Connections);

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static string Write(IEnumerable<ConnectionProfile> connections) =>
        JsonSerializer.Serialize(new Contents(Format, 1, [.. connections]), Options);

    /// <summary>Throws <see cref="InvalidDataException"/> when the file isn't one of these.</summary>
    public static List<ConnectionProfile> Read(string json)
    {
        Contents? c;
        try { c = JsonSerializer.Deserialize<Contents>(json, Options); }
        catch (JsonException e) { throw new InvalidDataException("This isn't a connections backup: " + e.Message, e); }
        if (c is not { Format: Format, Connections: not null }) throw new InvalidDataException("This isn't a connections backup.");
        if (c.Version > 1) throw new InvalidDataException("This backup is from a newer version of Nidea SQL Workbench.");
        foreach (var p in c.Connections)
        {
            // a file from somewhere else doesn't get to let its server read this computer's files
            p.AllowLocalInfile = false;
            // nor bring commands to run on the server
            p.StartCommand = p.StopCommand = p.StatusCommand = "";
            if (string.IsNullOrWhiteSpace(p.Id)) p.Id = Guid.NewGuid().ToString();
        }
        return c.Connections;
    }
}
