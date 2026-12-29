using System.Net.Sockets;
using System.Text.Json;

namespace LANbuddy;

public static class ShareClient
{
    public static async Task<List<ShareItem>> GetListAsync(PeerInfo peer)
    {
        using var client = new TcpClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await client.ConnectAsync(peer.Ip, peer.Port, cts.Token);
        using var stream = client.GetStream();
        stream.ReadTimeout = 5000;
        var writer = new BinaryWriter(stream);
        writer.Write("LIST");
        writer.Flush();
        var reader = new BinaryReader(stream);
        string json = await Task.Run(reader.ReadString);
        return JsonSerializer.Deserialize<List<ShareItem>>(json) ?? [];
    }

    /// <summary>Lädt eine Freigabe (Datei oder Ordner) in das Zielverzeichnis herunter.</summary>
    public static void Download(PeerInfo peer, string shareId, string targetDirectory,
        Action<string, long>? progress = null, CancellationToken cancellationToken = default)
    {
        using var client = new TcpClient();
        if (!client.ConnectAsync(peer.Ip, peer.Port, cancellationToken).AsTask().Wait(TimeSpan.FromSeconds(5)))
            throw new TimeoutException($"{peer.Name} ({peer.Ip}) " + T("antwortet nicht.", "is not responding."));
        using var abort = cancellationToken.Register(client.Dispose);

        using var stream = client.GetStream();
        var writer = new BinaryWriter(stream);
        writer.Write("GET");
        writer.Write(shareId);
        writer.Flush();

        string root = Path.GetFullPath(targetDirectory);
        var reader = new BinaryReader(stream);
        long received = 0;
        try
        {
            while (reader.ReadBoolean())
            {
                string relative = reader.ReadString();
                bool isDir = reader.ReadBoolean();
                string fullPath = Path.GetFullPath(Path.Combine(root, relative));
                if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(T("Ungültiger Pfad empfangen.", "Received an invalid path."));

                if (isDir)
                {
                    Directory.CreateDirectory(fullPath);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                long length = reader.ReadInt64();
                string fileName = Path.GetFileName(fullPath);
                progress?.Invoke(fileName, received);
                using var file = File.Create(fullPath);
                Protocol.CopyExactly(stream, file, length, chunk =>
                {
                    received += chunk;
                    progress?.Invoke(fileName, received);
                });
            }
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
    }
}
