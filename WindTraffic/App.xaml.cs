using System.Windows;
using WindTraffic.Capture;
using WindTraffic.Models;
using WindTraffic.Services;
using WindTraffic.Setup;
using WindTraffic.Storage;

namespace WindTraffic;

public partial class App : System.Windows.Application
{
    private NetworkCaptureService? _capture;
    private TrafficDbContext? _db;
    private SampleWriteBuffer? _sampleBuffer;
    private RollupService? _rollup;
    private RetentionPolicy? _retention;
    private TrayIconManager? _tray;
    private MainWindow? _main;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // WinForms for NotifyIcon
        System.Windows.Forms.Application.EnableVisualStyles();
        System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);

        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // Npcap check (fast path; device enumeration itself is deferred to background)
        if (!NetworkCaptureService.IsNpcapAvailable())
        {
            var dlg = new NpcapSetupDialog();
            var ok = dlg.ShowDialog();
            if (ok != true || !NetworkCaptureService.IsNpcapAvailable())
            {
                Shutdown();
                return;
            }
        }

        _db = new TrafficDbContext();
        _sampleBuffer = new SampleWriteBuffer(_db);
        _rollup = new RollupService(_db);
        _retention = new RetentionPolicy(_db);

        _capture = new NetworkCaptureService();
        _capture.SnapshotReady += OnSnapshotForTray;
        _capture.SamplesReady += OnSamples;

        _tray = new TrayIconManager();
        _tray.OpenMainWindowRequested += (_, _) => ShowMain();
        _tray.ExitRequested += (_, _) => ExitApp();

        _main = new MainWindow(_capture, _db);
        _main.Show();
        AppLog.Info("WindTraffic started — initializing capture…");

        // Device enumeration + capture open can be slow; never block the UI thread on it
        var preferred = _main.PreferredDeviceName ?? _db.GetSetting("capture_device");
        var capture = _capture;
        Task.Run(() =>
        {
            try
            {
                capture.Start(preferred);
                AppLog.Success($"Capture started on: {capture.ActiveDeviceName ?? preferred ?? "default"}");
                Dispatcher.InvokeAsync(() => _main?.NotifyCaptureStarted());
            }
            catch (Exception ex)
            {
                AppLog.Error($"Capture failed to start: {ex.Message}");
                Dispatcher.InvokeAsync(() =>
                {
                    System.Windows.MessageBox.Show(
                        $"Could not start packet capture:\n{ex.Message}\n\n" +
                        "Ensure Npcap is installed and you are running as Administrator.",
                        "WindTraffic",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    _main?.NotifyCaptureFailed(ex.Message);
                });
            }
        });
    }

    private void OnSnapshotForTray(object? sender, TrafficSnapshot snapshot)
    {
        try { _tray?.Update(snapshot); }
        catch { /* tray updates are best-effort */ }
    }

    private void OnSamples(object? sender, IReadOnlyList<TrafficSample> samples)
    {
        try { _sampleBuffer?.Enqueue(samples); }
        catch { /* persistence failures should not stop capture */ }
    }

    private void ShowMain()
    {
        if (_main == null) return;
        if (!_main.IsVisible)
            _main.Show();
        if (_main.WindowState == WindowState.Minimized)
            _main.WindowState = WindowState.Normal;
        _main.Activate();
    }

    private void ExitApp()
    {
        _main?.AllowClose();
        _capture?.Stop();
        _capture?.Dispose();
        _sampleBuffer?.Dispose();
        _rollup?.Dispose();
        _retention?.Dispose();
        _tray?.Dispose();
        _db?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _capture?.Stop();
        _capture?.Dispose();
        _sampleBuffer?.Dispose();
        _rollup?.Dispose();
        _retention?.Dispose();
        _tray?.Dispose();
        _db?.Dispose();
        base.OnExit(e);
    }
}
