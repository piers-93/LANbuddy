using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LANbuddy;

/// <summary>Dialog zum Ändern der Windows-IP-Konfiguration (über netsh, benötigt Adminrechte).</summary>
public sealed class IpConfigForm : Form
{
    private readonly NetworkInterface _nic;
    private readonly RadioButton _dhcp = new() { Text = T("Automatisch (DHCP)", "Automatic (DHCP)"), AutoSize = true };
    private readonly RadioButton _static = new() { Text = T("Feste IP-Adresse", "Static IP address"), AutoSize = true };
    private readonly TextBox _ip = new() { Dock = DockStyle.Fill };
    private readonly TextBox _mask = new() { Dock = DockStyle.Fill };
    private readonly TextBox _gateway = new() { Dock = DockStyle.Fill };
    private readonly TextBox _dns = new() { Dock = DockStyle.Fill };

    public IpConfigForm(NetworkInterface nic)
    {
        _nic = nic;
        Text = T("IP einstellen", "Set IP");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Font;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Font = SystemFonts.MessageBoxFont ?? Font;

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Padding = new Padding(12),
            Location = Point.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        void AddRow(string label, Control control)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label
            {
                Text = label,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(3, 6, 12, 6)
            });
            control.Dock = DockStyle.None;
            control.Anchor = AnchorStyles.Left;
            control.Margin = new Padding(3, 4, 3, 4);
            if (control is TextBox box)
                control.Width = box.ReadOnly ? 380 : 160;
            layout.Controls.Add(control);
        }

        var modePanel = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false };
        modePanel.Controls.AddRange([_dhcp, _static]);

        AddRow(T("Netzwerkadapter:", "Network adapter:"), new TextBox { ReadOnly = true, Text = $"{nic.Name} ({nic.Description})" });
        AddRow(T("Modus:", "Mode:"), modePanel);
        AddRow(T("IP-Adresse:", "IP address:"), _ip);
        AddRow(T("Subnetzmaske:", "Subnet mask:"), _mask);
        AddRow("Gateway (optional):", _gateway);
        AddRow("DNS (optional):", _dns);

        var ok = new Button { Text = T("Speichern", "Save"), AutoSize = true, MinimumSize = new Size(100, 30) };
        var cancel = new Button { Text = T("Abbrechen", "Cancel"), DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(100, 30) };
        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(3, 12, 3, 3)
        };
        buttons.Controls.AddRange([cancel, ok]);
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(buttons);
        layout.SetColumnSpan(buttons, 2);

        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;

        _static.CheckedChanged += (_, _) => UpdateEnabled();
        ok.Click += (_, _) => Apply();
        LoadAdapter();
    }

    private void LoadAdapter()
    {
        var props = _nic.GetIPProperties();
        var unicast = props.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
        _ip.Text = unicast?.Address.ToString() ?? "";
        _mask.Text = unicast?.IPv4Mask.ToString() ?? "255.255.255.0";
        _gateway.Text = props.GatewayAddresses.FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString() ?? "";
        _dns.Text = props.DnsAddresses.FirstOrDefault(d => d.AddressFamily == AddressFamily.InterNetwork)?.ToString() ?? "";

        bool dhcp;
        try
        {
            dhcp = props.GetIPv4Properties()?.IsDhcpEnabled ?? true;
        }
        catch (NetworkInformationException)
        {
            dhcp = true;
        }
        _dhcp.Checked = dhcp;
        _static.Checked = !dhcp;
        UpdateEnabled();
    }

    private void UpdateEnabled()
    {
        foreach (var box in new[] { _ip, _mask, _gateway, _dns })
            box.Enabled = _static.Checked;
    }

    private static bool IsValidIp(string text, bool optional) =>
        (optional && text.Length == 0) ||
        (IPAddress.TryParse(text, out var a) && a.AddressFamily == AddressFamily.InterNetwork);

    private void Apply()
    {
        string name = _nic.Name;
        string command;
        if (_dhcp.Checked)
        {
            command = $"netsh interface ipv4 set address name=\"{name}\" source=dhcp && " +
                      $"netsh interface ipv4 set dnsservers name=\"{name}\" source=dhcp";
        }
        else
        {
            string ip = _ip.Text.Trim(), mask = _mask.Text.Trim(), gw = _gateway.Text.Trim(), dns = _dns.Text.Trim();
            if (!IsValidIp(ip, false) || !IsValidIp(mask, false) || !IsValidIp(gw, true) || !IsValidIp(dns, true))
            {
                MessageBox.Show(this, T("Bitte gültige IPv4-Adressen eingeben.", "Enter valid IPv4 addresses."), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            command = $"netsh interface ipv4 set address name=\"{name}\" static {ip} {mask} {gw}".TrimEnd();
            if (dns.Length > 0)
                command += $" && netsh interface ipv4 set dnsservers name=\"{name}\" static {dns} primary";
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c " + command)
            {
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            process!.WaitForExit();
            if (process.ExitCode != 0)
            {
                MessageBox.Show(this, T($"netsh meldete Fehlercode {process.ExitCode}.", $"netsh returned error code {process.ExitCode}."), Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return; // UAC-Abfrage abgebrochen
        }

        DialogResult = DialogResult.OK;
    }
}
