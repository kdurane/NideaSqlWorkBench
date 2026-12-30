using System.IO.Pipes;

namespace NideaSqlWorkbench.Core.Connections;

/// <summary>
/// One copy of the app per user: the first keeps a lock file in the data folder open and listens on a local pipe; a second
/// launch asks it to come to the front and exits, whether or not it answers. Two copies would each save the same tab
/// workspaces and settings over each other. The OS drops the lock with the process, so after a crash the next launch is
/// the first again. (Not a named mutex: on Linux and macOS .NET limits its name to one login session, and a desktop
/// gives each app it starts a session of its own, so every copy was the first.)
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly FileStream? _lock;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();

    private SingleInstance(string name, FileStream? held, bool isFirst)
    {
        _pipeName = $"{name}-{Environment.UserName}";
        _lock = held;
        IsFirst = isFirst;
    }

    /// <summary>True if this is the first copy (it then holds the lock until disposed).</summary>
    public bool IsFirst { get; }

    public static SingleInstance Acquire(string name)
    {
        try
        {
            // the file stays when the app closes: deleting it could take it from under a copy that is just starting
            return new SingleInstance(name, new FileStream(AppPaths.File("instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None), true);
        }
        catch (IOException e) when (IsHeldElsewhere(e)) { return new SingleInstance(name, null, false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new SingleInstance(name, null, true); }   // no lock to be had (read-only folder): still start
    }

    /// <summary>Another process has the file open, as opposed to a folder that can't be written.</summary>
    private static bool IsHeldElsewhere(IOException e) =>
        OperatingSystem.IsWindows() ? (e.HResult & 0xFFFF) is 32 or 33   // sharing violation, lock violation
        : e.HResult == (OperatingSystem.IsLinux() ? 11 : 35);   // EWOULDBLOCK

    /// <summary>Asks the running copy to come to the front (a request only); false if it didn't answer.</summary>
    public bool SignalFirst(TimeSpan timeout)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out);
            client.Connect((int)timeout.TotalMilliseconds);
            using var w = new StreamWriter(client);
            w.WriteLine("activate");
            w.Flush();
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The first copy: calls <paramref name="onActivate"/> (on a background thread) each time another launch asks.</summary>
    public void Listen(Action onActivate)
    {
        if (!IsFirst) return;
        _ = Task.Run(async () =>
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(_cts.Token);
                    using var r = new StreamReader(server);
                    if (await r.ReadLineAsync(_cts.Token) == "activate") onActivate();
                }
                catch (OperationCanceledException) { break; }
                catch (Exception) { await Task.Delay(500); }   // a bad client: keep listening
            }
        });
    }

    public void Dispose()
    {
        _cts.Cancel();
        _lock?.Dispose();
    }
}
