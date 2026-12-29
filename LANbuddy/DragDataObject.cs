namespace LANbuddy;

/// <summary>
/// Drag-Daten für das Herausziehen von Dateien. Für Remote-Dateien wird dem Ziel (z. B. Explorer)
/// nur eine kleine Platzhalter-Datei übergeben, damit der Drop sofort zurückkehrt.
/// Anschließend wird ermittelt, wohin der Platzhalter kopiert wurde, und dort im Hintergrund heruntergeladen.
/// </summary>
public sealed class DeferredFileDataObject : IDataObject
{
    public const string InternalFormat = "LANbuddyInternal";

    private readonly string[] _paths;

    public DeferredFileDataObject(List<FileEntry> entries)
    {
        Entries = entries;
        var paths = entries.Where(e => e.LocalPath != null).Select(e => e.LocalPath!).ToList();
        if (entries.Any(e => e.Owner != null))
        {
            MarkerName = $"LANbuddy-Download-{Guid.NewGuid():N}.tmp";
            string dir = Path.Combine(Path.GetTempPath(), "LANbuddy");
            Directory.CreateDirectory(dir);
            MarkerPath = Path.Combine(dir, MarkerName);
            File.WriteAllBytes(MarkerPath, []);
            paths.Add(MarkerPath);
        }
        _paths = paths.ToArray();
    }

    public List<FileEntry> Entries { get; }

    /// <summary>Dateiname des Platzhalters, oder null wenn nur eigene Dateien gezogen werden.</summary>
    public string? MarkerName { get; }
    public string? MarkerPath { get; }

    public object? GetData(string format, bool autoConvert)
    {
        if (format == InternalFormat)
            return true;
        return format == DataFormats.FileDrop ? _paths : null;
    }

    public object? GetData(string format) => GetData(format, true);
    public object? GetData(Type format) => GetData(format.FullName!, true);
    public bool GetDataPresent(string format, bool autoConvert) => format == DataFormats.FileDrop || format == InternalFormat;
    public bool GetDataPresent(string format) => GetDataPresent(format, true);
    public bool GetDataPresent(Type format) => GetDataPresent(format.FullName!, true);
    public string[] GetFormats(bool autoConvert) => [DataFormats.FileDrop, InternalFormat];
    public string[] GetFormats() => GetFormats(true);
    public void SetData(string format, bool autoConvert, object? data) { }
    public void SetData(string format, object? data) { }
    public void SetData(Type format, object? data) { }
    public void SetData(object? data) { }
}
