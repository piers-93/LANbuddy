namespace LANbuddy;

public enum DhcpState { Off, Checking, Running }

public sealed class PeerInfo
{
    public required string Id { get; init; }
    public required string Name { get; set; }
    public required string Ip { get; set; }
    public int Port { get; set; }
    public DateTime LastSeen { get; set; }
    public DhcpState? Dhcp { get; set; }
    public Dictionary<string, DateTime> IpLastSeen { get; } = new();
}

public sealed class ShareItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsDirectory { get; set; }
    public long Size { get; set; }
}

/// <summary>Eintrag in der Dateiliste. Owner == null bedeutet: eigene Freigabe.</summary>
public sealed record FileEntry(PeerInfo? Owner, ShareItem Item, string? LocalPath);

public sealed class Beacon
{
    public DhcpState? Dhcp { get; set; }
    public string? DhcpAddress { get; set; }
    public string App { get; set; } = "LANbuddy";
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public int Port { get; set; }
}

internal static class Protocol
{
    public const int DiscoveryPort = 45454;

    public static void CopyExactly(Stream source, Stream destination, long length, Action<int>? onChunk = null)
    {
        var buffer = new byte[256 * 1024];
        while (length > 0)
        {
            int read = source.Read(buffer, 0, (int)Math.Min(buffer.Length, length));
            if (read <= 0)
                throw new EndOfStreamException(T("Verbindung wurde unerwartet beendet.", "Connection ended unexpectedly."));
            destination.Write(buffer, 0, read);
            length -= read;
            onChunk?.Invoke(read);
        }
    }

    public static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = bytes;
        int unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return $"{size:0.##} {units[unit]}";
    }
}
