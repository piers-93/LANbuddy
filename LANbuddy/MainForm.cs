using System.Net;
using System.Net.Sockets;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace LANbuddy;

public sealed class MainForm : Form
{
    private readonly ShareServer _server = new();
    private readonly PeerDiscovery _discovery = new();
    private readonly ToolStripButton _dhcpButton = new(T("DHCP: Aus", "DHCP: Off"));
    private CancellationTokenSource? _dhcpRun;
    private Guid? _dhcpAdapter;
    private string? _dhcpName;
    private readonly Dictionary<string, List<ShareItem>> _remoteShares = new();
    private readonly ListView _peerList = CreateListView();
    private readonly ToolStripButton _adapters = new(T("Ethernet-Adapter", "Ethernet adapters"));
    private int _adapterCheck;
    private HashSet<string> _activeIps = new();
    private readonly ListView _fileList = new DropListView();
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripStatusLabel _ownInfo = new();
    private readonly System.Windows.Forms.Timer _refreshTimer = new() { Interval = 3000 };
    private bool _refreshing;
    private bool _dragging;
    private SplitContainer? _split;
    private readonly Dictionary<string, Color> _peerColors = new();

    private static readonly Color OwnColor = Color.FromArgb(220, 245, 220);
    private static readonly Color[] Palette =
    [
        Color.FromArgb(210, 230, 255), Color.FromArgb(255, 225, 200), Color.FromArgb(240, 215, 250),
        Color.FromArgb(255, 245, 190), Color.FromArgb(200, 240, 240), Color.FromArgb(255, 210, 220),
        Color.FromArgb(225, 225, 225), Color.FromArgb(215, 235, 200)
    ];

    private Color GetPeerColor(string peerId)
    {
        if (!_peerColors.TryGetValue(peerId, out var color))
        {
            color = Palette[_peerColors.Count % Palette.Length];
            _peerColors[peerId] = color;
        }
        return color;
    }

    public MainForm()
    {
        Text = $"LANbuddy – {Environment.MachineName}";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Size = new Size(1000, 600);
        StartPosition = FormStartPosition.CenterScreen;
        AllowDrop = true;

        _peerList.Columns.Add("Computer", 150);
        _peerList.Columns.Add("IP-Adresse", 120);
        _peerList.OwnerDraw = true;
        _peerList.DrawColumnHeader += (_, e) => e.DrawDefault = true;
        _peerList.DrawSubItem += DrawPeerCell;
        _peerList.ClientSizeChanged += (_, _) => ResizePeerColumns();
        _peerList.ColumnWidthChanged += (_, e) => { if (e.ColumnIndex == 0) ResizePeerColumns(); };

        _fileList.Columns.Add("Name", 300);
        _fileList.Columns.Add("Typ", 70);
        _fileList.Columns.Add("Größe", 90, HorizontalAlignment.Right);
        _fileList.Columns.Add("Von", 180);
        _fileList.MultiSelect = true;
        _fileList.AllowDrop = true;

        var peerBox = new GroupBox { Text = "Computer im Netzwerk", Dock = DockStyle.Fill };
        peerBox.Controls.Add(_peerList);
        var fileBox = new GroupBox { Text = "Geteilte Dateien", Dock = DockStyle.Fill };
        var hint = new Label
        {
            Text = "Dateien/Ordner hineinziehen zum Teilen – herausziehen zum Kopieren",
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 22,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.DimGray
        };
        fileBox.Controls.Add(_fileList);
        fileBox.Controls.Add(hint);

        var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
        _split = split;
        split.Panel1.Controls.Add(peerBox);
        split.Panel2.Controls.Add(fileBox);

        var toolbar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden };
        toolbar.Items.Add(_dhcpButton);
        _dhcpButton.Click += async (_, _) => await ToggleDhcpAsync();
        var share = new ToolStripButton("", null, (_, _) => ShareViaDialog());
        var refresh = new ToolStripButton("", null, async (_, _) =>
            await Task.WhenAll(RefreshSharesAsync(), CheckAdaptersAsync()));
        toolbar.Items.Add(share);
        toolbar.Items.Add(refresh);
        toolbar.Items.Add(_adapters);
        _adapters.Click += async (_, _) =>
        {
            using var dialog = new AdapterForm(_dhcpAdapter);
            dialog.ShowDialog(this);
            if (dialog.IpChanged) _status.Text = T("IP-Konfiguration geändert.", "IP settings updated.");
            UpdatePeerList();
            await CheckAdaptersAsync();
        };
        Shown += async (_, _) => await CheckAdaptersAsync();
        var diagnostics = new ToolStripButton("", null, (_, _) =>
        {
            var window = OwnedForms.OfType<NetworkForm>().FirstOrDefault();
            if (window == null)
                new NetworkForm(_discovery, _server.Diagnostics).Show(this);
            else
            {
                window.WindowState = FormWindowState.Normal;
                window.Activate();
            }
        });
        toolbar.Items.Add(diagnostics);
        var languages = new ToolStripComboBox
        {
            Alignment = ToolStripItemAlignment.Right, Overflow = ToolStripItemOverflow.Never,
            DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = LogicalToDeviceUnits(100),
            AccessibleName = "Sprache / Language", ToolTipText = "Sprache / Language"
        };
        languages.Items.AddRange(["Deutsch", "English"]);
        languages.SelectedIndex = English ? 1 : 0;
        toolbar.Items.Add(languages);

