using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using WindTraffic.Capture;
using WindTraffic.Models;
using WindTraffic.Services;
using WindTraffic.Storage;
using IOPath = System.IO.Path;
using WpfButton = System.Windows.Controls.Button;
using WpfPath = System.Windows.Shapes.Path;

namespace WindTraffic;

public partial class MainWindow : Window
{
    private readonly NetworkCaptureService _capture;
    private readonly TrafficDbContext _db;
    private readonly SpeedTestService _speedTest = new();
    private readonly DateTime _sessionStart = DateTime.Now;

    private readonly ObservableCollection<UsageRow> _liveDomains = new();
    private readonly ObservableCollection<UsageRow> _liveProcesses = new();
    private readonly ObservableCollection<UsageRow> _fullDomains = new();
    private readonly ObservableCollection<UsageRow> _fullProcesses = new();
    private readonly ObservableCollection<HistoryDomainRow> _histDomains = new();
    private readonly ObservableCollection<HistoryProcessRow> _histProcesses = new();
    private readonly ObservableCollection<SpeedTestHistoryRow> _speedTestHistory = new();

    private IReadOnlyList<NamedUsage> _allProcesses = [];
    private IReadOnlyList<NamedUsage> _allDomains = [];
    private IReadOnlyList<SpeedSample> _speedHistory = [];
    private IReadOnlyList<SpeedTestResult> _speedTestTrend = [];
    private long _peakDown;
    private long _peakUp;
    private long _sumDown;
    private long _sumUp;
    private int _sampleTicks;
    private int _processPage;
    private const int ProcessPageSize = 6;
    private bool _allowClose;
    private bool _suppressInterfaceChange;
    private string? _selectedDeviceName;
    private string _activeNav = "overview";
    private string _activeTop = "dashboard";

    private static readonly SolidColorBrush[] DotPalette =
    [
        new(System.Windows.Media.Color.FromRgb(0x38, 0xBD, 0xF8)),
        new(System.Windows.Media.Color.FromRgb(0x22, 0xC5, 0x5E)),
        new(System.Windows.Media.Color.FromRgb(0xF5, 0x9E, 0x0B)),
        new(System.Windows.Media.Color.FromRgb(0xA7, 0x8B, 0xFA)),
        new(System.Windows.Media.Color.FromRgb(0xF4, 0x72, 0xB6)),
        new(System.Windows.Media.Color.FromRgb(0x94, 0xA3, 0xB8)),
    ];

    static MainWindow()
    {
        foreach (var b in DotPalette)
            b.Freeze();
    }

    public MainWindow(NetworkCaptureService capture, TrafficDbContext db)
    {
        InitializeComponent();
        _capture = capture;
        _db = db;

        LiveDomainsGrid.ItemsSource = _liveDomains;
        LiveProcessesGrid.ItemsSource = _liveProcesses;
        FullDomainsGrid.ItemsSource = _fullDomains;
        FullProcessesGrid.ItemsSource = _fullProcesses;
        HistoryDomainsGrid.ItemsSource = _histDomains;
        HistoryProcessesGrid.ItemsSource = _histProcesses;
        SpeedTestHistoryGrid.ItemsSource = _speedTestHistory;
        LogsList.ItemsSource = AppLog.Entries;

        LoadInterfaces();
        LoadHistory();
        LoadSettingsUi();
        LoadSpeedTestHistory();
        LiveStatusText.Text = "Live Status: Starting…";
        AppLog.Info("WindTraffic UI ready");
        AppLog.Changed += (_, _) => Dispatcher.InvokeAsync(UpdateLogCount);
        UpdateLogCount();

        _capture.SnapshotReady += OnSnapshot;
        _speedTest.ProgressChanged += OnSpeedTestProgress;
    }

    public void AllowClose() => _allowClose = true;
    public string? PreferredDeviceName => _selectedDeviceName;

    public void NotifyCaptureStarted()
    {
        LiveStatusText.Text = "Live Status: Active";
        LoadInterfaces();
        LoadSettingsUi();
    }

    public void NotifyCaptureFailed(string message)
    {
        LiveStatusText.Text = "Live Status: Error";
        AppLog.Error($"Capture error: {message}");
    }

    // ---------- Caption buttons ----------

