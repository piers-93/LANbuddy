namespace LANbuddy;

/// <summary>Fortschrittsdialog für Downloads. Die Arbeit läuft im Hintergrund, die Oberfläche bleibt bedienbar.</summary>
public sealed class ProgressForm : Form
{
    private readonly Label _title = new() { AutoSize = true, Margin = new Padding(3, 3, 3, 6) };
    private readonly Label _file = new() { AutoSize = false, Width = 420, Height = 20, AutoEllipsis = true };
    private readonly Label _detail = new() { AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
    private readonly ProgressBar _bar = new() { Width = 420, Height = 22, Maximum = 1000 };
    private readonly Button _cancel = new() { Text = "Abbrechen", AutoSize = true, MinimumSize = new Size(100, 30), Anchor = AnchorStyles.Right };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 200 };
    private readonly CancellationTokenSource _cts = new();
    private readonly DateTime _start = DateTime.UtcNow;
    private readonly long _total;
    private long _received;
    private string _currentFile = "";
    private bool _done;

    private readonly Func<string> _getTitle;

    internal void ApplyLanguage()
    {
        _cancel.Text = T("Abbrechen", "Cancel");
        _title.Text = _cts.IsCancellationRequested ? T("Wird abgebrochen ...", "Canceling ...") : _getTitle();
    }

    private ProgressForm(Func<string> title, long totalBytes)
    {
        _total = totalBytes;
        Text = "LANbuddy – Download";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Font = SystemFonts.MessageBoxFont ?? Font;
        _getTitle = title;
        ApplyLanguage();

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Padding = new Padding(12) };
        layout.Controls.AddRange([_title, _file, _bar, _detail, _cancel]);
        Controls.Add(layout);

        if (_total <= 0)
            _bar.Style = ProgressBarStyle.Marquee;

        _cancel.Click += (_, _) => Close();
        _timer.Tick += (_, _) => UpdateDisplay();
        _timer.Start();
    }

    private void Report(string file, long received)
    {
        _currentFile = file;
        Interlocked.Exchange(ref _received, received);
    }

    private void UpdateDisplay()
    {
        long received = Interlocked.Read(ref _received);
        _file.Text = _currentFile;
        double seconds = Math.Max(0.1, (DateTime.UtcNow - _start).TotalSeconds);
        string speed = Protocol.FormatSize((long)(received / seconds)) + "/s";
        if (_total > 0)
        {
            _bar.Value = (int)Math.Clamp(received * 1000 / _total, 0, 1000);
            _detail.Text = $"{Protocol.FormatSize(received)} {T("von", "of")} {Protocol.FormatSize(_total)}  ({speed})";
        }
        else
        {
            _detail.Text = $"{Protocol.FormatSize(received)}  ({speed})";
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_done)
        {
            // Erst abbrechen und warten, bis der Hintergrund-Download wirklich beendet ist.
            e.Cancel = true;
            _cts.Cancel();
            _cancel.Enabled = false;
            ApplyLanguage();
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _cts.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>
    /// Führt <paramref name="work"/> im Hintergrund aus und zeigt dabei den Fortschritt an.
    /// Gibt true zurück, wenn die Arbeit erfolgreich war; false bei Abbruch oder Fehler.
    /// </summary>
    public static async Task<bool> RunAsync(IWin32Window? owner, Func<string> title, long totalBytes,
        Action<Action<string, long>, CancellationToken> work)
    {
        var form = new ProgressForm(title, totalBytes) { StartPosition = FormStartPosition.CenterScreen };
        form.Show(owner);
        var task = Task.Run(() => work(form.Report, form._cts.Token));
        try
        {
            await task;
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, T("Download fehlgeschlagen:\n", "Download failed:\n") + ex.Message, "LANbuddy",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        finally
        {
            form._done = true;
            form.Close();
            form.Dispose();
        }
    }
}
