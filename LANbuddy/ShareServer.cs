using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace LANbuddy;

/// <summary>
/// Stellt die eigenen Freigaben per TCP bereit.
/// Protokoll (BinaryWriter): "LIST" -> JSON-String | "GET", id -> Folge von Einträgen
/// (bool weiter, string relPfad, bool istOrdner, [long Länge, Bytes]) abgeschlossen mit false.
/// </summary>
public sealed class ShareServer : IDisposable
{
    private sealed record Entry(string Path, ShareItem Item);

    private readonly TcpListener _listener = new(IPAddress.Any, 0);
    private readonly ConcurrentDictionary<string, Entry> _shares = new();

    public int Port { get; private set; }
    internal NetworkCheck Diagnostics { get; } = new();

    public void Start()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = AcceptLoopAsync();
    }

    public void Add(string path)
    {
        path = Path.GetFullPath(path);
        if (_shares.Values.Any(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase)))
            return;

        bool isDir = Directory.Exists(path);
        if (!isDir && !File.Exists(path))
            return;

        var item = new ShareItem
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar)) is { Length: > 0 } n ? n : path,
            IsDirectory = isDir,
            Size = isDir ? GetDirectorySize(path) : new FileInfo(path).Length
        };
        _shares[item.Id] = new Entry(path, item);
    }

    public void Remove(string id) => _shares.TryRemove(id, out _);

    public List<FileEntry> GetOwnEntries() =>
        _shares.Values.Select(e => new FileEntry(null, e.Item, e.Path)).ToList();

    private static long GetDirectorySize(string path)
    {
        try
        {
            return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                .Sum(f => new FileInfo(f).Length);
        }
        catch
        {
            return 0;
        }
    }

    private async Task AcceptLoopAsync()
    {
        while (true)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync();
            }
            catch
            {
                return;
            }
            _ = Task.Run(() => Handle(client));
        }
    }

    private void Handle(TcpClient client)
    {
        try
        {
            using (client)
            using (var stream = client.GetStream())
            {
                var reader = new BinaryReader(stream);
                var writer = new BinaryWriter(stream);
                string command = reader.ReadString();
                if (command is NetworkCheck.Info or NetworkCheck.Speed)
                {
                    Diagnostics.Serve(client, command, writer);
                }
                else if (command == "LIST")
                {
                    Diagnostics.RecordList(client);
                    writer.Write(JsonSerializer.Serialize(_shares.Values.Select(e => e.Item).ToList()));
                }
                else if (command == "GET")
                {
                    string id = reader.ReadString();
                    if (_shares.TryGetValue(id, out var entry))
                        SendTree(writer, stream, entry);
                    writer.Write(false);
                }
                writer.Flush();
            }
        }
        catch
        {
            // Verbindung abgebrochen – ignorieren.
        }
    }

    private static void SendTree(BinaryWriter writer, Stream stream, Entry entry)
    {
        string name = entry.Item.Name;
        if (!entry.Item.IsDirectory)
        {
            SendFile(writer, stream, entry.Path, name);
            return;
        }

        writer.Write(true);
        writer.Write(name);
        writer.Write(true);

        foreach (var dir in Directory.EnumerateDirectories(entry.Path, "*", SearchOption.AllDirectories))
        {
            writer.Write(true);
            writer.Write(Path.Combine(name, Path.GetRelativePath(entry.Path, dir)));
            writer.Write(true);
        }

        foreach (var file in Directory.EnumerateFiles(entry.Path, "*", SearchOption.AllDirectories))
            SendFile(writer, stream, file, Path.Combine(name, Path.GetRelativePath(entry.Path, file)));
    }

    private static void SendFile(BinaryWriter writer, Stream stream, string path, string relativePath)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        long length = file.Length;
        writer.Write(true);
        writer.Write(relativePath);
        writer.Write(false);
        writer.Write(length);
        writer.Flush();
        Protocol.CopyExactly(file, stream, length);
    }

    public void Dispose() => _listener.Stop();
}
