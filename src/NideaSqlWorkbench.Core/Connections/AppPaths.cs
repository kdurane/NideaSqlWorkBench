namespace NideaSqlWorkbench.Core.Connections;

/// <summary>Where the app keeps its per-user files (the OS's application-data folder).</summary>
public static class AppPaths
{
    public static string DataFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NideaSqlWorkbench");

    /// <summary>
    /// The app was called MariaDB WorkBench before: moves that data folder (connections, tabs, settings) to the new
    /// one, once, if the new one doesn't exist yet.
    /// </summary>
    public static void MoveOldDataFolder()
    {
        var old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MariaDBWorkBench");
        try
        {
            if (Directory.Exists(old) && !Directory.Exists(DataFolder)) Directory.Move(old, DataFolder);
        }
        catch (IOException) { }
    }

    public static string File(string name)
    {
        Directory.CreateDirectory(DataFolder);
        return Path.Combine(DataFolder, name);
    }
}
