using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace LANbuddy;

internal sealed record EthernetAdapter(Guid Id, string Name, string Description, bool Enabled, bool IsVirtual)
{
    private const string Query = "Get-NetAdapter -ErrorAction Stop | Where-Object { $_.InterfaceType -eq 6 -and $_.InterfaceDescription -notmatch 'Bluetooth' -and ($_.HardwareInterface -or $_.Virtual) }";

    private static ProcessStartInfo Command(string script, bool elevate)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = elevate,
            CreateNoWindow = !elevate,
            RedirectStandardOutput = !elevate,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        if (elevate) start.Verb = "runas";
        else start.StandardOutputEncoding = Encoding.UTF8;
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("$ErrorActionPreference='Stop'; " + script);
        return start;
    }

    public static async Task<EthernetAdapter[]> ReadAsync()
    {
        const string script = "[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); $items=@(" + Query +
            " | ForEach-Object { [pscustomobject]@{Id=([guid]$_.InterfaceGuid).ToString();Name=$_.Name;Description=$_.InterfaceDescription;Enabled=([int]$_.AdminStatus -eq 1);IsVirtual=[bool]$_.Virtual} }); ConvertTo-Json -InputObject $items -Compress";
        using var process = Process.Start(Command(script, false))!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode == 0)
                return JsonSerializer.Deserialize<EthernetAdapter[]>(await output) ?? [];
            throw new IOException(T("Windows konnte die Netzwerkadapter nicht auslesen.", "Windows could not read the network adapters."));
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            throw new TimeoutException(T("Zeitüberschreitung beim Lesen der Netzwerkadapter.", "Reading network adapters timed out."));
        }
    }

    public async Task ToggleAsync()
    {
        string action = Enabled ? "Disable-NetAdapter" : "Enable-NetAdapter";
        string script = "$a=@(" + Query + " | Where-Object { [guid]$_.InterfaceGuid -eq [guid]'" + Id.ToString("D") +
            "' }); if ($a.Count -ne 1) { exit 2 }; $a | " + action + " -Confirm:$false -ErrorAction Stop";
        using var process = Process.Start(Command(script, true))!;
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            throw new IOException(T("Windows konnte den Adapter nicht ändern. Gerät und Berechtigungen prüfen.", "Windows could not change the adapter. Check the device and permissions."));
    }
}
