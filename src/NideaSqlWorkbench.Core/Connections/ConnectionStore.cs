using System.Text.Json;
using System.Text.Json.Serialization;

namespace NideaSqlWorkbench.Core.Connections;

/// <summary>The saved connections, in connections.json in the app's data folder.</summary>
public sealed class ConnectionStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;

    public ConnectionStore(string? path = null)
    {
        _path = path ?? AppPaths.File("connections.json");
        Load();
    }

    public List<ConnectionProfile> Connections { get; private set; } = [];

    public event Action? Changed;

    private void Load()
    {
        if (!File.Exists(_path)) return;
        try
        {
            Connections = JsonSerializer.Deserialize<List<ConnectionProfile>>(File.ReadAllText(_path), JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            // keep the broken file aside rather than losing it
            File.Copy(_path, _path + ".broken", overwrite: true);
            Connections = [];
        }
    }

    public void Save()
    {
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Connections, JsonOptions));
        File.Move(tmp, _path, overwrite: true);
        Changed?.Invoke();
    }

    public ConnectionProfile? Find(string id) => Connections.FirstOrDefault(c => c.Id == id);

    public void AddOrUpdate(ConnectionProfile profile)
    {
        var i = Connections.FindIndex(c => c.Id == profile.Id);
        if (i >= 0) Connections[i] = profile;
        else Connections.Add(profile);
        Save();
    }

    public void Remove(ConnectionProfile profile)
    {
        Connections.RemoveAll(c => c.Id == profile.Id);
        Save();
    }
}
