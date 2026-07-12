namespace WindTraffic.Storage;

/// <summary>
/// Deletes old raw samples and optionally old rollups per configured retention.
/// Default: raw samples 30 days (after rollups), daily rollups kept indefinitely.
/// </summary>
public sealed class RetentionPolicy : IDisposable
{
    private readonly TrafficDbContext _db;
    private readonly System.Threading.Timer _timer;
    private int _running;

    public int RawSampleRetentionDays { get; set; } = 30;
    public int? DailyRollupRetentionDays { get; set; } // null = keep forever

    public RetentionPolicy(TrafficDbContext db)
    {
        _db = db;
        _timer = new System.Threading.Timer(_ => SafeRun(), null,
            TimeSpan.FromMinutes(15),
            TimeSpan.FromHours(12));
    }

    public void RunNow() => SafeRun();

    private void SafeRun()
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        try
        {
            Apply();
        }
        catch { /* never crash */ }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
        }
    }

    private void Apply()
    {
        // Raw samples older than retention (safety net if rollup missed them)
        var rawCutoff = DateTime.UtcNow.AddDays(-RawSampleRetentionDays).ToString("o");

        lock (_db.WriteLock)
        {
            using var conn = _db.OpenConnection();

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "DELETE FROM traffic_samples WHERE ts < $c;";
                cmd.Parameters.AddWithValue("$c", rawCutoff);
                cmd.ExecuteNonQuery();
            }

            // Hourly older than retention as well
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "DELETE FROM traffic_hourly WHERE bucket_start < $c;";
                cmd.Parameters.AddWithValue("$c", rawCutoff);
                cmd.ExecuteNonQuery();
            }

            if (DailyRollupRetentionDays is int days)
            {
                var dailyCutoff = DateTime.UtcNow.AddDays(-days).ToString("o");
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "DELETE FROM traffic_daily WHERE bucket_start < $c;";
                cmd.Parameters.AddWithValue("$c", dailyCutoff);
                cmd.ExecuteNonQuery();
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA optimize;";
                cmd.ExecuteNonQuery();
            }
        }
    }

    public void Dispose() => _timer.Dispose();
}