    private void Minimize_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e)
        => Close();

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        // Swap maximize / restore glyph
        if (BtnMaximize == null) return;
        BtnMaximize.Content = WindowState == WindowState.Maximized
            ? "\uE923" // restore
            : "\uE922"; // maximize
        BtnMaximize.ToolTip = WindowState == WindowState.Maximized ? "Restore" : "Maximize";
    }

    // ---------- Navigation ----------

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfButton btn || btn.Tag is not string tag) return;
        SetNav(tag);
    }

    private void TopTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfButton btn || btn.Tag is not string tag) return;
        SetTopTab(tag);
    }

    private void SettingsIcon_Click(object sender, RoutedEventArgs e) => SetTopTab("settings");

    private void ViewAllDomains_Click(object sender, RoutedEventArgs e) => SetNav("domains");

    private void SetTopTab(string tag)
    {
        _activeTop = tag;
        TopTabDashboard.Style = (Style)FindResource(tag == "dashboard" ? "TopTabActiveStyle" : "TopTabStyle");
        TopTabMetrics.Style = (Style)FindResource(tag == "metrics" ? "TopTabActiveStyle" : "TopTabStyle");
        TopTabLogs.Style = (Style)FindResource(tag == "logs" ? "TopTabActiveStyle" : "TopTabStyle");
        TopTabSettings.Style = (Style)FindResource(tag == "settings" ? "TopTabActiveStyle" : "TopTabStyle");

        // Deselect sidebar when using top tabs (except dashboard → overview)
        if (tag != "dashboard")
        {
            NavOverview.Style = (Style)FindResource("NavItemStyle");
            NavHistory.Style = (Style)FindResource("NavItemStyle");
            NavProcesses.Style = (Style)FindResource("NavItemStyle");
            NavDomains.Style = (Style)FindResource("NavItemStyle");
            NavSpeedTest.Style = (Style)FindResource("NavItemStyle");
        }

        switch (tag)
        {
            case "dashboard":
                SetNav("overview");
                break;
            case "metrics":
                ShowOnly("metrics");
                RefreshMetricsUi();
                break;
            case "logs":
                ShowOnly("logs");
                UpdateLogCount();
                break;
            case "settings":
                ShowOnly("settings");
                LoadSettingsUi();
                break;
        }
    }

    private void SetNav(string tag)
    {
        _activeNav = tag;
        _activeTop = "dashboard";

        NavOverview.Style = (Style)FindResource(tag == "overview" ? "NavItemActiveStyle" : "NavItemStyle");
        NavHistory.Style = (Style)FindResource(tag == "history" ? "NavItemActiveStyle" : "NavItemStyle");
        NavProcesses.Style = (Style)FindResource(tag == "processes" ? "NavItemActiveStyle" : "NavItemStyle");
        NavDomains.Style = (Style)FindResource(tag == "domains" ? "NavItemActiveStyle" : "NavItemStyle");
        NavSpeedTest.Style = (Style)FindResource(tag == "speedtest" ? "NavItemActiveStyle" : "NavItemStyle");

        TopTabDashboard.Style = (Style)FindResource("TopTabActiveStyle");
        TopTabMetrics.Style = (Style)FindResource("TopTabStyle");
        TopTabLogs.Style = (Style)FindResource("TopTabStyle");
        TopTabSettings.Style = (Style)FindResource("TopTabStyle");

        switch (tag)
        {
            case "overview":
                ShowOnly("overview");
                break;
            case "history":
                ShowOnly("history");
                LoadHistory();
                break;
            case "processes":
                ShowOnly("processes");
                break;
            case "domains":
                ShowOnly("domains");
                break;
            case "speedtest":
                ShowOnly("speedtest");
                LoadSpeedTestHistory();
                break;
        }
    }

    private void ShowOnly(string which)
    {
        ViewOverview.Visibility = which == "overview" ? Visibility.Visible : Visibility.Collapsed;
        ViewHistory.Visibility = which == "history" ? Visibility.Visible : Visibility.Collapsed;
        ViewProcesses.Visibility = which == "processes" ? Visibility.Visible : Visibility.Collapsed;
        ViewDomains.Visibility = which == "domains" ? Visibility.Visible : Visibility.Collapsed;
        ViewSpeedTest.Visibility = which == "speedtest" ? Visibility.Visible : Visibility.Collapsed;
        ViewMetrics.Visibility = which == "metrics" ? Visibility.Visible : Visibility.Collapsed;
        ViewLogs.Visibility = which == "logs" ? Visibility.Visible : Visibility.Collapsed;
        ViewSettings.Visibility = which == "settings" ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- Sidebar actions ----------

    private void ExportData_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = IOPath.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                $"WindTraffic-export-{DateTime.Now:yyyyMMdd-HHmmss}.csv");

            var (from, to, _) = ResolvePeriod();
            var domains = _db.GetTopDomains(from, to, 500);
            var processes = _db.GetTopProcesses(from, to, 500);

            using var sw = new System.IO.StreamWriter(path);
            sw.WriteLine("type,name,bytes_down,bytes_up,total");
            foreach (var d in domains)
                sw.WriteLine($"domain,{EscapeCsv(d.Domain)},{d.BytesDown},{d.BytesUp},{d.TotalBytes}");
            foreach (var p in processes)
                sw.WriteLine($"process,{EscapeCsv(p.ProcessName)},{p.BytesDown},{p.BytesUp},{p.TotalBytes}");

            AppLog.Success($"Exported CSV to {path}");
            System.Windows.MessageBox.Show(this, $"Exported to:\n{path}", "WindTraffic",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppLog.Error($"Export failed: {ex.Message}");
            System.Windows.MessageBox.Show(this, $"Export failed:\n{ex.Message}", "WindTraffic",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string EscapeCsv(string s)
        => s.Contains(',') || s.Contains('"') ? $"\"{s.Replace("\"", "\"\"")}\"" : s;

    private void Support_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "https://dadyprojects.tech",
                UseShellExecute = true,
            });
        }
        catch { /* ignore */ }
    }

    // ---------- Interface ----------

    private void LoadInterfaces()
    {
        _suppressInterfaceChange = true;
        InterfaceCombo.Items.Clear();
        foreach (var d in NetworkCaptureService.ListDevices())
        {
            // Full name in dropdown; tooltip for long NICs — themed ComboBox trims with ellipsis
            InterfaceCombo.Items.Add(new ComboBoxItem
            {
                Content = d.Description,
                Tag = d.Name,
                ToolTip = d.Description,
            });
        }

        if (InterfaceCombo.Items.Count > 0)
        {
            var saved = _db.GetSetting("capture_device");
            int idx = 0;
            if (!string.IsNullOrEmpty(saved))
            {
                for (int i = 0; i < InterfaceCombo.Items.Count; i++)
                {
                    if (InterfaceCombo.Items[i] is ComboBoxItem cbi
                        && string.Equals(cbi.Tag as string, saved, StringComparison.OrdinalIgnoreCase))
                    {
                        idx = i;
                        break;
                    }
                }
            }
            InterfaceCombo.SelectedIndex = idx;
            _selectedDeviceName = (InterfaceCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        }
        _suppressInterfaceChange = false;
    }

    private void InterfaceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressInterfaceChange) return;
        if (InterfaceCombo.SelectedItem is not ComboBoxItem item) return;
        var name = item.Tag as string;
        if (string.IsNullOrEmpty(name) || name == _selectedDeviceName) return;

        _selectedDeviceName = name;
        _db.SetSetting("capture_device", name);

        try
        {
            _capture.Stop();
            _capture.Start(name);
            LiveStatusText.Text = "Live Status: Active";
            AppLog.Success($"Capture switched to: {item.Content}");
            LoadSettingsUi();
        }
        catch (Exception ex)
        {
            LiveStatusText.Text = "Live Status: Error";
            AppLog.Error($"Adapter switch failed: {ex.Message}");
            System.Windows.MessageBox.Show(this, $"Could not switch interface:\n{ex.Message}",
                "WindTraffic", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------- Live snapshot ----------

    private void OnSnapshot(object? sender, TrafficSnapshot snapshot)
    {
        Dispatcher.InvokeAsync(() => ApplySnapshot(snapshot));
    }

    private void ApplySnapshot(TrafficSnapshot snapshot)
    {
        // Rates
        var (dv, du) = SplitRate(snapshot.BytesDownPerSecond);
        var (uv, uu) = SplitRate(snapshot.BytesUpPerSecond);
        DownRateValue.Text = dv;
        DownRateUnit.Text = " " + du;
        UpRateValue.Text = uv;
        UpRateUnit.Text = " " + uu;

        // Rate bars (relative to ~1 MB/s full)
        double downFrac = Math.Clamp(snapshot.BytesDownPerSecond / (1024.0 * 1024.0), 0.05, 1.0);
        double upFrac = Math.Clamp(snapshot.BytesUpPerSecond / (1024.0 * 1024.0), 0.05, 1.0);
        DownRateBar.Width = 20 + downFrac * 100;
        UpRateBar.Width = 20 + upFrac * 100;

        // Session totals
        var (sdv, sdu) = SplitBytes(snapshot.TotalBytesDown);
        var (suv, suu) = SplitBytes(snapshot.TotalBytesUp);
        SessionDownValue.Text = sdv;
        SessionDownUnit.Text = " " + sdu;
        SessionUpValue.Text = suv;
        SessionUpUnit.Text = " " + suu;

        SessionDownCaption.Text = snapshot.BytesDownPerSecond > 50_000
            ? "Active download"
            : "Stable connection";
        SessionUpCaption.Text = snapshot.TotalBytesUp > 5 * 1024 * 1024
            ? "Heavy traffic recorded"
            : "Monitoring session";

        LiveStatusText.Text = _capture.IsRunning ? "Live Status: Active" : "Live Status: Idle";

        // Domains (top 6 for overview)
        _allDomains = snapshot.TopDomains;
        SyncUsageList(_liveDomains, snapshot.TopDomains.Take(6).ToList());
        SyncUsageList(_fullDomains, snapshot.TopDomains);

        // Processes with pagination
        _allProcesses = snapshot.AllProcesses.Count > 0 ? snapshot.AllProcesses : snapshot.TopProcesses;
        if (_processPage * ProcessPageSize >= Math.Max(1, _allProcesses.Count))
            _processPage = 0;
        RefreshProcessPage();
        SyncUsageList(_fullProcesses, _allProcesses);

        // Metrics accumulators
        if (snapshot.BytesDownPerSecond > _peakDown) _peakDown = snapshot.BytesDownPerSecond;
        if (snapshot.BytesUpPerSecond > _peakUp) _peakUp = snapshot.BytesUpPerSecond;
        _sumDown += snapshot.BytesDownPerSecond;
        _sumUp += snapshot.BytesUpPerSecond;
        _sampleTicks++;

        // Latency chart data
        _speedHistory = snapshot.SpeedHistory;
        DrawLatencyChart();

        if (_activeTop == "metrics")
            RefreshMetricsUi();
    }

    private void RefreshProcessPage()
    {
        int total = _allProcesses.Count;
        int start = _processPage * ProcessPageSize;
        var page = _allProcesses.Skip(start).Take(ProcessPageSize).ToList();
        SyncUsageList(_liveProcesses, page, withDots: true);

        int shown = page.Count;
        int from = total == 0 ? 0 : start + 1;
        int to = start + shown;
        ProcessPageLabel.Text = total == 0
            ? "Showing 0 of 0 processes"
            : $"Showing {from}–{to} of {total} processes";
    }

    private void ProcessPrev_Click(object sender, RoutedEventArgs e)
    {
        if (_processPage <= 0) return;
        _processPage--;
        RefreshProcessPage();
    }

    private void ProcessNext_Click(object sender, RoutedEventArgs e)
    {
        int maxPage = Math.Max(0, (_allProcesses.Count - 1) / ProcessPageSize);
        if (_processPage >= maxPage) return;
        _processPage++;
        RefreshProcessPage();
    }

    /// <summary>
    /// Update rows in place when possible so DataGrid does not rebuild its visual tree every second.
    /// </summary>
    private static void SyncUsageList(ObservableCollection<UsageRow> target, IReadOnlyList<NamedUsage> source, bool withDots = false)
    {
        // Shrink
        while (target.Count > source.Count)
            target.RemoveAt(target.Count - 1);

        for (int i = 0; i < source.Count; i++)
        {
            var u = source[i];
            string down = FormatBytesShort(u.BytesDown);
            string up = FormatBytesShort(u.BytesUp);
            string total = FormatBytesShort(u.TotalBytes);
            var dot = withDots ? DotFor(u.Name) : System.Windows.Media.Brushes.Transparent;

            if (i < target.Count)
            {
                var row = target[i];
                row.Name = u.Name;
                row.DownDisplay = down;
                row.UpDisplay = up;
                row.TotalDisplay = total;
                row.DotBrush = dot;
            }
            else
            {
                target.Add(new UsageRow
                {
                    Name = u.Name,
                    DownDisplay = down,
                    UpDisplay = up,
                    TotalDisplay = total,
                    DotBrush = dot,
                });
            }
        }
    }

    private static SolidColorBrush DotFor(string name)
    {
        int h = name.GetHashCode();
        if (h < 0) h = -h;
        return DotPalette[h % DotPalette.Length];
    }

    // ---------- History ----------

    private void PeriodCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) LoadHistory();
    }

    private void RefreshHistory_Click(object sender, RoutedEventArgs e) => LoadHistory();

    private void LoadHistory()
    {
        if (PeriodCombo == null || HistoryDomainsGrid == null) return;

        var (from, to, _) = ResolvePeriod();
        try
        {
            var domains = _db.GetTopDomains(from, to, 25);
            var processes = _db.GetTopProcesses(from, to, 25);
            var totals = _db.GetTotals(from, to);

            _histDomains.Clear();
            foreach (var d in domains)
            {
                _histDomains.Add(new HistoryDomainRow
                {
                    Domain = d.Domain,
                    DownDisplay = FormatBytesShort(d.BytesDown),
                    UpDisplay = FormatBytesShort(d.BytesUp),
                    TotalDisplay = FormatBytesShort(d.TotalBytes),
                });
            }

            _histProcesses.Clear();
            foreach (var p in processes)
            {
                _histProcesses.Add(new HistoryProcessRow
                {
                    ProcessName = p.ProcessName,
                    DownDisplay = FormatBytesShort(p.BytesDown),
                    UpDisplay = FormatBytesShort(p.BytesUp),
                    TotalDisplay = FormatBytesShort(p.TotalBytes),
                });
            }

            HistoryTotalsText.Text =
                $"↓ {FormatBytesShort(totals.Down)}   ↑ {FormatBytesShort(totals.Up)}   " +
                $"Σ {FormatBytesShort(totals.Up + totals.Down)}";
        }
        catch (Exception ex)
        {
            HistoryTotalsText.Text = $"History error: {ex.Message}";
        }
    }

    private (DateTime From, DateTime To, string Granularity) ResolvePeriod()
    {
        var localNow = DateTime.Now;
        string tag = "today";
        if (PeriodCombo?.SelectedItem is ComboBoxItem item && item.Tag is string t)
            tag = t;

        DateTime fromLocal = tag switch
        {
            "yesterday" => localNow.Date.AddDays(-1),
            "week" => localNow.Date.AddDays(-(int)localNow.DayOfWeek),
            "month" => new DateTime(localNow.Year, localNow.Month, 1),
            "7d" => localNow.Date.AddDays(-7),
            "30d" => localNow.Date.AddDays(-30),
            "all" => new DateTime(2000, 1, 1),
            _ => localNow.Date,
        };

        DateTime toLocal = tag switch
        {
            "yesterday" => localNow.Date,
            _ => localNow.AddDays(1).Date,
        };

        string granularity = tag is "today" or "yesterday" or "7d" ? "hour" : "day";
        return (fromLocal.ToUniversalTime(), toLocal.ToUniversalTime(), granularity);
    }

    // ---------- Speed test ----------

    private async void RunSpeedTest_Click(object sender, RoutedEventArgs e)
    {
        if (_speedTest.IsRunning) return;

        BtnRunSpeedTest.IsEnabled = false;
        BtnCancelSpeedTest.IsEnabled = true;
        SpeedTestStatusText.Text = "Starting…";
        SpeedDownLive.Text = "";
        SpeedUpLive.Text = "";
        AppLog.Info("Speed test started");

        try
        {
            var result = await _speedTest.RunAsync().ConfigureAwait(true);

            // Only persist completed runs (cancel discards; failed is stored for diagnostics)
            if (result.Status == "completed")
            {
                _db.InsertSpeedTestResult(result);
                ApplyLatestSpeedResult(result);
                AppLog.Success(
                    $"Speed test complete: ↓ {result.DownloadMbps:0.00} Mbps  ↑ {result.UploadMbps:0.00} Mbps  " +
                    $"ping {result.PingMs:0.0} ms");
            }
            else if (result.Status == "cancelled")
            {
                SpeedTestStatusText.Text = "Cancelled — result not saved";
                AppLog.Warn("Speed test cancelled");
            }
            else
            {
                // Failed/incomplete — do not save partial numbers as valid results
                SpeedTestStatusText.Text = result.ErrorMessage ?? "Test failed";
                AppLog.Error($"Speed test failed: {result.ErrorMessage}");
            }

            LoadSpeedTestHistory();
        }
        catch (Exception ex)
        {
            SpeedTestStatusText.Text = ex.Message;
            AppLog.Error($"Speed test error: {ex.Message}");
        }
        finally
        {
            BtnRunSpeedTest.IsEnabled = true;
            BtnCancelSpeedTest.IsEnabled = false;
        }
    }

    private void CancelSpeedTest_Click(object sender, RoutedEventArgs e)
    {
        _speedTest.Cancel();
        SpeedTestStatusText.Text = "Cancelling…";
    }

    private void ClearSpeedTestHistory_Click(object sender, RoutedEventArgs e)
    {
        var result = System.Windows.MessageBox.Show(this,
            "Delete all saved speed test results?",
            "Clear speed test history",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes) return;

        try
        {
            _db.ClearSpeedTestResults();
            LoadSpeedTestHistory();
            ClearSpeedResultCards();
            AppLog.Warn("Speed test history cleared");
        }
        catch (Exception ex)
        {
            AppLog.Error($"Clear speed test history failed: {ex.Message}");
        }
    }

    private void SpeedTestHistory_DeleteSelected(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (SpeedTestHistoryGrid.SelectedItem is not SpeedTestHistoryRow row) return;

        var confirm = System.Windows.MessageBox.Show(this,
            $"Delete result from {row.WhenDisplay}?",
            "Delete result",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            _db.DeleteSpeedTestResult(row.Id);
            LoadSpeedTestHistory();
            var latest = _db.GetLatestSpeedTestResult();
            if (latest != null) ApplyLatestSpeedResult(latest);
            else ClearSpeedResultCards();
        }
        catch (Exception ex)
        {
            AppLog.Error($"Delete speed test result failed: {ex.Message}");
        }
    }

    private void OnSpeedTestProgress(object? sender, SpeedTestProgress p)
    {
        Dispatcher.InvokeAsync(() => ApplySpeedTestProgress(p));
    }

    private void ApplySpeedTestProgress(SpeedTestProgress p)
    {
        SpeedTestStatusText.Text = p.StatusMessage ?? p.Phase.ToString();
        if (!string.IsNullOrEmpty(p.Server))
            SpeedServerText.Text = $"Server: {p.Server}";

        switch (p.Phase)
        {
            case SpeedTestPhase.TestingPing:
                if (p.PingMs > 0) SpeedPingValue.Text = $"{p.PingMs:0.0}";
                if (p.JitterMs > 0) SpeedJitterValue.Text = $"{p.JitterMs:0.0}";
                break;
            case SpeedTestPhase.TestingDownload:
                SpeedDownLive.Text = p.CurrentMbps > 0 ? $"Live {p.CurrentMbps:0.00} Mbps" : "Measuring…";
                if (p.DownloadMbps > 0) SpeedDownValue.Text = $"{p.DownloadMbps:0.00}";
                if (p.PingMs > 0) SpeedPingValue.Text = $"{p.PingMs:0.0}";
                if (p.JitterMs > 0) SpeedJitterValue.Text = $"{p.JitterMs:0.0}";
                break;
            case SpeedTestPhase.TestingUpload:
                SpeedUpLive.Text = p.CurrentMbps > 0 ? $"Live {p.CurrentMbps:0.00} Mbps" : "Measuring…";
                if (p.UploadMbps > 0) SpeedUpValue.Text = $"{p.UploadMbps:0.00}";
                if (p.DownloadMbps > 0) SpeedDownValue.Text = $"{p.DownloadMbps:0.00}";
                break;
            case SpeedTestPhase.Complete:
                SpeedDownValue.Text = $"{p.DownloadMbps:0.00}";
                SpeedUpValue.Text = $"{p.UploadMbps:0.00}";
                SpeedPingValue.Text = $"{p.PingMs:0.0}";
                SpeedJitterValue.Text = $"{p.JitterMs:0.0}";
                SpeedDownLive.Text = "";
                SpeedUpLive.Text = "";
                break;
        }
    }

    private void ApplyLatestSpeedResult(SpeedTestResult r)
    {
        SpeedDownValue.Text = $"{r.DownloadMbps:0.00}";
        SpeedUpValue.Text = $"{r.UploadMbps:0.00}";
        SpeedPingValue.Text = $"{r.PingMs:0.0}";
        SpeedJitterValue.Text = $"{r.JitterMs:0.0}";
        SpeedServerText.Text = $"Server: {r.Server}";
        SpeedIfaceText.Text = string.IsNullOrEmpty(r.NetworkInterface)
            ? "Interface: —"
            : $"Interface: {r.NetworkInterface}";
        SpeedTestStatusText.Text = r.Timestamp.ToLocalTime().ToString("g");
        SpeedDownLive.Text = "";
        SpeedUpLive.Text = "";
    }

    private void ClearSpeedResultCards()
    {
        SpeedDownValue.Text = "—";
        SpeedUpValue.Text = "—";
        SpeedPingValue.Text = "—";
        SpeedJitterValue.Text = "—";
        SpeedServerText.Text = "Server: —";
        SpeedIfaceText.Text = "Interface: —";
        SpeedTestStatusText.Text = "Ready";
        SpeedDownLive.Text = "";
        SpeedUpLive.Text = "";
    }

    private void LoadSpeedTestHistory()
    {
        if (SpeedTestHistoryGrid == null) return;
        try
        {
            var results = _db.GetSpeedTestResults(100);
            _speedTestHistory.Clear();
            foreach (var r in results)
            {
                _speedTestHistory.Add(new SpeedTestHistoryRow
                {
                    Id = r.Id,
                    WhenDisplay = r.Timestamp.ToLocalTime().ToString("g"),
                    DownDisplay = r.Status == "completed" ? $"{r.DownloadMbps:0.00}" : "—",
                    UpDisplay = r.Status == "completed" ? $"{r.UploadMbps:0.00}" : "—",
                    PingDisplay = r.Status == "completed" ? $"{r.PingMs:0.0}" : "—",
                    JitterDisplay = r.Status == "completed" ? $"{r.JitterMs:0.0}" : "—",
                    Server = r.Server,
                    Status = r.Status,
                });
            }

            // Trend uses completed runs only, chronological oldest → newest
            _speedTestTrend = results
                .Where(x => x.Status == "completed")
                .OrderBy(x => x.Timestamp)
                .ToList();

            var latest = results.FirstOrDefault(x => x.Status == "completed");
            if (latest != null && !_speedTest.IsRunning)
                ApplyLatestSpeedResult(latest);

            DrawSpeedTestTrend();
        }
        catch (Exception ex)
        {
            SpeedTestStatusText.Text = $"History error: {ex.Message}";
        }
    }

    private void SpeedTestTrendCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
        => DrawSpeedTestTrend();

    private void DrawSpeedTestTrend()
    {
        var canvas = SpeedTestTrendCanvas;
        if (canvas == null) return;
        canvas.Children.Clear();
        double w = canvas.ActualWidth;
        double h = canvas.ActualHeight;
        if (w < 20 || h < 20) return;

        var samples = _speedTestTrend;
        if (samples.Count == 0)
        {
            // Empty state hint
            canvas.Children.Add(new TextBlock
            {
                Text = "Run a test to see trends",
                Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush"),
                FontSize = 12,
            });
            return;
        }

        // Reuse the same smooth path chart approach as the latency chart
        var asSpeed = samples.Select(s => new SpeedSample
        {
            Timestamp = s.Timestamp,
            // Store Mbps * 1e6 / 8 as faux "bytes/s" scale isn't needed — we only need relative values.
            // Use raw Mbps * 1000 as synthetic values so chart math works.
            BytesDown = (long)(s.DownloadMbps * 1000),
            BytesUp = (long)(s.UploadMbps * 1000),
        }).ToList();

        // Pad to at least 2 points for line drawing
        if (asSpeed.Count == 1)
            asSpeed.Insert(0, asSpeed[0]);

        double max = asSpeed.Max(s => Math.Max(s.BytesDown, s.BytesUp));
        if (max < 1) max = 1;

        double padL = 4, padR = 4, padT = 8, padB = 8;
        double plotW = w - padL - padR;
        double plotH = h - padT - padB;

        var gridBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1C, 0x27, 0x40));
        gridBrush.Freeze();
        for (int i = 0; i <= 3; i++)
        {
            double y = padT + plotH * i / 3.0;
            canvas.Children.Add(new Line
            {
                X1 = padL, X2 = w - padR, Y1 = y, Y2 = y,
                Stroke = gridBrush, StrokeThickness = 1,
            });
        }

        var downPts = BuildSmoothPoints(asSpeed, s => s.BytesDown, max, padL, padT, plotW, plotH);
        var upPts = BuildSmoothPoints(asSpeed, s => s.BytesUp, max, padL, padT, plotW, plotH);
        var green = (SolidColorBrush)FindResource("GreenBrush");
        var orange = (SolidColorBrush)FindResource("OrangeBrush");
        AddAreaPath(canvas, downPts, padT + plotH, green, 0.12);
        AddAreaPath(canvas, upPts, padT + plotH, orange, 0.10);
        AddLinePath(canvas, downPts, green, 2.0);
        AddLinePath(canvas, upPts, orange, 2.0);
    }

    // ---------- Latency chart ----------

    private void LatencyCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawLatencyChart();
    private void MetricsCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawMetricsChart();

    private void DrawLatencyChart() => DrawSpeedChart(LatencyCanvas);
    private void DrawMetricsChart() => DrawSpeedChart(MetricsCanvas);

    private void DrawSpeedChart(Canvas canvas)
    {
        if (canvas == null) return;
        canvas.Children.Clear();
        double w = canvas.ActualWidth;
        double h = canvas.ActualHeight;
        if (w < 20 || h < 20) return;

        // Pad history to 60 samples
        var samples = _speedHistory.ToList();
        while (samples.Count < 60)
            samples.Insert(0, new SpeedSample());
        if (samples.Count > 60)
            samples = samples.Skip(samples.Count - 60).ToList();

        double max = samples.Max(s => Math.Max(s.BytesDown, s.BytesUp));
        if (max < 1) max = 1;

        double padL = 4, padR = 4, padT = 8, padB = 8;
        double plotW = w - padL - padR;
        double plotH = h - padT - padB;

        // Subtle horizontal grid
        var gridBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1C, 0x27, 0x40));
        gridBrush.Freeze();
        for (int i = 0; i <= 3; i++)
        {
            double y = padT + plotH * i / 3.0;
            canvas.Children.Add(new Line
            {
                X1 = padL, X2 = w - padR, Y1 = y, Y2 = y,
                Stroke = gridBrush, StrokeThickness = 1,
            });
        }

        var downPts = BuildSmoothPoints(samples, s => s.BytesDown, max, padL, padT, plotW, plotH);
        var upPts = BuildSmoothPoints(samples, s => s.BytesUp, max, padL, padT, plotW, plotH);

        var green = (SolidColorBrush)FindResource("GreenBrush");
        var orange = (SolidColorBrush)FindResource("OrangeBrush");

        AddAreaPath(canvas, downPts, padT + plotH, green, 0.12);
        AddAreaPath(canvas, upPts, padT + plotH, orange, 0.10);
        AddLinePath(canvas, downPts, green, 2.0);
        AddLinePath(canvas, upPts, orange, 2.0);
    }

    // ---------- Metrics / Logs / Settings ----------

    private void RefreshMetricsUi()
    {
        if (MetricPeakDown == null) return;

        MetricPeakDown.Text = TrayIconManager.FormatRate(_peakDown);
        MetricPeakUp.Text = TrayIconManager.FormatRate(_peakUp);
        long avgDown = _sampleTicks > 0 ? _sumDown / _sampleTicks : 0;
        long avgUp = _sampleTicks > 0 ? _sumUp / _sampleTicks : 0;
        MetricAvgDown.Text = TrayIconManager.FormatRate(avgDown);
        MetricAvgUp.Text = TrayIconManager.FormatRate(avgUp);

        var elapsed = DateTime.Now - _sessionStart;
        MetricSessionDuration.Text = elapsed.TotalHours >= 1
            ? $"{(int)elapsed.TotalHours}h {elapsed.Minutes}m {elapsed.Seconds}s"
            : $"{elapsed.Minutes}m {elapsed.Seconds}s";

        MetricDomainCount.Text = _allDomains.Count.ToString();
        MetricProcessCount.Text = _allProcesses.Count.ToString();

        // Session totals from last snapshot labels already updated; use speed history sum if needed
        // Prefer live formatted values from session cards when available
        if (SessionDownValue != null && SessionDownUnit != null)
            MetricTotalDown.Text = $"{SessionDownValue.Text}{SessionDownUnit.Text}";
        if (SessionUpValue != null && SessionUpUnit != null)
            MetricTotalUp.Text = $"{SessionUpValue.Text}{SessionUpUnit.Text}";

        string topDomain = _allDomains.Count > 0 ? _allDomains[0].Name : "—";
        string topProc = _allProcesses.Count > 0 ? _allProcesses[0].Name : "—";
        MetricTopPair.Text = $"Top domain: {topDomain}   ·   Top process: {topProc}";

        DrawMetricsChart();
    }

    private void UpdateLogCount()
    {
        if (LogCountLabel == null) return;
        int n = AppLog.Entries.Count;
        LogCountLabel.Text = n == 1 ? "1 entry" : $"{n} entries";
    }

    private void ClearLogs_Click(object sender, RoutedEventArgs e)
    {
        AppLog.Clear();
        AppLog.Info("Log cleared");
        UpdateLogCount();
    }

    private void CopyLogs_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var lines = AppLog.Entries.Select(x => $"{x.TimeDisplay} [{x.LevelDisplay}] {x.Message}");
            System.Windows.Clipboard.SetText(string.Join(Environment.NewLine, lines));
            AppLog.Success("Logs copied to clipboard");
        }
        catch (Exception ex)
        {
            AppLog.Error($"Copy failed: {ex.Message}");
        }
    }

    private void LoadSettingsUi()
    {
        if (SettingsDbPath == null) return;

        SettingsAdapterText.Text = _capture.ActiveDeviceName
            ?? (InterfaceCombo.SelectedItem as ComboBoxItem)?.Content?.ToString()
            ?? "No adapter selected";
        SettingsCaptureStatus.Text = _capture.IsRunning ? "Capturing" : "Stopped";
        SettingsCaptureStatus.Foreground = _capture.IsRunning
            ? (System.Windows.Media.Brush)FindResource("GreenBrush")
            : (System.Windows.Media.Brush)FindResource("OrangeBrush");

        SettingsDbPath.Text = _db.DatabasePath;
        try
        {
            SettingsDbCount.Text = $"{_db.CountSamples():N0} stored records";
        }
        catch
        {
            SettingsDbCount.Text = "— stored records";
        }

        var days = _db.GetSetting("retention_days");
        RetentionDaysBox.Text = string.IsNullOrEmpty(days) ? "30" : days;
    }

    private void SaveRetention_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(RetentionDaysBox.Text.Trim(), out int days) || days < 1 || days > 3650)
        {
            System.Windows.MessageBox.Show(this, "Enter a number of days between 1 and 3650.",
                "WindTraffic", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _db.SetSetting("retention_days", days.ToString());
        AppLog.Success($"Retention policy set to {days} days");
        System.Windows.MessageBox.Show(this, $"Retention saved: {days} days.",
            "WindTraffic", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OpenDbFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = IOPath.GetDirectoryName(_db.DatabasePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
                AppLog.Info($"Opened folder: {dir}");
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"Open folder failed: {ex.Message}");
        }
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        var result = System.Windows.MessageBox.Show(this,
            "Delete all historical traffic data from the local database?\nThis cannot be undone.",
            "Clear history",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes) return;

        try
        {
            _db.ClearAllTrafficData();
            LoadHistory();
            LoadSettingsUi();
            AppLog.Warn("Historical traffic data cleared");
            System.Windows.MessageBox.Show(this, "History cleared.", "WindTraffic",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppLog.Error($"Clear history failed: {ex.Message}");
            System.Windows.MessageBox.Show(this, ex.Message, "WindTraffic",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static PointCollection BuildSmoothPoints(
        List<SpeedSample> samples, Func<SpeedSample, long> selector,
        double max, double padL, double padT, double plotW, double plotH)
    {
        int n = samples.Count;
        var pts = new PointCollection(n);
        for (int i = 0; i < n; i++)
        {
            double x = padL + (n == 1 ? 0 : plotW * i / (n - 1));
            double v = selector(samples[i]) / max;
            double y = padT + plotH * (1.0 - v);
            pts.Add(new System.Windows.Point(x, y));
        }
        return pts;
    }

    private static void AddLinePath(Canvas canvas, PointCollection pts, System.Windows.Media.Brush stroke, double thickness)
    {
        if (pts.Count < 2) return;
        var geo = new PathGeometry();
        var fig = new PathFigure { StartPoint = pts[0], IsClosed = false };
        fig.Segments.Add(new PolyBezierSegment(BuildBezier(pts), true));
        geo.Figures.Add(fig);
        canvas.Children.Add(new WpfPath
        {
            Data = geo,
            Stroke = stroke,
            StrokeThickness = thickness,
            StrokeLineJoin = PenLineJoin.Round,
        });
    }

    private static void AddAreaPath(Canvas canvas, PointCollection pts, double baselineY, System.Windows.Media.Brush fill, double opacity)
    {
        if (pts.Count < 2) return;
        var geo = new PathGeometry();
        var fig = new PathFigure { StartPoint = new System.Windows.Point(pts[0].X, baselineY), IsClosed = true };
        fig.Segments.Add(new LineSegment(pts[0], false));
        fig.Segments.Add(new PolyBezierSegment(BuildBezier(pts), true));
        fig.Segments.Add(new LineSegment(new System.Windows.Point(pts[^1].X, baselineY), false));
        geo.Figures.Add(fig);

        var brush = fill.Clone();
        brush.Opacity = opacity;
        canvas.Children.Add(new WpfPath
        {
            Data = geo,
            Fill = brush,
            StrokeThickness = 0,
        });
    }

    /// <summary>Catmull-Rom style control points for PolyBezierSegment (triples).</summary>
    private static PointCollection BuildBezier(PointCollection pts)
    {
        // Simple polyline as cubic with mid control points for smoother look
        var result = new PointCollection();
        for (int i = 0; i < pts.Count - 1; i++)
        {
            var p0 = i > 0 ? pts[i - 1] : pts[i];
            var p1 = pts[i];
            var p2 = pts[i + 1];
            var p3 = i + 2 < pts.Count ? pts[i + 2] : p2;

            // Catmull-Rom to Bezier
            var c1 = new System.Windows.Point(
                p1.X + (p2.X - p0.X) / 6.0,
                p1.Y + (p2.Y - p0.Y) / 6.0);
            var c2 = new System.Windows.Point(
                p2.X - (p3.X - p1.X) / 6.0,
                p2.Y - (p3.Y - p1.Y) / 6.0);

            result.Add(c1);
            result.Add(c2);
            result.Add(p2);
        }
        return result;
    }

    // ---------- Formatting ----------

    private static (string Value, string Unit) SplitRate(long bytesPerSecond)
    {
        double v = bytesPerSecond;
        string[] units = ["B/s", "KB/s", "MB/s", "GB/s"];
        int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return (i == 0 ? $"{(long)v}" : $"{v:0.00}", units[i]);
    }

    private static (string Value, string Unit) SplitBytes(long bytes)
    {
        double v = bytes;
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return (i == 0 ? $"{(long)v}" : $"{v:0.00}", units[i]);
    }

    private static string FormatBytesShort(long bytes)
    {
        var (v, u) = SplitBytes(bytes);
        return $"{v} {u}";
    }

    private static string Truncate(string s, int max)
        => s.Length <= max ? s : s[..(max - 1)] + "…";

    // ---------- Window ----------

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        if (_allowClose) return;
        e.Cancel = true;
        Hide();
    }

    private sealed class UsageRow : INotifyPropertyChanged
    {
        private string _name = "";
        private string _downDisplay = "";
        private string _upDisplay = "";
        private string _totalDisplay = "";
        private System.Windows.Media.Brush _dotBrush = System.Windows.Media.Brushes.Transparent;

        public string Name
        {
            get => _name;
            set { if (_name == value) return; _name = value; OnPropertyChanged(nameof(Name)); }
        }
        public string DownDisplay
        {
            get => _downDisplay;
            set { if (_downDisplay == value) return; _downDisplay = value; OnPropertyChanged(nameof(DownDisplay)); }
        }
        public string UpDisplay
        {
            get => _upDisplay;
            set { if (_upDisplay == value) return; _upDisplay = value; OnPropertyChanged(nameof(UpDisplay)); }
        }
        public string TotalDisplay
        {
            get => _totalDisplay;
            set { if (_totalDisplay == value) return; _totalDisplay = value; OnPropertyChanged(nameof(TotalDisplay)); }
        }
        public System.Windows.Media.Brush DotBrush
        {
            get => _dotBrush;
            set { if (Equals(_dotBrush, value)) return; _dotBrush = value; OnPropertyChanged(nameof(DotBrush)); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged(string name)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private sealed class HistoryDomainRow
    {
        public string Domain { get; set; } = "";
        public string DownDisplay { get; set; } = "";
        public string UpDisplay { get; set; } = "";
        public string TotalDisplay { get; set; } = "";
    }

    private sealed class HistoryProcessRow
    {
        public string ProcessName { get; set; } = "";
        public string DownDisplay { get; set; } = "";
        public string UpDisplay { get; set; } = "";
        public string TotalDisplay { get; set; } = "";
    }

    private sealed class SpeedTestHistoryRow
    {
        public long Id { get; set; }
        public string WhenDisplay { get; set; } = "";
        public string DownDisplay { get; set; } = "";
        public string UpDisplay { get; set; } = "";
        public string PingDisplay { get; set; } = "";
        public string JitterDisplay { get; set; } = "";
        public string Server { get; set; } = "";
        public string Status { get; set; } = "";
    }
}

