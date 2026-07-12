using System.Drawing;
using System.Windows.Forms;
using WindTraffic.Models;

namespace WindTraffic;

/// <summary>
/// WinForms NotifyIcon for system tray presence, live tooltip, and context menu.
/// </summary>
public sealed class TrayIconManager : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _speedItem;
    private readonly ToolStripMenuItem _topDomainItem;
    private readonly ToolStripMenuItem _topProcessItem;

    public event EventHandler? OpenMainWindowRequested;
    public event EventHandler? ExitRequested;

    public TrayIconManager()
    {
        _speedItem = new ToolStripMenuItem("↓ 0 B/s  ↑ 0 B/s") { Enabled = false };
        _topDomainItem = new ToolStripMenuItem("Top domain: —") { Enabled = false };
        _topProcessItem = new ToolStripMenuItem("Top process: —") { Enabled = false };

        var menu = new ContextMenuStrip();
        menu.Items.Add(_speedItem);
        menu.Items.Add(_topDomainItem);
        menu.Items.Add(_topProcessItem);
        menu.Items.Add(new ToolStripSeparator());
        var open = new ToolStripMenuItem("Open WindTraffic", null, (_, _) =>
            OpenMainWindowRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add(open);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Exit", null, (_, _) =>
            ExitRequested?.Invoke(this, EventArgs.Empty)));

        _icon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Visible = true,
            Text = "WindTraffic",
            ContextMenuStrip = menu,
        };

        _icon.DoubleClick += (_, _) =>
            OpenMainWindowRequested?.Invoke(this, EventArgs.Empty);
    }

    public void Update(TrafficSnapshot snapshot)
    {
        string down = FormatRate(snapshot.BytesDownPerSecond);
        string up = FormatRate(snapshot.BytesUpPerSecond);
        string domain = Truncate(snapshot.TopDomainName ?? "—", 28);
        string process = Truncate(snapshot.TopProcessName ?? "—", 28);

        string tip = $"WindTraffic\n↓ {down}  ↑ {up}\n{domain}\n{process}";
        // NotifyIcon.Text max length is 63 characters
        _icon.Text = tip.Length <= 63 ? tip : $"WindTraffic\n↓ {down}  ↑ {up}";

        if (_speedItem.GetCurrentParent()?.InvokeRequired == true)
        {
            _speedItem.GetCurrentParent()!.BeginInvoke(() => ApplyMenu(down, up, domain, process));
        }
        else
        {
            ApplyMenu(down, up, domain, process);
        }
    }

    private void ApplyMenu(string down, string up, string domain, string process)
    {
        _speedItem.Text = $"↓ {down}  ↑ {up}";
        _topDomainItem.Text = $"Top domain: {domain}";
        _topProcessItem.Text = $"Top process: {process}";
    }

    public static string FormatRate(long bytesPerSecond)
    {
        double v = bytesPerSecond;
        string[] units = ["B/s", "KB/s", "MB/s", "GB/s"];
        int i = 0;
        while (v >= 1024 && i < units.Length - 1)
        {
            v /= 1024;
            i++;
        }
        return i == 0 ? $"{(long)v} {units[i]}" : $"{v:0.##} {units[i]}";
    }

    public static string FormatBytes(long bytes)
    {
        double v = bytes;
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        int i = 0;
        while (v >= 1024 && i < units.Length - 1)
        {
            v /= 1024;
            i++;
        }
        return i == 0 ? $"{(long)v} {units[i]}" : $"{v:0.##} {units[i]}";
    }

    private static string Truncate(string s, int max)
        => s.Length <= max ? s : s[..(max - 1)] + "…";

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
