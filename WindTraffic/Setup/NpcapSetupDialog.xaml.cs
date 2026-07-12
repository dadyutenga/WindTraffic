using System.Diagnostics;
using System.Windows;
using WindTraffic.Capture;

namespace WindTraffic.Setup;

public partial class NpcapSetupDialog : Window
{
    public bool ShouldRetry { get; private set; }
    private bool _busy;

    public NpcapSetupDialog()
    {
        InitializeComponent();
        Loaded += (_, _) => RefreshBundledUi();
    }

    private void RefreshBundledUi()
    {
        var path = NpcapInstaller.FindBundledInstaller();
        if (path != null)
        {
            BtnInstallBundled.Visibility = Visibility.Visible;
            BundledHintText.Visibility = Visibility.Visible;
            BundledHintText.Text = $"Bundled installer found:\n{path}";
            InstructionsText.Text =
                "A Npcap installer is bundled with WindTraffic. Click “Install bundled Npcap”, " +
                "finish the wizard (WinPcap API compatibility recommended), then click Retry.";
        }
        else
        {
            BtnInstallBundled.Visibility = Visibility.Collapsed;
            BundledHintText.Visibility = Visibility.Collapsed;
            InstructionsText.Text =
                "Click “Download & install” to get Npcap from the official site, " +
                "finish the wizard (WinPcap API compatibility recommended), then click Retry.";
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        BtnInstallBundled.IsEnabled = !busy;
        BtnDownloadInstall.IsEnabled = !busy;
        BtnRetry.IsEnabled = !busy;
    }

    private void InstallBundled_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true);
        StatusText.Text = "Starting bundled Npcap installer…";

        try
        {
            if (!NpcapInstaller.TryRunBundled(out var path, out var error))
            {
                StatusText.Text = error ?? "Bundled installer failed.";
                System.Windows.MessageBox.Show(this,
                    error ?? "Could not run bundled Npcap installer.",
                    "WindTraffic", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            StatusText.Text = "Installer finished. Click Retry if Npcap is ready.";
            if (NetworkCaptureService.IsNpcapAvailable())
            {
                ShouldRetry = true;
                DialogResult = true;
                Close();
            }
            else
            {
                System.Windows.MessageBox.Show(this,
                    "Npcap installer finished, but the driver is not visible yet.\n\n" +
                    "If installation succeeded, try Retry. A reboot is sometimes required.",
                    "WindTraffic", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        finally
        {
            SetBusy(false);
            RefreshBundledUi();
        }
    }

    private async void DownloadInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true);

        var progress = new Progress<string>(msg => StatusText.Text = msg);
        try
        {
            var (ok, _, error) = await NpcapInstaller.DownloadAndRunAsync(progress).ConfigureAwait(true);
            if (!ok)
            {
                StatusText.Text = error ?? "Download/install failed.";
                System.Windows.MessageBox.Show(this,
                    $"Could not download or run Npcap:\n{error}\n\nYou can open the website instead.",
                    "WindTraffic", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            StatusText.Text = "Installer finished. Click Retry if Npcap is ready.";
            if (NetworkCaptureService.IsNpcapAvailable())
            {
                ShouldRetry = true;
                DialogResult = true;
                Close();
            }
            else
            {
                System.Windows.MessageBox.Show(this,
                    "Npcap installer finished, but the driver is not visible yet.\n\n" +
                    "If installation succeeded, try Retry. A reboot is sometimes required.",
                    "WindTraffic", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OpenDownload_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "https://npcap.com/#download",
                UseShellExecute = true,
            });
            StatusText.Text = "Opened npcap.com — install, then click Retry.";
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, $"Could not open browser: {ex.Message}", "WindTraffic",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        if (NetworkCaptureService.IsNpcapAvailable())
        {
            ShouldRetry = true;
            DialogResult = true;
            Close();
        }
        else
        {
            StatusText.Text = "Npcap still not detected.";
            System.Windows.MessageBox.Show(this,
                "Npcap still doesn't appear to be available. Make sure installation finished, then try again.\n\n" +
                "A reboot is sometimes required after installing the driver.",
                "WindTraffic",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
    }

    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        ShouldRetry = false;
        DialogResult = false;
        Close();
    }
}
