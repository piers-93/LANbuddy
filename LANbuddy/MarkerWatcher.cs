namespace LANbuddy;

public sealed class MarkerWatcher : IDisposable
{
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly TaskCompletionSource<string> _found = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string _source;
    private readonly string _desktopMarker;

    public MarkerWatcher(string markerName, string sourcePath)
    {
        _source = Path.GetFullPath(sourcePath);
        _desktopMarker = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), markerName);
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable))
                    continue;
                var watcher = new FileSystemWatcher(drive.Name, markerName)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName
                };
                _watchers.Add(watcher);
                watcher.Created += OnFound;
                watcher.Renamed += OnFound;
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Nicht verfügbare Laufwerke überspringen.
            }
        }
    }

    private void OnFound(object sender, FileSystemEventArgs e)
    {
        if (!string.Equals(e.FullPath, _source, StringComparison.OrdinalIgnoreCase) && File.Exists(e.FullPath))
            _found.TrySetResult(e.FullPath);
    }

    public async Task<string?> WaitAsync(TimeSpan timeout)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            if (await Task.Run(() => File.Exists(_desktopMarker)))
                return _desktopMarker;
            if (await Task.WhenAny(_found.Task, Task.Delay(150)) == _found.Task)
                return await _found.Task;
        } while (elapsed.Elapsed < timeout);
        return null;
    }

    public void Dispose()
    {
        foreach (var watcher in _watchers)
            watcher.Dispose();
    }
}
