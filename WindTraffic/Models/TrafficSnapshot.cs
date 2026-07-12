namespace WindTraffic.Models;

/// <summary>
/// Live in-memory snapshot emitted every ~1s from the capture service.
/// </summary>
public sealed class TrafficSnapshot
{
    public DateTime Timestamp { get; init; } = DateTime.UtcNow;

    /// <summary>Bytes downloaded in the last interval (typically 1s).</summary>
    public long BytesDownPerSecond { get; init; }

    /// <summary>Bytes uploaded in the last interval (typically 1s).</summary>
    public long BytesUpPerSecond { get; init; }

    public long TotalBytesDown { get; init; }
    public long TotalBytesUp { get; init; }

    public IReadOnlyList<NamedUsage> TopDomains { get; init; } = [];
    public IReadOnlyList<NamedUsage> TopProcesses { get; init; } = [];

    /// <summary>All processes sorted by usage (for pagination).</summary>
    public IReadOnlyList<NamedUsage> AllProcesses { get; init; } = [];

    /// <summary>Rolling last-60-second samples (oldest → newest) for the latency chart.</summary>
    public IReadOnlyList<SpeedSample> SpeedHistory { get; init; } = [];

    public string? TopDomainName => TopDomains.Count > 0 ? TopDomains[0].Name : null;
    public string? TopProcessName => TopProcesses.Count > 0 ? TopProcesses[0].Name : null;
}

public sealed class NamedUsage
{
    public required string Name { get; init; }
    public long BytesDown { get; init; }
    public long BytesUp { get; init; }
    public long TotalBytes => BytesDown + BytesUp;
}

/// <summary>One-second speed sample for the rolling chart.</summary>
public sealed class SpeedSample
{
    public DateTime Timestamp { get; init; }
    public long BytesDown { get; init; }
    public long BytesUp { get; init; }
}

/// <summary>
/// Incremental sample written to SQLite each tick.
/// </summary>
public sealed class TrafficSample
{
    public DateTime Timestamp { get; init; }
    public required string Domain { get; init; }
    public required string ProcessName { get; init; }
    public long BytesUp { get; init; }
    public long BytesDown { get; init; }
}
