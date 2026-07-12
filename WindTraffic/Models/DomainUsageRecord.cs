namespace WindTraffic.Models;

public sealed class DomainUsageRecord
{
    public required string Domain { get; init; }
    public long BytesUp { get; init; }
    public long BytesDown { get; init; }
    public long TotalBytes => BytesUp + BytesDown;
}

public sealed class ProcessUsageRecord
{
    public required string ProcessName { get; init; }
    public long BytesUp { get; init; }
    public long BytesDown { get; init; }
    public long TotalBytes => BytesUp + BytesDown;
}

public sealed class TimeBucketUsage
{
    public DateTime BucketStart { get; init; }
    public long BytesUp { get; init; }
    public long BytesDown { get; init; }
    public long TotalBytes => BytesUp + BytesDown;
}
