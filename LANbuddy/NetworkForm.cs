using System.Net.NetworkInformation;

namespace LANbuddy;

internal sealed class NetworkForm : Form
{
    private readonly PeerDiscovery _discovery;
    private readonly NetworkCheck _check;
    private readonly Label _summary = new() { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8) };
    private readonly TextBox _details = new() { Dock = DockStyle.Bottom, Multiline = true, ReadOnly = true, Height = 78, ScrollBars = ScrollBars.Vertical };
    private LocalRoute[] _routes = [];
    private long _nextRead;
    private readonly ListView _list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, ShowItemToolTips = true };
    private readonly Label _result = new() { AutoSize = true, UseMnemonic = false };
    private readonly Label _hint = new() { AutoSize = true };
    private readonly Button _start = new() { AutoSize = true };
    private readonly Button _stop = new() { Text = "Abbrechen", AutoSize = true, Enabled = false };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 5000 };
    private readonly CancellationTokenSource _life = new();
    private CancellationTokenSource? _test;
    private bool _refreshing;

    public NetworkForm(PeerDiscovery discovery, NetworkCheck check)
    {
        _discovery = discovery;
        _check = check;
        Text = "LANbuddy – Netzwerkdiagnose";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(1230, 560);
        MinimumSize = new Size(800, 380);
        _list.Columns.Add("Computer", 160);
        _list.Columns.Add("IPv4 / Präfix", 155);
        _list.Columns.Add("Subnetzmaske", 132);
        _list.Columns.Add("Broadcast", 132);
        _list.Columns.Add("Adapter", 110);
        _list.Columns.Add("Link", 105);
        _list.Columns.Add("App-Antwort", 105);
        _list.Columns.Add("Status und Hinweise", 390);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(8) };
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        buttons.Controls.AddRange([_start, _stop]);
        footer.Controls.AddRange([
            _hint,
            buttons, _result]);
        Controls.Add(_list);
        Controls.Add(_summary);
        Controls.Add(_details);
        Controls.Add(footer);
        _list.SelectedIndexChanged += (_, _) => _details.Text = _list.SelectedItems.Count == 1
            ? _list.SelectedItems[0].ToolTipText : DetailsHint;
        ApplyLanguage();
        _start.Click += async (_, _) => await TestAsync();
        _stop.Click += (_, _) => _test?.Cancel();
        _timer.Tick += async (_, _) => await RefreshAsync();
        Shown += async (_, _) => { _timer.Start(); await RefreshAsync(); };
    }

    private static string DetailsHint => T("Computer auswählen für Details. Geprüft wird LANbuddy, nicht die Firewallregel des Spiels.", "Select a computer for details. This checks LANbuddy, not the game's firewall rules.");

    internal void ApplyLanguage()
    {
        Text = T("LANbuddy – Netzwerkdiagnose", "LANbuddy – Network diagnostics");
        _start.Text = T("Geschwindigkeit testen", "Test speed");
        _stop.Text = T("Abbrechen", "Cancel");
        _list.Columns[1].Text = T("IPv4 / Präfix", "IPv4 / Prefix");
        _list.Columns[2].Text = T("Subnetzmaske", "Subnet mask");
        _list.Columns[6].Text = T("App-Antwort", "App response");
        _list.Columns[7].Text = T("Status und Hinweise", "Status and tips");
        _hint.Text = T("Computer auswählen und direkt testen (2 × 32 MiB). Am Ziel muss nur LANbuddy laufen.", "Select a computer to test (2 × 32 MiB). The other computer only needs LANbuddy running.");
        if (_list.SelectedItems.Count == 0) _details.Text = DetailsHint;
        if (Visible) _ = RefreshAsync();
    }

    private PeerInfo? SelectedPeer()
    {
        if (_list.SelectedItems.Count == 1 && _list.SelectedItems[0].Tag is PeerInfo peer)
            return peer;
        _result.Text = T("Bitte einen anderen Computer auswählen.", "Select another computer.");
        return null;
    }

    private async Task TestAsync()
    {
        if (SelectedPeer() is not PeerInfo peer || _test != null) return;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        _test = cancel;
        _start.Enabled = false;
        _stop.Enabled = true;
        _result.Text = $"{T("Teste Verbindung zu", "Testing connection to")} {peer.Name} ({peer.Ip}) …";
        try
        {
            string result = await Task.Run(() => NetworkCheck.Measure(peer, cancel.Token));
            if (!IsDisposed) _result.Text = $"{peer.Name}: {result}";
        }
        catch (Exception ex)
        {
            if (!IsDisposed) _result.Text = cancel.IsCancellationRequested ? T("Test abgebrochen.", "Test canceled.") : T("Test fehlgeschlagen: ", "Test failed: ") + ex.Message;
        }
        finally
        {
            _test = null;
            if (!IsDisposed) { _start.Enabled = true; _stop.Enabled = false; }
        }
    }

    private static ListViewItem Row(string name, LinkInfo link, string response, List<string> hints, PeerInfo? peer = null)
    {
        if (link.Ip.StartsWith("169.254.")) hints.Add(T("APIPA: DHCP oder feste IP prüfen", "APIPA: Check DHCP or static IP"));
        if (link.Type == NetworkInterfaceType.Wireless80211) hints.Add(T("WLAN: bei Aussetzern LAN testen", "Wi-Fi: Try Ethernet if the connection drops"));
        if (link.Type == NetworkInterfaceType.Tunnel) hints.Add(T("Tunnel: VPN-Route prüfen", "Tunnel: Check VPN route"));
        if ((link.Type is NetworkInterfaceType.Ethernet or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.GigabitEthernet) && link.Mbps is > 0 and <= 100)
            hints.Add(T("Langsamer Link: Kabel und Port prüfen", "Slow link: Check cable and port"));
        string status = hints.Count == 0 ? "OK" : string.Join(" · ", hints);
        string adapter = link.Type == NetworkInterfaceType.Wireless80211 ? T("WLAN", "Wi-Fi") : link.Type == NetworkInterfaceType.Unknown ? "–" : link.Type.ToString();
        string ip = link.Prefix >= 0 ? $"{link.Ip}/{link.Prefix}" : link.Ip;
        return new ListViewItem([name, ip, link.Mask ?? "?", link.Broadcast ?? "–", adapter, link.Mbps > 0 ? $"{link.Mbps} Mbit/s" : "–", response, status])
        {
            Tag = peer, ToolTipText = status, BackColor = hints.Count == 0 ? Color.Honeydew : Color.LemonChiffon, ForeColor = Color.Black
        };
    }

    private ListViewItem LocalRow(LinkInfo link, LinkInfo[] local)
    {
        var route = _routes.FirstOrDefault(r => r.Ip == link.Ip);
        List<string> hints = [];
        if (route?.Profile == "Public") hints.Add(T("Öffentliches Profil: Firewallregeln des Spiels prüfen", "Public profile: Check the game's firewall rules"));
        if (route?.Vpn == true) hints.Add(T("Möglicher VPN-Adapter: Route prüfen", "Possible VPN adapter: Check route"));
        else if (route?.Virtual == true) hints.Add(T("Virtueller Adapter", "Virtual adapter"));
        if (_routes.Any(r => r.Gateway == link.Ip)) hints.Add(T("Eigene IP als Gateway eingetragen – Konfiguration prüfen", "Local IP used as gateway – check settings"));
        if (route != null && local.Any(a => a.Ip != link.Ip && (link.Contains(a.Ip) || a.Contains(link.Ip)) &&
            _routes.Any(r => r.Ip == a.Ip && r.Index != route.Index)))
            hints.Add(T("Adapter mit überlappenden Netzen: Route und Metrik prüfen", "Overlapping networks: Check route and metric"));
        string profile = route?.Profile switch { "Public" => T("Öffentlich", "Public"), "Private" => T("Privat", "Private"), "DomainAuthenticated" => T("Domäne", "Domain"), _ => T("unbekannt", "unknown") };
        if (route == null) hints.Add(T("Lokale Adapterdetails nicht verfügbar", "Local adapter details unavailable"));
        var row = Row($"{Environment.MachineName} ({T("Ich", "Me")})", link, "–", hints);
        row.ToolTipText = $"{link.Ip} · {T("Profil", "Profile")}: {profile} · {T("Schnittstellenmetrik", "Interface metric")}: {route?.Metric.ToString() ?? "–"} · Gateway: {(string.IsNullOrEmpty(route?.Gateway) ? "–" : route.Gateway)}\r\n" + row.ToolTipText;
        return row;
    }

    private async Task RefreshAsync()
    {
        if (_refreshing || _test != null) return;
        _refreshing = true;
        try
        {
            var peers = _discovery.Peers;
            var token = _life.Token;
            var local = await Task.Run(() => LinkInfo.Local().ToArray(), token);
            if (Environment.TickCount64 >= _nextRead)
            {
                _nextRead = Environment.TickCount64 + 30000;
                try { _routes = await LocalRoute.ReadAsync(token); }
                catch (Exception) when (!token.IsCancellationRequested) { _routes = []; }
            }
            if (token.IsCancellationRequested) return;
            var rows = local.Select(a => LocalRow(a, local)).ToList();
            var masks = new HashSet<int>();
            int checkedPeers = 0;
            var remote = await Task.WhenAll(peers.Select(async peer =>
            {
                List<string> hints = [];
                if (peers.Count(p => p.Ip == peer.Ip) > 1 || local.Any(a => a.Ip == peer.Ip))
                    hints.Add(T("Gleiche IP: zweite Instanz oder IP-Konflikt prüfen", "Same IP: Check for another instance or an address conflict"));
                try
                {
                    var info = await Task.Run(() => NetworkCheck.Query(peer, token), token);
                    hints.AddRange(info.Local.Compare(info.Remote));
                    if (info.Local.HasMask && info.Remote.HasMask)
                    {
                        checkedPeers++;
                        masks.Add(info.Local.Prefix);
                        masks.Add(info.Remote.Prefix);
                    }
                    if (_routes.Any(r => r.Ip == info.Local.Ip && r.Gateway == peer.Ip))
                        hints.Add(T("Gegenstelle hat die Gateway-IP – mögliche Doppelbelegung prüfen", "Peer uses gateway IP – check for a duplicate address"));
                    bool incoming = _check.ReceivedList(peer.Ip);
                    if (!incoming) hints.Add(T("TCP-Rückrichtung nicht bestätigt", "Inbound TCP not confirmed"));
                    if (info.SeenByPeer == false) hints.Add(T("Eigene IP bei Gegenstelle nicht sichtbar", "Peer cannot see this IP"));
                    string seen = info.SeenByPeer switch { true => T("bestätigt", "confirmed"), false => T("nicht bestätigt", "not confirmed"), null => T("unbekannt (Version prüfen)", "unknown (check version)") };
                    var row = Row(peer.Name, info.Remote, $"{info.Milliseconds:F1} ms", hints, peer);
                    row.ToolTipText = T($"Lokal: {info.Local.Ip} → {peer.Ip} · TCP hin: OK · TCP zurück (LIST, 15 s): {(incoming ? "OK" : "unbestätigt")}\r\nUDP-Erkennung: Gegenstelle hier sichtbar · eigene IP dort: {seen}\r\n",
                        $"Local: {info.Local.Ip} → {peer.Ip} · TCP out: OK · TCP in (LIST, 15 s): {(incoming ? "OK" : "unconfirmed")}\r\nUDP discovery: Peer visible here · local IP visible there: {seen}\r\n") + row.ToolTipText;
                    return row;
                }
                catch (Exception ex)
                {
                    hints.Add(ex is EndOfStreamException ? T("Diagnose nicht unterstützt: Version prüfen", "Diagnostics unsupported: Check version") : T("Keine Diagnoseantwort: Verbindung und Version prüfen", "No diagnostic response: Check connection and version"));
                    return Row(peer.Name, new(peer.Ip, -1, NetworkInterfaceType.Unknown, 0), "–", hints, peer);
                }
            }));
            if (token.IsCancellationRequested) return;
            bool complete = peers.Count > 0 && checkedPeers == peers.Count;
            string summary = masks.Count > 1 ? T("Unterschiedliche Subnetzmasken: ", "Different subnet masks: ") + string.Join(", ", masks.Order().Select(p => $"/{p}"))
                : complete ? $"{T("Gleiche Subnetzmaske auf allen geprüften Verbindungen", "All checked connections use the same subnet mask")} (/{masks.Single()})"
                : peers.Count == 0 ? T("Keine weiteren LANbuddy-Computer sichtbar", "No other LANbuddy computers visible") : T("Subnetzvergleich unvollständig", "Subnet comparison incomplete");
            _summary.Text = $"{summary}   ·   " + T($"{checkedPeers} von {peers.Count} Gegenstellen geprüft", $"{checkedPeers} of {peers.Count} peers checked");
            _summary.BackColor = masks.Count > 1 ? Color.MistyRose : complete ? Color.Honeydew : Color.LemonChiffon;
            _summary.ForeColor = Color.Black;
            rows.AddRange(remote);
            var selected = _list.SelectedItems.Count == 1 ? _list.SelectedItems[0] : null;
            _list.BeginUpdate();
            _list.Items.Clear();
            _list.Items.AddRange(rows.ToArray());
            if (selected != null)
                foreach (var row in rows)
                    row.Selected = row.Tag == selected.Tag && row.SubItems[1].Text == selected.SubItems[1].Text;
            _list.EndUpdate();
        }
        catch (Exception ex)
        {
            if (!IsDisposed) _result.Text = ex.Message;
        }
        finally { _refreshing = false; }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _timer.Dispose();
        _life.Cancel();
        _life.Dispose();
        base.OnFormClosed(e);
    }
}
