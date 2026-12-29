using System.ComponentModel;
using System.Net.NetworkInformation;

namespace LANbuddy;

internal sealed class AdapterForm : Form
{
    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, Dock = DockStyle.Fill };
    private readonly Button _toggle = new() { Text = T("Adapter auswählen", "Select an adapter"), AutoSize = true, Enabled = false };
    private readonly Button _ipSettings = new() { Text = T("IP einstellen", "Set IP"), AutoSize = true, Enabled = false };
    public bool IpChanged { get; private set; }
    private readonly Button _refresh = new() { Text = T("Aktualisieren", "Refresh"), AutoSize = true };
    private readonly Label _status = new() { AutoSize = true, UseMnemonic = false };
    private EthernetAdapter? Selected => _list.SelectedItems.Count == 1 ? _list.SelectedItems[0].Tag as EthernetAdapter : null;

    public AdapterForm(Guid? dhcpAdapter)
    {
        Text = T("Ethernet-Adapter – dieser Computer", "Ethernet adapters – This computer");
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(875, 350);
        _list.Columns.Add("Adapter", 230);
        _list.Columns.Add(T("Typ", "Type"), 95);
        _list.Columns.Add("Status", 130);
        _list.Columns.Add(T("Beschreibung", "Description"), 380);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6) };
        footer.Controls.AddRange([_ipSettings, _toggle, _refresh, _status]);
        Controls.Add(_list);
        Controls.Add(footer);
        _list.SelectedIndexChanged += (_, _) =>
        {
            bool protectedAdapter = Selected is { } selected && selected.Id == dhcpAdapter;
            _toggle.Enabled = Selected != null && !protectedAdapter;
            _ipSettings.Enabled = Selected?.Enabled == true && !protectedAdapter;
            _status.Text = protectedAdapter ? T("Zuerst den LANbuddy-DHCP-Server stoppen.", "Stop the LANbuddy DHCP server first.") : T("Änderungen erfordern Administratorrechte.", "Changes require administrator rights.");
            _toggle.Text = Selected?.Enabled switch { true => T("Deaktivieren …", "Disable …"), false => T("Aktivieren …", "Enable …"), _ => T("Adapter auswählen", "Select an adapter") };
        };
        Shown += async (_, _) => await ReloadAsync();
        _list.ItemActivate += (_, _) => _ipSettings.PerformClick();
        _ipSettings.Click += async (_, _) =>
        {
            if (Selected is not { Enabled: true } adapter || adapter.Id == dhcpAdapter) return;
            try
            {
                var nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
                    Guid.TryParse(n.Id, out var id) && id == adapter.Id);
                if (nic == null)
                    throw new InvalidOperationException(T("Adapter nicht mehr verfügbar. Bitte die Liste aktualisieren.", "Adapter no longer available. Refresh the list."));
                using var dialog = new IpConfigForm(nic);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                IpChanged = true;
                await ReloadAsync();
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
        };
        _refresh.Click += async (_, _) => await ReloadAsync();
        _toggle.Click += async (_, _) =>
        {
            if (Selected is not { } adapter || adapter.Id == dhcpAdapter) return;
            string action = adapter.Enabled ? "deaktivieren" : "aktivieren";
            string question = $"{adapter.Name}\n{adapter.Description}\n\nDiesen Adapter in Windows {action}?\nLAN, VPN und laufende Übertragungen können unterbrochen werden. Die Änderung bleibt nach dem Schließen bestehen.";
            if (English) question = $"{adapter.Name}\n{adapter.Description}\n\n{(adapter.Enabled ? "Disable" : "Enable")} this adapter in Windows?\nLAN, VPN and active transfers may be interrupted. This change persists after closing the app.";
            if (MessageBox.Show(this, question, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            Enabled = false;
            try { await adapter.ToggleAsync(); }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
            finally { Enabled = true; }
            await ReloadAsync();
        };
    }

    private async Task ReloadAsync()
    {
        _refresh.Enabled = false;
        _list.Items.Clear();
        _toggle.Enabled = false;
        _ipSettings.Enabled = false;
        _status.Text = T("Adapter werden geprüft …", "Checking adapters …");
        try
        {
            var adapters = await EthernetAdapter.ReadAsync();
            if (IsDisposed) return;
            foreach (var adapter in adapters.OrderBy(a => a.IsVirtual).ThenBy(a => a.Name))
                _list.Items.Add(new ListViewItem([adapter.Name, adapter.IsVirtual ? T("Virtuell", "Virtual") : T("Physisch", "Physical"),
                    adapter.Enabled ? T("Aktiviert", "Enabled") : T("Deaktiviert", "Disabled"), adapter.Description]) { Tag = adapter });
            _status.Text = adapters.Length == 0 ? T("Keine Ethernet-Adapter gefunden.", "No Ethernet adapters found.") : T("Änderungen erfordern Administratorrechte.", "Changes require administrator rights.");
        }
        catch (Exception ex) { if (!IsDisposed) _status.Text = ex.Message; }
        finally { if (!IsDisposed) _refresh.Enabled = true; }
    }
}
