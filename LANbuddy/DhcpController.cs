using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LANbuddy;

internal sealed class DhcpController(PeerDiscovery discovery)
{
    internal sealed record Adapter(string Id, string Name, IPAddress Address, int Index);
    internal sealed record Choice(string Id, string Display)
    {
        public override string ToString() => Display;
    }

    private static IEnumerable<NetworkInterface> Ethernet() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.Supports(NetworkInterfaceComponent.IPv4) &&
                    n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT);

    public static async Task<Choice[]> ChoicesAsync(CancellationToken token)
    {
        var routes = await LocalRoute.ReadAsync(token);
        return (from nic in Ethernet()
                let props = nic.GetIPProperties()
                let index = props.GetIPv4Properties()?.Index
                where routes.Any(r => r.Index == index && r.Hardware && !r.Virtual && !r.Vpn)
                let ips = props.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(a => a.Address)
                select new Choice(nic.Id, $"{nic.Name} – {string.Join(", ", ips)} ({nic.Description})")).ToArray();
    }

    public static Adapter Inspect(string id)
    {
        var adapter = Ethernet().FirstOrDefault(n => n.Id == id) ??
            throw new InvalidOperationException(T("Der gewählte Ethernet-Adapter ist nicht mehr aktiv.", "The selected Ethernet adapter is no longer active."));
        var properties = adapter.GetIPProperties();
        var addresses = properties.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).ToArray();
        if (addresses.Length != 1)
            throw new InvalidOperationException($"{adapter.Name}: " + T("Auf diesem Adapter ist genau eine IPv4-Adresse erforderlich.", "This adapter must have exactly one IPv4 address."));
        var address = addresses[0];
        var ipv4 = properties.GetIPv4Properties();
        if (ipv4 == null || ipv4.IsDhcpEnabled || address.PrefixOrigin != PrefixOrigin.Manual || address.PrefixLength != 24 ||
            address.DuplicateAddressDetectionState != DuplicateAddressDetectionState.Preferred ||
            properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
            throw new InvalidOperationException(T("Erforderlich: Ethernet mit fester privater IPv4, Maske 255.255.255.0 und ohne IPv4-Gateway.", "Ethernet requires a static private IPv4 address, mask 255.255.255.0 and no IPv4 gateway."));
        var b = address.Address.GetAddressBytes();
        if (!(b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168) || b[3] is 0 or 255 or >= 100 and <= 199)
            throw new InvalidOperationException(T("Private Server-IP außerhalb des reservierten Bereichs .100–.199 wählen, z. B. 192.168.1.2.", "Choose a private server IP outside .100–.199, e.g. 192.168.1.2."));
        return new Adapter(id, adapter.Name, address.Address, ipv4.Index);
    }

    private void Check(Adapter adapter, bool running)
    {
        if (discovery.Conflict(adapter.Index, running) is string error) throw new InvalidOperationException(error);
    }

    public async Task RunAsync(Adapter adapter, Action started, CancellationToken token)
    {
        Check(adapter, false);
        var routes = await LocalRoute.ReadAsync(token);
        if (!routes.Any(r => r.Index == adapter.Index && r.Ip == adapter.Address.ToString() && r.Hardware && !r.Virtual && !r.Vpn && r.Gateway.Length == 0))
            throw new InvalidOperationException(T("Kein geeignetes physisches Ethernet ohne Gateway bestätigt.", "No suitable physical Ethernet adapter without a gateway confirmed."));
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)
        {
            ExclusiveAddressUse = true, EnableBroadcast = true
        };
        socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.PacketInformation, true);
        // DHCPDISCOVER kommt an 255.255.255.255. Empfang anhand der Schnittstelle filtern.
        socket.Bind(new IPEndPoint(IPAddress.Any, 67));
        string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LANbuddy", $"leases-{adapter.Address}.json");
        var dhcp = new LanDhcp(adapter.Address, file);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        void Validate()
        {
            if (Inspect(adapter.Id) != adapter) throw new InvalidOperationException(T("Ethernet-Konfiguration geändert. DHCP wurde beendet.", "Ethernet settings changed. DHCP stopped."));
        }
        try
        {
            Validate();
            discovery.Announce(DhcpState.Checking, adapter.Address, adapter.Index);
            for (int i = 0; i < 8; i++)
            {
                await Task.Delay(1000, lifetime.Token);
                Check(adapter, false);
                Validate();
            }
            if (!discovery.EchoRecent)
                throw new InvalidOperationException(T("LANbuddy-Erkennung oder Ethernet-Konfiguration nicht bestätigt.", "Could not confirm LANbuddy discovery or Ethernet settings."));
            discovery.Announce(DhcpState.Running, adapter.Address, adapter.Index);
            await Task.Delay(3000, lifetime.Token);
            Check(adapter, true);
            Validate();
            if (!discovery.EchoRecent) throw new InvalidOperationException(T("DHCP-Ankündigung auf dem gewählten Ethernet-Adapter nicht bestätigt.", "DHCP announcement not confirmed on the selected Ethernet adapter."));
            started();
            byte[] buffer = new byte[1500];
            EndPoint any = new IPEndPoint(IPAddress.Any, 0);
            var pending = socket.ReceiveMessageFromAsync(buffer.AsMemory(), SocketFlags.None, any, lifetime.Token).AsTask();
            var tick = Task.Delay(1000, lifetime.Token);
            while (true)
            {
                await Task.WhenAny(pending, tick);
                lifetime.Token.ThrowIfCancellationRequested();
                Check(adapter, true);
                if (!discovery.EchoRecent) throw new InvalidOperationException(T("LANbuddy-Erkennung ausgefallen.", "LANbuddy discovery failed."));
                if (tick.IsCompleted)
                {
                    Validate();
                    tick = Task.Delay(1000, lifetime.Token);
                }
                if (!pending.IsCompleted) continue;
                var request = await pending;
                if (request.PacketInformation.Interface == adapter.Index && request.RemoteEndPoint is IPEndPoint { Port: 68 } source)
                {
                    var used = discovery.Addresses(adapter.Index);
                    byte[]? reply = dhcp.Reply(buffer.AsSpan(0, request.ReceivedBytes), DateTime.UtcNow, used);
                    if (reply != null)
                    {
                        var destination = source.Address.Equals(IPAddress.Any) ? IPAddress.Broadcast : source.Address;
                        Validate();
                        InterfaceDatagram.Send(socket, reply, new IPEndPoint(destination, 68), adapter.Address, adapter.Index);
                    }
                }
                pending = socket.ReceiveMessageFromAsync(buffer.AsMemory(), SocketFlags.None, any, lifetime.Token).AsTask();
                if (pending.IsCompleted) await Task.Yield();
            }
        }
        finally
        {
            lifetime.Cancel();
            discovery.Announce(DhcpState.Off, adapter.Address, adapter.Index);
        }
    }
}
