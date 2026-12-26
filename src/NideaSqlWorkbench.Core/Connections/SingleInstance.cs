using System.IO.Pipes;

namespace NideaSqlWorkbench.Core.Connections;

/// <summary>
/// One copy of the app per user: the first holds a named mutex and listens on a local pipe; a second launch asks it to
/// come to the front and exits, whether or not it answers. Two copies would each save the same tab workspaces and
/// settings over each other. The mutex goes with the process, so after a crash the next launch is the first again.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();
    private bool _owned;

    private SingleInstance(string name)
    {
        var id = $"{name}-{Environment.UserName}";
        _pipeName = id;
        _mutex = new Mutex(false, id);
    }

    /// <summary>True if this is the first copy (it then owns the name until disposed).</summary>
    public bool IsFirst => _owned;

    public static SingleInstance Acquire(string name)
    {
        var s = new SingleInstance(name);
        try { s._owned = s._mutex.WaitOne(0); }
        catch (AbandonedMutexException) { s._owned = true; }   // the last owner died without letting go: ours now
        return s;
    }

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
        if (!_owned) return;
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
        if (_owned)
        {
            // released by the thread that took it; on another thread (or already gone) the OS frees it at exit
            try { _mutex.ReleaseMutex(); } catch (Exception e) when (e is ApplicationException or InvalidOperationException) { }
        }
        _mutex.Dispose();
    }
}