        var statusStrip = new StatusStrip();
        statusStrip.Items.AddRange([_status, _ownInfo]);

        Controls.Add(split);
        Controls.Add(toolbar);
        Controls.Add(statusStrip);

        var menu = new ContextMenuStrip();
        var saveItem = menu.Items.Add("Speichern unter ...", null, async (_, _) => await SaveSelectedAsync());
        var removeItem = menu.Items.Add("Freigabe entfernen", null, (_, _) => RemoveSelected());
        void ApplyLanguage()
        {
            _peerList.Columns[1].Text = T("IP-Adresse", "IP address");
            _fileList.Columns[1].Text = T("Typ", "Type");
            _fileList.Columns[2].Text = T("Größe", "Size");
            _fileList.Columns[3].Text = T("Von", "From");
            peerBox.Text = T("Computer im Netzwerk", "Computers on the network");
            fileBox.Text = T("Geteilte Dateien", "Shared files");
            hint.Text = T("Dateien/Ordner hineinziehen zum Teilen – herausziehen zum Kopieren", "Drag files or folders in to share – drag them out to copy");
            share.Text = T("Dateien teilen ...", "Share files ...");
            refresh.Text = T("Aktualisieren", "Refresh");
            diagnostics.Text = T("Netzwerkdiagnose", "Network diagnostics");
            saveItem.Text = T("Speichern unter ...", "Save as ...");
            removeItem.Text = T("Freigabe entfernen", "Stop sharing");
            if (_dhcpRun == null) _dhcpButton.Text = T("DHCP: Aus", "DHCP: Off");
            else if (_dhcpButton.Checked) _dhcpButton.Text = $"DHCP: {_dhcpName} ({T("Stoppen", "Stop")})";
            else _dhcpButton.Text = T("DHCP: Prüfe … (Abbrechen)", "DHCP: Checking … (Cancel)");
        }
        ApplyLanguage();
        languages.SelectedIndexChanged += async (_, _) =>
        {
            bool saved = SetLanguage(languages.SelectedIndex == 1);
            ApplyLanguage();
            UpdatePeerList();
            UpdateFileList();
            foreach (var window in OwnedForms.OfType<NetworkForm>()) window.ApplyLanguage();
            foreach (var window in OwnedForms.OfType<ProgressForm>()) window.ApplyLanguage();
            _status.Text = saved ? T("Bereit.", "Ready.") : T("Sprache nur für diese Sitzung geändert.", "Language changed for this session only.");
            await CheckAdaptersAsync();
        };
        menu.Opening += (_, e) =>
        {
            var selected = SelectedEntries();
            saveItem.Enabled = selected.Any(s => s.Owner != null);
            removeItem.Enabled = selected.Any(s => s.Owner == null);
            e.Cancel = selected.Count == 0;
        };
        _fileList.ContextMenuStrip = menu;

