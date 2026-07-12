namespace WindTraffic.Models;

/// <summary>
/// One completed (or failed) internet speed test run.
/// </summary>
public sealed class SpeedTestResult
{
    public long Id { get; init; }
    public DateTime Timestamp { get; init; } = DateTime.UtcNow;

    /// <summary>Download throughput in megabits per second.</summary>
    public double DownloadMbps { get; init; }

    /// <summary>Upload throughput in megabits per second.</summary>
    public double UploadMbps { get; init; }

    /// <summary>Average round-trip latency in milliseconds.</summary>
    public double PingMs { get; init; }

    /// <summary>Jitter (std-dev of ping samples) in milliseconds.</summary>
    public double JitterMs { get; init; }

    public string Server { get; init; } = "";
    public string? NetworkInterface { get; init; }

    /// <summary>completed | failed | cancelled</summary>
    public string Status { get; init; } = "completed";

    public string? ErrorMessage { get; init; }
}

public enum SpeedTestPhase
{
    Idle,
    TestingPing,
    TestingDownload,
    TestingUpload,
    Complete,
    Failed,
    Cancelled,
}

public sealed class SpeedTestProgress
{
    public SpeedTestPhase Phase { get; init; }
    public double CurrentMbps { get; init; }
    public double PingMs { get; init; }
    public double JitterMs { get; init; }
    public double DownloadMbps { get; init; }
    public double UploadMbps { get; init; }
    public string? StatusMessage { get; init; }
    public string? Server { get; init; }
}
