using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LANbuddy;

internal sealed record LinkInfo(string Ip, int Prefix, NetworkInterfaceType Type, long Mbps)
{
    public bool HasMask => Prefix is >= 0 and <= 32;
    public string? Mask => HasMask ? Address(MaskBits) : null;
    public string? Broadcast => HasMask && Prefix < 31 ? Address(Bits(Ip) | ~MaskBits) : null;
    private uint MaskBits => Prefix == 0 ? 0 : uint.MaxValue << (32 - Prefix);

    private static uint Bits(string ip) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(IPAddress.Parse(ip).GetAddressBytes());

    private static string Address(uint bits) => $"{bits >> 24}.{(bits >> 16) & 255}.{(bits >> 8) & 255}.{bits & 255}";

    public bool Contains(string ip) => HasMask && (Bits(Ip) & MaskBits) == (Bits(ip) & MaskBits);

    public IEnumerable<string> Compare(LinkInfo other)
    {
        if (!HasMask || !other.HasMask)
        {
            yield return T("Subnetzmaske nicht prüfbar", "Cannot verify subnet mask");
            yield break;
        }
        if (Prefix != other.Prefix)
            yield return T($"Masken verschieden: lokal {Mask}, Gegenstelle {other.Mask}", $"Different masks: local {Mask}, peer {other.Mask}");
        if (Broadcast != null && other.Broadcast != null && Broadcast != other.Broadcast)
            yield return T($"Broadcast verschieden: lokal {Broadcast}, Gegenstelle {other.Broadcast}", $"Different broadcasts: local {Broadcast}, peer {other.Broadcast}");
        if (!Contains(other.Ip) || !other.Contains(Ip))
            yield return T("Kein beidseitig gemeinsames IPv4-Subnetz – Route prüfen", "No shared IPv4 subnet in both directions – check route");
    }

    public static IEnumerable<LinkInfo> Local()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;
            foreach (var address in nic.GetIPProperties().UnicastAddresses)
                if (address.Address.AddressFamily == AddressFamily.InterNetwork)
                    yield return new(address.Address.ToString(), address.PrefixLength, nic.NetworkInterfaceType, nic.Speed / 1_000_000);
        }
    }

    public static LinkInfo For(TcpClient client)
    {
        string ip = ((IPEndPoint)client.Client.LocalEndPoint!).Address.MapToIPv4().ToString();
        return Local().FirstOrDefault(a => a.Ip == ip) ?? new(ip, -1, NetworkInterfaceType.Unknown, 0);
    }
}

internal sealed class NetworkCheck
{
    internal const string Info = "LAN-INFO-1", Speed = "LAN-SPEED-1";
    private const int Bytes = 32 * 1024 * 1024;
    private readonly object _gate = new();
    private long _nextTest;
    private bool _busy;

    public Func<string, bool> IsKnownPeer { get; set; } = _ => false;
    private readonly Dictionary<string, long> _incoming = new();

    public void RecordList(TcpClient client)
    {
        string ip = ((IPEndPoint)client.Client.RemoteEndPoint!).Address.MapToIPv4().ToString();
        if (!IsKnownPeer(ip)) return;
        lock (_incoming)
        {
            long now = Environment.TickCount64;
            foreach (var expired in _incoming.Where(p => now - p.Value > 15000).Select(p => p.Key).ToArray())
                _incoming.Remove(expired);
            _incoming[ip] = now;
        }
    }

    public bool ReceivedList(string ip)
    {
        lock (_incoming)
            return _incoming.TryGetValue(ip, out long last) && Environment.TickCount64 - last <= 15000;
    }

    public void Serve(TcpClient client, string command, BinaryWriter writer)
    {
        if (command == Info)
        {
            var link = LinkInfo.For(client);
            writer.Write(link.Prefix);
            writer.Write((int)link.Type);
            writer.Write(link.Mbps);
            writer.Write(IsKnownPeer(((IPEndPoint)client.Client.RemoteEndPoint!).Address.MapToIPv4().ToString()));
            return;
        }

        string ip = ((IPEndPoint)client.Client.RemoteEndPoint!).Address.MapToIPv4().ToString();
        if (!IsKnownPeer(ip))
        {
            writer.Write(false);
            return;
        }
        lock (_gate)
        {
            if (_busy || Environment.TickCount64 < _nextTest)
            {
                writer.Write(false);
                return;
            }
            _busy = true;
        }
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            using var abort = timeout.Token.Register(client.Dispose);
            var stream = client.GetStream();
            writer.Write(true);
            Protocol.CopyExactly(stream, Stream.Null, Bytes);
            writer.Write(true);
            if (stream.ReadByte() == 1)
                Send(stream);
        }
        finally
        {
            lock (_gate)
            {
                _busy = false;
                _nextTest = Environment.TickCount64 + 10000;
            }
        }
    }

    private static void Send(Stream stream)
    {
        var buffer = new byte[128 * 1024];
        Random.Shared.NextBytes(buffer);
        for (int n = 0; n < Bytes; n += buffer.Length)
            stream.Write(buffer);
    }

    private static TcpClient Connect(PeerInfo peer, CancellationToken token)
    {
        var client = new TcpClient { NoDelay = true };
        try
        {
            client.ConnectAsync(IPAddress.Parse(peer.Ip), peer.Port, token).AsTask().GetAwaiter().GetResult();
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public static (LinkInfo Local, LinkInfo Remote, double Milliseconds, bool? SeenByPeer) Query(PeerInfo peer, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(3000);
        using var client = Connect(peer, timeout.Token);
        using var abort = timeout.Token.Register(client.Dispose);
        var stream = client.GetStream();
        var reader = new BinaryReader(stream);
        var watch = Stopwatch.StartNew();
        new BinaryWriter(stream).Write(Info);
        int prefix = reader.ReadInt32();
        watch.Stop();
        var remote = new LinkInfo(peer.Ip, prefix, (NetworkInterfaceType)reader.ReadInt32(), reader.ReadInt64());
        // Ältere Versionen schließen die Verbindung direkt nach der Linkgeschwindigkeit.
        bool? seen = stream.ReadByte() switch { 1 => true, 0 => false, _ => null };
        return (LinkInfo.For(client), remote, watch.Elapsed.TotalMilliseconds, seen);
    }

    public static string Measure(PeerInfo peer, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(90000);
        using var client = Connect(peer, timeout.Token);
        using var abort = timeout.Token.Register(client.Dispose);
        var stream = client.GetStream();
        new BinaryWriter(stream).Write(Speed);
        int answer = stream.ReadByte();
        if (answer != 1)
            return answer == 0 ? T("Gegenstelle beschäftigt oder eigener PC noch nicht erkannt. Nach 10 Sekunden erneut versuchen.", "Peer busy or this PC not yet detected. Retry in 10 seconds.") : T("Gegenstelle unterstützt den Test nicht.", "Peer does not support this test.");
        var watch = Stopwatch.StartNew();
        Send(stream);
        if (stream.ReadByte() != 1) throw new EndOfStreamException();
        double upload = Bytes / 1e6 / watch.Elapsed.TotalSeconds;
        watch.Restart();
        stream.WriteByte(1);
        Protocol.CopyExactly(stream, Stream.Null, Bytes);
        double download = Bytes / 1e6 / watch.Elapsed.TotalSeconds;
        return $"Upload: {upload:F1} MB/s     Download: {download:F1} MB/s";
    }
}
