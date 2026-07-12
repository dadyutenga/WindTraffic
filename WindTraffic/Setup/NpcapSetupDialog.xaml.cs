using System.Diagnostics;
using System.Windows;
using WindTraffic.Capture;

namespace WindTraffic.Setup;

public partial class NpcapSetupDialog : Window
{
    public bool ShouldRetry { get; private set; }

    public NpcapSetupDialog()
    {
        InitializeComponent();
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
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, $"Could not open browser: {ex.Message}", "WindTraffic",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (NetworkCaptureService.IsNpcapAvailable())
        {
            ShouldRetry = true;
            DialogResult = true;
            Close();
        }
        else
        {
            System.Windows.MessageBox.Show(this,
                "Npcap still doesn't appear to be available. Make sure installation finished, then try again.",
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
