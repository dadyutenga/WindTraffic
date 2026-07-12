using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Windows.Threading;

namespace WindTraffic.Services;

public enum LogLevel
{
    Info,
    Warn,
    Error,
    Success,
}

public sealed class LogEntry
{
    public DateTime Time { get; init; } = DateTime.Now;
    public LogLevel Level { get; init; }
    public string Message { get; init; } = "";
    public string TimeDisplay => Time.ToString("HH:mm:ss");
    public string LevelDisplay => Level.ToString().ToUpperInvariant();

    public System.Windows.Media.Brush LevelBrush => Level switch
    {
        LogLevel.Error => new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xEF, 0x44, 0x44)),
        LogLevel.Warn => new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF5, 0x9E, 0x0B)),
        LogLevel.Success => new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x22, 0xC5, 0x5E)),
        _ => new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x38, 0xBD, 0xF8)),
    };
}

/// <summary>In-memory ring buffer of app events for the Logs view.</summary>
public static class AppLog
{
    private static readonly object Gate = new();
    private const int MaxEntries = 500;

    public static ObservableCollection<LogEntry> Entries { get; } = new();

    public static event EventHandler? Changed;

    public static void Info(string message) => Add(LogLevel.Info, message);
    public static void Warn(string message) => Add(LogLevel.Warn, message);
    public static void Error(string message) => Add(LogLevel.Error, message);
    public static void Success(string message) => Add(LogLevel.Success, message);

    public static void Add(LogLevel level, string message)
    {
        var entry = new LogEntry { Level = level, Message = message };
        void Append()
        {
            lock (Gate)
            {
                Entries.Insert(0, entry);
                while (Entries.Count > MaxEntries)
                    Entries.RemoveAt(Entries.Count - 1);
            }
            Changed?.Invoke(null, EventArgs.Empty);
        }

        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp != null && !disp.CheckAccess())
            disp.BeginInvoke(DispatcherPriority.Background, Append);
        else
            Append();
    }

    public static void Clear()
    {
        lock (Gate) Entries.Clear();
        Changed?.Invoke(null, EventArgs.Empty);
    }
}
