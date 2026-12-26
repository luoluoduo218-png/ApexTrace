namespace ApexTrace.Storage;

/// <summary>Coalesces file copies and atomic renames. Does not read the data on a watcher thread.</summary>
public sealed class RoadDirectoryMonitor : IDisposable
{
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly object _sync = new();
    private readonly Timer _timer;
    private readonly int _delayMs;
    private bool _pending, _sessions, _closed;

    public RoadDirectoryMonitor(string sessions, string sources, Action<bool> changed, int delayMs = 1500)
    {
        _delayMs = delayMs;
        _timer = new Timer(_ =>
        {
            bool library;
            lock (_sync)
            {
                if (_closed || !_pending) return;
                library = _sessions;
                _pending = _sessions = false;
            }
            changed(library);
        });
        try
        {
            Watch(sessions, true);
            Watch(sources, false);
        }
        catch { Dispose(); throw; }
    }

    private void Watch(string directory, bool sessions)
    {
        Directory.CreateDirectory(directory);
        var watcher = new FileSystemWatcher(directory)
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
        };
        _watchers.Add(watcher);
        bool Matches(string? name) => Path.GetExtension(name)?.ToLowerInvariant() is { } ext &&
            (sessions ? ext == ".apextrace" : ext is ".csv" or ".obj");
        void Signal(object sender, FileSystemEventArgs e)
        {
            if (Matches(e.Name) || e is RenamedEventArgs rename && Matches(rename.OldName)) Schedule(sessions);
        }
        watcher.Created += Signal;
        watcher.Deleted += Signal;
        watcher.Changed += Signal;
        watcher.Renamed += Signal;
        watcher.Error += (_, _) => Schedule(sessions);
        watcher.EnableRaisingEvents = true;
    }

    private void Schedule(bool sessions)
    {
        lock (_sync)
        {
            if (_closed) return;
            _pending = true;
            _sessions |= sessions;
            _timer.Change(_delayMs, Timeout.Infinite);
        }
    }

    public void Dispose()
    {
        lock (_sync) _closed = true;
        _timer.Dispose();
        foreach (var watcher in _watchers) watcher.Dispose();
    }
}
