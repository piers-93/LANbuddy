using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace LANbuddy;

/// <summary>Findet andere LANbuddy-Instanzen per UDP-Broadcast.</summary>
public sealed class PeerDiscovery : IDisposable
{
    private static readonly TimeSpan PeerTimeout = TimeSpan.FromSeconds(7);

    private readonly ConcurrentDictionary<string, PeerInfo> _peers = new();
    private readonly string _instanceId = Guid.NewGuid().ToString("N");
    private UdpClient? _udp;
    private System.Threading.Timer? _timer;
    private int _tcpPort;
    private sealed record Announcement(DhcpState State, IPAddress Address, int Index);
    private volatile Announcement? _announcement;
    private readonly ConcurrentDictionary<(int Index, string Id, string Ip), (DhcpState? State, string Name, long Time)> _observed = new();
    private long _lastEcho;

    internal void Announce(DhcpState state, IPAddress address, int index)
    {
        Interlocked.Exchange(ref _lastEcho, 0);
        _announcement = state == DhcpState.Off ? null : new Announcement(state, address, index);
    }

    internal bool EchoRecent => Interlocked.Read(ref _lastEcho) is var time && time > 0 && Environment.TickCount64 - time < 6500;

    internal HashSet<string> Addresses(int index) => _observed.Keys.Where(k => k.Index == index).Select(k => k.Ip).ToHashSet();

    internal string? Conflict(int index, bool running)
    {
        foreach (var (key, peer) in _observed)
        {
            if (key.Index != index || peer.State == DhcpState.Off || (running && peer.State == DhcpState.Checking)) continue;
            string reason = peer.State switch
            {
                DhcpState.Running => T("DHCP läuft bereits", "DHCP is already running"),
                DhcpState.Checking => T("DHCP-Start wird geprüft", "DHCP startup check in progress"),
                _ => T("DHCP-Status unbekannt – LANbuddy aktualisieren", "Unknown DHCP status – update LANbuddy")
            };
            return $"{peer.Name} ({key.Ip}): {reason}";
        }
        return null;
    }

    public event Action? PeersChanged;

    public IReadOnlyList<PeerInfo> Peers => _peers.Values.OrderBy(p => p.Name).ToList();

    public void Start(int tcpPort)
    {
        _tcpPort = tcpPort;

        _udp = new UdpClient();
        _udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.PacketInformation, true);
        _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _udp.Client.Bind(new IPEndPoint(IPAddress.Any, Protocol.DiscoveryPort));
        _udp.EnableBroadcast = true;

        _ = ReceiveLoopAsync();
        _timer = new System.Threading.Timer(_ => Tick(), null, 0, 2000);
    }

    public static IEnumerable<IPAddress> GetLocalAddresses(bool broadcast)
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;

            foreach (var addr in nic.GetIPProperties().UnicastAddresses)
            {
                if (addr.Address.AddressFamily != AddressFamily.InterNetwork)
                    continue;
                if (!broadcast)
                {
                    yield return addr.Address;
                    continue;
                }

                byte[] ip = addr.Address.GetAddressBytes();
                byte[] mask = addr.IPv4Mask.GetAddressBytes();
                for (int i = 0; i < 4; i++)
                    ip[i] |= (byte)~mask[i];
                yield return new IPAddress(ip);
            }
        }
    }

    private void Tick()
    {
        var udp = _udp;
        if (udp == null)
            return;

        var active = _announcement;
        byte[] beacon = JsonSerializer.SerializeToUtf8Bytes(new Beacon
        {
            Id = _instanceId, Name = Environment.MachineName, Port = _tcpPort,
            Dhcp = active?.State ?? DhcpState.Off, DhcpAddress = active?.Address.ToString()
        });
        if (active != null)
        {
            try
            {
                InterfaceDatagram.Send(udp.Client, beacon, new IPEndPoint(IPAddress.Broadcast, Protocol.DiscoveryPort), active.Address, active.Index);
            }
            catch (Exception) when (_udp == null) { return; }
            catch (Exception ex) when (ex is SocketException or IOException or EntryPointNotFoundException)
            {
                Interlocked.Exchange(ref _lastEcho, 0);
                return;
            }
        }
        foreach (var pair in _observed)
            if (Environment.TickCount64 - pair.Value.Time > PeerTimeout.TotalMilliseconds)
                _observed.TryRemove(pair);
        var targets = GetLocalAddresses(true).Append(IPAddress.Broadcast).Distinct();
        foreach (var target in targets)
        {
            try
            {
                udp.Send(beacon, beacon.Length, new IPEndPoint(target, Protocol.DiscoveryPort));
            }
            catch
            {
                // Netzwerkadapter evtl. nicht verfügbar.
            }
        }

        bool removed = false;
        foreach (var peer in _peers.Values)
        {
            if (DateTime.UtcNow - peer.LastSeen > PeerTimeout)
                removed |= _peers.TryRemove(peer.Id, out _);
        }
        if (removed)
            PeersChanged?.Invoke();
    }

    private async Task ReceiveLoopAsync()
    {
        var buffer = new byte[65535];
        EndPoint any = new IPEndPoint(IPAddress.Any, 0);
        while (_udp != null)
        {
            SocketReceiveMessageFromResult result;
            try
            {
                result = await _udp.Client.ReceiveMessageFromAsync(buffer.AsMemory(), SocketFlags.None, any);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }

            Beacon? beacon;
            try
            {
                beacon = JsonSerializer.Deserialize<Beacon>(buffer.AsSpan(0, result.ReceivedBytes));
            }
            catch
            {
                continue;
            }
            if (beacon == null || beacon.App != "LANbuddy" || string.IsNullOrEmpty(beacon.Id))
                continue;
            var source = ((IPEndPoint)result.RemoteEndPoint).Address;
            int index = result.PacketInformation.Interface;
            if (beacon.Id == _instanceId)
            {
                var active = _announcement;
                if (active != null && index == active.Index && source.Equals(active.Address) && beacon.Dhcp == active.State)
                    Interlocked.Exchange(ref _lastEcho, Environment.TickCount64);
                continue;
            }

            string ip = source.ToString();
            if (beacon.DhcpAddress != null && beacon.DhcpAddress != ip) beacon.Dhcp = DhcpState.Off;
            _observed[(index, beacon.Id, ip)] = (beacon.Dhcp, beacon.Name, Environment.TickCount64);
            var now = DateTime.UtcNow;
            bool changed = false;
            var peer = _peers.GetOrAdd(beacon.Id, id =>
            {
                changed = true;
                return new PeerInfo { Id = id, Name = beacon.Name, Ip = ip, Port = beacon.Port };
            });
            peer.IpLastSeen[ip] = now;
            if (peer.Dhcp != beacon.Dhcp)
            {
                peer.Dhcp = beacon.Dhcp;
                changed = true;
            }

            // Rechner mit mehreren Netzwerkkarten senden von verschiedenen IPs.
            // Die angezeigte IP nur wechseln, wenn die bisherige nicht mehr gehört wird.
            bool currentIpAlive = peer.IpLastSeen.TryGetValue(peer.Ip, out var seen) && now - seen < PeerTimeout;
            if (!currentIpAlive && peer.Ip != ip)
            {
                peer.Ip = ip;
                changed = true;
            }
            if (peer.Name != beacon.Name || peer.Port != beacon.Port)
            {
                peer.Name = beacon.Name;
                peer.Port = beacon.Port;
                changed = true;
            }
            peer.LastSeen = now;
            if (changed)
                PeersChanged?.Invoke();
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        var udp = _udp;
        _udp = null;
        udp?.Dispose();
    }
}
