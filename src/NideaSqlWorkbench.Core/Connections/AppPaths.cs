namespace NideaSqlWorkbench.Core.Connections;

/// <summary>Where the app keeps its per-user files (the OS's application-data folder).</summary>
public static class AppPaths
{
    // DoNotVerify: a new account may have no ~/.config yet, and the plain call then gives "" (a folder beside the app)
    private static readonly string AppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify);

    public static string DataFolder { get; set; } = Path.Combine(AppData, "NideaSqlWorkbench");

    /// <summary>
    /// The app was called MariaDB WorkBench before: moves that data folder (connections, tabs, settings) to the new
    /// one, once, if the new one doesn't exist yet.
    /// </summary>
    public static void MoveOldDataFolder()
    {
        var old = Path.Combine(AppData, "MariaDBWorkBench");
        try
        {
            if (Directory.Exists(old) && !Directory.Exists(DataFolder)) Directory.Move(old, DataFolder);
        }
        catch (IOException) { }
    }

    public static string File(string name)
    {
        CreatePrivate(DataFolder);
        return Path.Combine(DataFolder, name);
    }

    /// <summary>Creates a folder only this user can open: it holds server addresses, scripts and the history of what was run.</summary>
    public static void CreatePrivate(string folder)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);   // the profile folder is private already
        else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>
    /// Takes other users' access away from what earlier versions wrote with the system's default permissions (often
    /// readable by everyone on the computer). Run at startup.
    /// </summary>
    public static void MakePrivate()
    {
        if (OperatingSystem.IsWindows()) return;
        const UnixFileMode others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                                    UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        try
        {
            CreatePrivate(DataFolder);
            var links = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };   // not what a link points to
            foreach (var path in Directory.EnumerateFileSystemEntries(DataFolder, "*", links).Prepend(DataFolder))
            {
                var mode = System.IO.File.GetUnixFileMode(path);
                if ((mode & others) != 0) System.IO.File.SetUnixFileMode(path, mode & ~others);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // a folder on a drive without permissions
    }

    /// <summary>Writes a file of the app's whole or not at all: a crash or full disk leaves the previous one.</summary>
    public static void WriteAtomic(string path, string text)
    {
        var tmp = path + ".tmp";
        System.IO.File.WriteAllText(tmp, text);
        if (!OperatingSystem.IsWindows()) System.IO.File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        System.IO.File.Move(tmp, path, overwrite: true);
    }
}
