using System.Buffers.Binary;
using System.Net;
using System.Text.Json;

namespace LANbuddy;

internal sealed class LanDhcp
{
    internal sealed record Lease(string Client, DateTime Until);
    private readonly Dictionary<int, Lease> _leases;
    private readonly byte[] _server;
    private readonly string? _file;
    private const int Seconds = 300;

    public LanDhcp(IPAddress server, string? file)
    {
        _server = server.GetAddressBytes();
        _file = file;
        _leases = file != null && File.Exists(file)
            ? JsonSerializer.Deserialize<Dictionary<int, Lease>>(File.ReadAllText(file)) ?? throw new InvalidDataException()
            : new();
    }

    private void Save()
    {
        if (_file == null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(_leases));
        File.Move(_file + ".tmp", _file, true);
    }

    public byte[]? Reply(ReadOnlySpan<byte> packet, DateTime now, HashSet<string> occupied)
    {
        if (packet.Length < 244 || packet[0] != 1 || packet[1] != 1 || packet[2] != 6 || packet[3] != 0 ||
            BinaryPrimitives.ReadUInt32BigEndian(packet[24..]) != 0 || BinaryPrimitives.ReadUInt32BigEndian(packet[236..]) != 0x63825363)
            return null;
        string client = Convert.ToHexString(packet.Slice(28, 6));
        byte type = 0;
        bool end = false, selected = false;
        ReadOnlySpan<byte> requested = packet.Slice(12, 4);
        for (int i = 240; i < packet.Length;)
        {
            byte code = packet[i++];
            if (code == 255) { end = true; break; }
            if (code == 0) continue;
            if (i >= packet.Length) return null;
            int size = packet[i++];
            if (size > packet.Length - i) return null;
            var value = packet.Slice(i, size);
            i += size;
            if (code == 53 && size == 1) type = value[0];
            if (code == 54)
            {
                if (!value.SequenceEqual(_server)) return null;
                selected = true;
            }
            if (code == 50 && size == 4) requested = value;
        }
        if (!end || type is not (1 or 3 or 4 or 7)) return null;
        foreach (var old in _leases.Where(p => p.Value.Until <= now).Select(p => p.Key).ToArray())
            _leases.Remove(old);
        int host = _leases.FirstOrDefault(p => p.Value.Client == client).Key;
        if (type != 1 && (host == 0 || !requested[..3].SequenceEqual(_server.AsSpan(0, 3)) || requested[3] != host))
            return null;
        if (type is 4 or 7)
        {
            if (!selected) return null;
            if (type == 7) _leases.Remove(host);
            else _leases[host] = new Lease("declined", now.AddMinutes(10));
            Save();
            return null;
        }
        if (host == 0)
        {
            host = Enumerable.Range(100, 100).FirstOrDefault(h => !_leases.ContainsKey(h) && !occupied.Contains($"{_server[0]}.{_server[1]}.{_server[2]}.{h}"));
            if (host == 0) return null;
            _leases[host] = new Lease(client, now.AddSeconds(30));
        }
        if (type == 3)
        {
            _leases[host] = new Lease(client, now.AddSeconds(Seconds));
            Save();
        }
        var reply = new byte[300];
        packet[..12].CopyTo(reply);
        reply[0] = 2;
        _server.AsSpan(0, 3).CopyTo(reply.AsSpan(16));
        reply[19] = (byte)host;
        packet.Slice(28, 6).CopyTo(reply.AsSpan(28));
        packet.Slice(236, 4).CopyTo(reply.AsSpan(236));
        byte[] options = [53, 1, (byte)(type == 1 ? 2 : 5), 54, 4, .. _server, 51, 4, 0, 0, Seconds >> 8, Seconds & 255, 1, 4, 255, 255, 255, 0, 255];
        options.CopyTo(reply, 240);
        return reply;
    }
}
