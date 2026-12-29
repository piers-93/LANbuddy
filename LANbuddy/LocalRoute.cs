using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace LANbuddy;

internal sealed record LocalRoute(string Ip, string Profile, int Metric, bool Virtual, bool Vpn, string Gateway, int Index, bool Hardware)
{
    public static async Task<LocalRoute[]> ReadAsync(CancellationToken token)
    {
        const string script = """
            $ErrorActionPreference='Stop'
            [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
            $interfaces=Get-NetIPInterface -AddressFamily IPv4
            $profiles=Get-NetConnectionProfile -ErrorAction SilentlyContinue
            $adapters=Get-NetAdapter -ErrorAction SilentlyContinue
            $routes=Get-NetRoute -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue
            $items=@(foreach ($addr in Get-NetIPAddress -AddressFamily IPv4) {
                $i=$addr.InterfaceIndex
                $iface=$interfaces | Where-Object InterfaceIndex -eq $i | Select-Object -First 1
                $nic=$adapters | Where-Object InterfaceIndex -eq $i | Select-Object -First 1
                $prof=$profiles | Where-Object InterfaceIndex -eq $i | Select-Object -First 1
                $route=$routes | Where-Object InterfaceIndex -eq $i | Sort-Object RouteMetric | Select-Object -First 1
                [pscustomobject]@{Ip=$addr.IPAddress;Index=[int]$i;Profile=[string]$prof.NetworkCategory;Metric=[int]$iface.InterfaceMetric;Virtual=[bool]$nic.Virtual;Hardware=[bool]$nic.HardwareInterface;Vpn=([string]$nic.InterfaceDescription -match 'VPN|WireGuard|PANGP|Wintun|TAP-Windows');Gateway=[string]$route.NextHop}
            })
            ConvertTo-Json -InputObject $items -Compress
            """;
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8, CreateNoWindow = true
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add(script);
        using var process = Process.Start(start)!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(15000);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode != 0) return [];
            return JsonSerializer.Deserialize<LocalRoute[]>(await output) ?? [];
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }
}