        _fileList.ItemDrag += OnItemDrag;
        _fileList.DragEnter += OnDragEnter;
        _fileList.DragDrop += OnDragDrop;
        DragEnter += OnDragEnter;
        DragDrop += OnDragDrop;
        _fileList.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) RemoveSelected(); };

        _discovery.PeersChanged += () =>
        {
            if (IsHandleCreated && !IsDisposed)
                BeginInvoke(UpdatePeerList);
        };
        _refreshTimer.Tick += async (_, _) => await RefreshSharesAsync();
    }

    private DhcpController.Choice? ChooseDhcpAdapter(DhcpController.Choice[] adapters)
    {
        if (adapters.Length == 0)
            throw new InvalidOperationException(T("Kein aktiver physischer Ethernet-Adapter mit IPv4 gefunden. Netzwerkkabel und Adaptereinstellungen prüfen.", "No active physical Ethernet adapter with IPv4 found. Check the cable and adapter settings."));
        using var dialog = new Form
        {
            Text = T("DHCP – Ethernet-Adapter auswählen", "DHCP – Select Ethernet adapter"), StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        var layout = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12)
        };
        var list = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 580 };
        list.Items.AddRange(adapters);
        var next = new Button { AutoSize = true, Text = T("Weiter", "Next"), DialogResult = DialogResult.OK, Enabled = false };
        var cancel = new Button { AutoSize = true, Text = T("Abbrechen", "Cancel"), DialogResult = DialogResult.Cancel };
        list.SelectedIndexChanged += (_, _) => next.Enabled = list.SelectedIndex >= 0;
        if (adapters.Length == 1) list.SelectedIndex = 0;
        var buttons = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Right };
        buttons.Controls.AddRange([next, cancel]);
        layout.Controls.AddRange([
            new Label { AutoSize = true, Text = T("DHCP nur auf diesem Ethernet-Adapter bereitstellen:", "Serve DHCP only on this Ethernet adapter:") }, list,
            new Label { AutoSize = true, Text = T("Feste private IPv4-Adresse, Maske 255.255.255.0, kein Gateway. WLAN darf aktiv bleiben.", "Static private IPv4, mask 255.255.255.0, no gateway. Wi-Fi can stay on.") }, buttons]);
        dialog.Controls.Add(layout);
        dialog.AcceptButton = next;
        dialog.CancelButton = cancel;
        return dialog.ShowDialog(this) == DialogResult.OK ? list.SelectedItem as DhcpController.Choice : null;
    }

    private async Task ToggleDhcpAsync()
    {
        if (_dhcpRun != null)
        {
            _dhcpButton.Enabled = false;
            _dhcpRun.Cancel();
            return;
        }
        using var stop = new CancellationTokenSource();
        try
        {
            _dhcpRun = stop;
            _dhcpButton.Text = T("DHCP: Adapter suchen … (Abbrechen)", "DHCP: Finding adapters … (Cancel)");
            var choices = await DhcpController.ChoicesAsync(stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            var choice = ChooseDhcpAdapter(choices);
            if (choice == null) return;
            var adapter = DhcpController.Inspect(choice.Id);
            if (_discovery.Conflict(adapter.Index, false) is string conflict) throw new InvalidOperationException(conflict);
            string subnet = string.Join(".", adapter.Address.GetAddressBytes().Take(3));
            string message = $"{adapter.Name}: {adapter.Address}/24\nBereich: {subnet}.100 bis {subnet}.199, 5 Minuten pro Adresse.\nKein Gateway, kein DNS.\n\nNur für einen isolierten Switch! LANbuddy erkennt keine fremden DHCP-Server und keine blockierten Ankündigungen.\n\nIst das Netz isoliert, ohne Router oder anderen DHCP-Server, und der gesamte Bereich für diesen PC reserviert?";
            if (English) message = $"{adapter.Name}: {adapter.Address}/24\nRange: {subnet}.100 to {subnet}.199, 5-minute leases.\nNo gateway or DNS.\n\nIsolated switches only! LANbuddy cannot detect external DHCP servers or blocked announcements.\n\nIs this network isolated, with no router or other DHCP server, and the entire range reserved for this PC?";
            if (MessageBox.Show(this, message, T("DHCP-Server starten?", "Start DHCP server?"), MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            _dhcpAdapter = Guid.Parse(adapter.Id);
            _dhcpButton.Text = T("DHCP: Prüfe … (Abbrechen)", "DHCP: Checking … (Cancel)");
            await new DhcpController(_discovery).RunAsync(adapter, () =>
            {
                _dhcpName = adapter.Name;
                _dhcpButton.Text = $"DHCP: {adapter.Name} ({T("Stoppen", "Stop")})";
                _dhcpButton.Checked = true;
                _status.Text = $"{T("DHCP aktiv auf", "DHCP active on")} {adapter.Name}: {subnet}.100–199";
            }, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            if (!IsDisposed) _status.Text = T("DHCP ausgeschaltet.", "DHCP stopped.");
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                _status.Text = T("DHCP nicht aktiv.", "DHCP is off.");
                MessageBox.Show(this, ex.Message, _status.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            _dhcpRun = null;
            _dhcpAdapter = null;
            if (!IsDisposed)
            {
                _dhcpButton.Checked = false;
                _dhcpButton.Enabled = true;
                _dhcpButton.Text = T("DHCP: Aus", "DHCP: Off");
            }
        }
    }

    private async Task CheckAdaptersAsync()
    {
        int check = ++_adapterCheck;
        try
        {
            var adapters = await EthernetAdapter.ReadAsync();
            if (IsDisposed || check != _adapterCheck) return;
            var enabled = adapters.Where(a => a.IsVirtual && a.Enabled).ToArray();
            _adapters.Text = T("Ethernet-Adapter", "Ethernet adapters") + (enabled.Length == 0 ? "" : $" ⚠ {enabled.Length} {T("virtuell aktiv", "virtual enabled")}");
            _adapters.BackColor = enabled.Length == 0 ? Color.Empty : Color.Khaki;
            _adapters.ToolTipText = enabled.Length == 0 ? T("Physische und virtuelle Ethernet-Adapter verwalten", "Manage physical and virtual Ethernet adapters") :
                string.Join(Environment.NewLine, enabled.Select(a => a.Name)) + T("\nBei Verbindungsproblemen die Adapter prüfen.", "\nCheck these adapters if you have connection problems.");
        }
        catch (Exception ex)
        {
            if (IsDisposed || check != _adapterCheck) return;
            _adapters.Text = T("Ethernet-Adapter ⚠ Prüfung fehlgeschlagen", "Ethernet adapters ⚠ Check failed");
            _adapters.ToolTipText = ex.Message;
        }
    }

    private sealed class DropListView : ListView
    {
        public DropListView()
        {
            Dock = DockStyle.Fill;
            View = View.Details;
            FullRowSelect = true;
            HideSelection = false;
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw, true);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NotificationHeader
        {
            public IntPtr Window, Id;
            public int Code;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DrawNotification
        {
            public NotificationHeader Header;
            public uint Stage;
            public IntPtr DeviceContext;
        }

        protected override void WndProc(ref Message m)
        {
            const int reflectedNotify = 0x204E, customDraw = -12, notifyPostPaint = 0x10;
            base.WndProc(ref m);
            if (m.Msg != reflectedNotify || m.LParam == IntPtr.Zero) return;
            var header = Marshal.PtrToStructure<NotificationHeader>(m.LParam);
            if (header.Code != customDraw || header.Window != Handle) return;
            var draw = Marshal.PtrToStructure<DrawNotification>(m.LParam);
            if (draw.Stage == 1)
                m.Result = (IntPtr)(m.Result.ToInt64() | notifyPostPaint);
            else if (draw.Stage == 2 && draw.DeviceContext != IntPtr.Zero)
                DrawWatermark(draw.DeviceContext);
        }

        private void DrawWatermark(IntPtr dc)
        {
            // Die Auswahl ändert den Zeichenbereich, nicht den Mittelpunkt der Liste.
            int size = Math.Min(LogicalToDeviceUnits(224), Math.Min(ClientSize.Width, ClientSize.Height) - 16);
            if (size <= 0) return;
            int top = (ClientSize.Height - size) / 2;
            using var graphics = Graphics.FromHdc(dc);
            if (Items.Count > 0)
            {
                int bottom = GetItemRect(Items.Count - 1).Bottom;
                if (bottom >= top + size) return;
                graphics.IntersectClip(new Rectangle(0, bottom, ClientSize.Width, ClientSize.Height - bottom));
            }
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TranslateTransform((ClientSize.Width - size) / 2f, top);
            graphics.ScaleTransform(size / 224f, size / 224f);
            var ink = Color.FromArgb(40, 48, 112, 170);
            using var stroke = new Pen(ink, 7)
            {
                DashPattern = [1.4f, 1.5f], DashCap = DashCap.Round, LineJoin = LineJoin.Round
            };
            using var target = new GraphicsPath();
            target.AddLine(60, 151, 34, 151);
            target.AddArc(16, 115, 36, 36, 90, 90);
            target.AddArc(16, 16, 36, 36, 180, 90);
            target.AddArc(115, 16, 36, 36, 270, 90);
            target.AddLine(151, 34, 151, 60);
            graphics.DrawPath(stroke, target);
            stroke.DashStyle = DashStyle.Solid;
            graphics.DrawRectangle(stroke, 75, 75, 102, 102);
            using var cursor = new SolidBrush(Color.FromArgb(65, 48, 112, 170));
            graphics.FillPolygon(cursor, new Point[] { new(112, 108), new(202, 146), new(165, 154),
                new(210, 199), new(198, 211), new(153, 166), new(145, 203) });
        }
    }

    private static ListView CreateListView() => new ListView
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        HideSelection = false
    }.WithDoubleBuffer();

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (_split != null)
            _split.SplitterDistance = 280;
        try
        {
            _server.Diagnostics.IsKnownPeer = ip => _discovery.Peers.Any(peer => peer.Ip == ip);
            _server.Start();
            _discovery.Start(_server.Port);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, T("Netzwerk konnte nicht gestartet werden:\n", "Could not start networking:\n") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        UpdatePeerList();
        UpdateFileList();
        _refreshTimer.Start();
        _status.Text = T("Bereit. Suche nach anderen Computern ...", "Ready. Looking for other computers ...");
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _dhcpRun?.Cancel();
        _refreshTimer.Stop();
        _discovery.Dispose();
        _server.Dispose();
        base.OnFormClosed(e);
    }

    private void DrawPeerCell(object? sender, DrawListViewSubItemEventArgs e)
    {
        if (e.ItemIndex != 0 || e.ColumnIndex != 1 || _activeIps.Count == 0 || e.SubItem == null || e.Item == null)
        {
            e.DrawDefault = true;
            return;
        }

        bool selected = e.Item.Selected && _peerList.Focused;
        Color foreground = selected ? SystemColors.HighlightText : e.Item.ForeColor;
        using var background = new SolidBrush(selected ? SystemColors.Highlight :
            e.Item.Selected ? SystemColors.Control : e.Item.BackColor);
        e.Graphics.FillRectangle(background, e.Bounds);
        using var bold = new Font(_peerList.Font, FontStyle.Bold);
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
        var bounds = Rectangle.Inflate(e.Bounds, -4, 0);
        var addresses = e.SubItem.Text.Split(", ");
        for (int i = 0; i < addresses.Length && bounds.Width > 0; i++)
        {
            var font = _activeIps.Contains(addresses[i]) ? bold : _peerList.Font;
            string text = addresses[i] + (i < addresses.Length - 1 ? ", " : "");
            TextRenderer.DrawText(e.Graphics, text, font, bounds, foreground, flags);
            int width = TextRenderer.MeasureText(e.Graphics, text, font, Size.Empty, flags).Width;
            bounds.X += width;
            bounds.Width -= width;
        }
    }

    private void UpdatePeerList()
    {
        var peers = _discovery.Peers;
        var activeIps = new HashSet<string>();
        foreach (var peer in peers)
        {
            try
            {
                // UDP-Connect ermittelt die lokale Route, ohne ein Paket zu senden.
                using var route = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                route.Connect(IPAddress.Parse(peer.Ip), Protocol.DiscoveryPort);
                if (route.LocalEndPoint is IPEndPoint local)
                    activeIps.Add(local.Address.ToString());
            }
            catch (SocketException)
            {
                // Beim Adapterwechsel kann die Route vorübergehend fehlen.
            }
        }
        bool routesChanged = !_activeIps.SetEquals(activeIps);
        _activeIps = activeIps;
        string ownIps = string.Join(", ", PeerDiscovery.GetLocalAddresses(false)
            .Select(ip => ip.ToString()).Distinct().OrderByDescending(activeIps.Contains));
        _ownInfo.Text = T("Eigene IP: ", "My IP: ") + ownIps;

        var rows = new List<(string Name, string Ip, Color Color)> { ($"{Environment.MachineName} ({T("Ich", "Me")})", ownIps, OwnColor) };
        rows.AddRange(peers.Select(p => (p.Name, p.Ip, GetPeerColor(p.Id))));

        bool same = _peerList.Items.Count == rows.Count && rows.Select((r, i) => (r, i)).All(x =>
        {
            var item = _peerList.Items[x.i];
            return item.Text == x.r.Name && item.SubItems[1].Text == x.r.Ip && item.BackColor == x.r.Color;
        });
        if (same)
        {
            if (routesChanged)
                _peerList.Invalidate();
            return;
        }

        _peerList.BeginUpdate();
        _peerList.Items.Clear();
        foreach (var (name, ip, color) in rows)
            _peerList.Items.Add(new ListViewItem([name, ip]) { BackColor = color });
        _peerList.EndUpdate();
    }

    private void ResizePeerColumns()
    {
        if (_peerList.Columns.Count == 2)
            _peerList.Columns[1].Width = Math.Max(80, _peerList.ClientSize.Width - _peerList.Columns[0].Width);
    }

    private async Task RefreshSharesAsync()
    {
        if (_refreshing || _dragging)
            return;
        _refreshing = true;
        try
        {
            UpdatePeerList();
            var peers = _discovery.Peers;
            var results = await Task.WhenAll(peers.Select(async p =>
            {
                try
                {
                    return (p.Id, Items: await ShareClient.GetListAsync(p));
                }
                catch
                {
                    return (p.Id, Items: new List<ShareItem>());
                }
            }));

            _remoteShares.Clear();
            foreach (var (id, items) in results)
                _remoteShares[id] = items;
            UpdateFileList();
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void UpdateFileList()
    {
        var selectedIds = SelectedEntries().Select(e => e.Item.Id).ToHashSet();
        var entries = _server.GetOwnEntries();
        foreach (var peer in _discovery.Peers)
        {
            if (_remoteShares.TryGetValue(peer.Id, out var items))
                entries.AddRange(items.Select(i => new FileEntry(peer, i, null)));
        }

        _fileList.BeginUpdate();
        _fileList.Items.Clear();
        foreach (var entry in entries.OrderBy(e => e.Item.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            string from = entry.Owner == null ? T("Ich", "Me") : $"{entry.Owner.Name} ({entry.Owner.Ip})";
            var item = new ListViewItem([
                entry.Item.Name,
                entry.Item.IsDirectory ? T("Ordner", "Folder") : T("Datei", "File"),
                Protocol.FormatSize(entry.Item.Size),
                from
            ])
            {
                Tag = entry,
                Selected = selectedIds.Contains(entry.Item.Id),
                BackColor = entry.Owner == null ? OwnColor : GetPeerColor(entry.Owner.Id)
            };
            _fileList.Items.Add(item);
        }
        _fileList.EndUpdate();
    }

    private List<FileEntry> SelectedEntries() =>
        _fileList.SelectedItems.Cast<ListViewItem>().Select(i => (FileEntry)i.Tag!).ToList();

    private void OnDragEnter(object? sender, DragEventArgs e)
    {
        bool isInternal = e.Data?.GetDataPresent(DeferredFileDataObject.InternalFormat) == true;
        e.Effect = !isInternal && e.Data?.GetDataPresent(DataFormats.FileDrop) == true
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    private async void OnDragDrop(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] paths)
            return;
        await ShareAsync(paths);
    }

    private async Task ShareAsync(string[] paths)
    {
        _status.Text = T("Füge Freigaben hinzu ...", "Adding shared items ...");
        await Task.Run(() =>
        {
            foreach (var path in paths)
                _server.Add(path);
        });
        UpdateFileList();
        _status.Text = T($"{paths.Length} Element(e) geteilt.", $"Items shared: {paths.Length}");
    }

    private async void ShareViaDialog()
    {
        using var dialog = new OpenFileDialog { Multiselect = true, Title = T("Dateien teilen", "Share files") };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            await ShareAsync(dialog.FileNames);
    }

    private async void OnItemDrag(object? sender, ItemDragEventArgs e)
    {
        var entries = SelectedEntries();
        if (entries.Count == 0)
            return;

        var data = new DeferredFileDataObject(entries);
        using var watcher = data.MarkerName != null ? new MarkerWatcher(data.MarkerName, data.MarkerPath!) : null;

        DragDropEffects effect;
        _dragging = true;
        try
        {
            effect = _fileList.DoDragDrop(data, DragDropEffects.Copy);
        }
        finally
        {
            _dragging = false;
        }

        if (watcher == null)
            return;

        string? copiedMarker = await watcher.WaitAsync(TimeSpan.FromSeconds(effect == DragDropEffects.None ? 2 : 10));
        await TryDeleteAsync(data.MarkerPath!);
        if (copiedMarker == null)
        {
            if (effect != DragDropEffects.None)
                MessageBox.Show(this, T("Der Zielordner konnte nicht ermittelt werden.\nBitte per Rechtsklick \"Speichern unter ...\" verwenden.", "Could not determine the destination folder.\nRight-click and choose \"Save as ...\"."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        await TryDeleteAsync(copiedMarker);
        await DownloadAsync(entries.Where(x => x.Owner != null).ToList(), Path.GetDirectoryName(copiedMarker)!);
    }

    private static async Task TryDeleteAsync(string path)
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
                return;
            }
            catch (IOException)
            {
                await Task.Delay(250);
            }
            catch (UnauthorizedAccessException)
            {
                await Task.Delay(250);
            }
        }
    }

    private async Task DownloadAsync(List<FileEntry> remote, string target)
    {
        long total = remote.Sum(e => e.Item.Size);
        string Title() => remote.Count == 1
            ? T($"Lade \"{remote[0].Item.Name}\" von {remote[0].Owner!.Name} nach {target} ...",
                $"Downloading \"{remote[0].Item.Name}\" from {remote[0].Owner!.Name} to {target} ...")
            : T($"Lade {remote.Count} Elemente nach {target} ...", $"Downloading {remote.Count} items to {target} ...");
        _status.Text = Title();

        bool ok = await ProgressForm.RunAsync(this, Title, total, (report, token) =>
        {
            long offset = 0;
            foreach (var entry in remote)
            {
                ShareClient.Download(entry.Owner!, entry.Item.Id, target,
                    (file, received) => report(file, offset + received), token);
                offset += entry.Item.Size;
            }
        });
        _status.Text = ok ? T("Download abgeschlossen.", "Download complete.") : T("Download abgebrochen.", "Download canceled.");
    }

    private async Task SaveSelectedAsync()
    {
        var remote = SelectedEntries().Where(s => s.Owner != null).ToList();
        if (remote.Count == 0)
            return;

        using var dialog = new FolderBrowserDialog { Description = T("Zielordner wählen", "Select destination folder") };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        await DownloadAsync(remote, dialog.SelectedPath);
    }

    private void RemoveSelected()
    {
        foreach (var entry in SelectedEntries().Where(s => s.Owner == null))
            _server.Remove(entry.Item.Id);
        UpdateFileList();
    }

}

internal static class ControlExtensions
{
    /// <summary>Aktiviert Double-Buffering, um Flackern beim Neuzeichnen zu vermeiden.</summary>
    public static T WithDoubleBuffer<T>(this T control) where T : Control
    {
        typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?.SetValue(control, true);
        return control;
    }
}
