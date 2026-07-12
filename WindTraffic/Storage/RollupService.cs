using Microsoft.Data.Sqlite;

namespace WindTraffic.Storage;

/// <summary>
/// Periodically compacts raw traffic samples into hourly (and daily) rollups.
/// </summary>
public sealed class RollupService : IDisposable
{
    private readonly TrafficDbContext _db;
    private readonly System.Threading.Timer _timer;
    private int _running;

    public RollupService(TrafficDbContext db, TimeSpan? interval = null)
    {
        _db = db;
        _timer = new System.Threading.Timer(_ => SafeRun(), null,
            TimeSpan.FromMinutes(5),
            interval ?? TimeSpan.FromHours(1));
    }

    public void RunNow() => SafeRun();

    private void SafeRun()
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        try
        {
            CompactToHourly();
            CompactToDaily();
        }
        catch
        {
            // background job must not crash the process
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
        }
    }

    private void CompactToHourly()
    {
        // Roll samples older than 2 hours into hourly buckets (keep recent raw for live history)
        var cutoff = DateTime.UtcNow.AddHours(-2).ToString("o");

        lock (_db.WriteLock)
        {
            using var conn = _db.OpenConnection();
            using var tx = conn.BeginTransaction();

            using (var insert = conn.CreateCommand())
            {
                insert.Transaction = tx;
                insert.CommandText = """
                    INSERT INTO traffic_hourly (bucket_start, domain, process_name, bytes_up, bytes_down)
                    SELECT
                        strftime('%Y-%m-%dT%H:00:00.0000000Z', ts) AS bucket_start,
                        domain,
                        process_name,
                        SUM(bytes_up),
                        SUM(bytes_down)
                    FROM traffic_samples
                    WHERE ts < $cutoff
                    GROUP BY bucket_start, domain, process_name
                    ON CONFLICT(bucket_start, domain, process_name) DO UPDATE SET
                        bytes_up = bytes_up + excluded.bytes_up,
                        bytes_down = bytes_down + excluded.bytes_down;
                    """;
                insert.Parameters.AddWithValue("$cutoff", cutoff);
                insert.ExecuteNonQuery();
            }

            using (var delete = conn.CreateCommand())
            {
                delete.Transaction = tx;
                delete.CommandText = "DELETE FROM traffic_samples WHERE ts < $cutoff;";
                delete.Parameters.AddWithValue("$cutoff", cutoff);
                delete.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    private void CompactToDaily()
    {
        // Roll hourly rows older than 14 days into daily buckets
        var cutoff = DateTime.UtcNow.AddDays(-14).ToString("o");

        lock (_db.WriteLock)
        {
            using var conn = _db.OpenConnection();
            using var tx = conn.BeginTransaction();

            using (var insert = conn.CreateCommand())
            {
                insert.Transaction = tx;
                insert.CommandText = """
                    INSERT INTO traffic_daily (bucket_start, domain, process_name, bytes_up, bytes_down)
                    SELECT
                        strftime('%Y-%m-%dT00:00:00.0000000Z', bucket_start) AS bucket_start,
                        domain,
                        process_name,
                        SUM(bytes_up),
                        SUM(bytes_down)
                    FROM traffic_hourly
                    WHERE bucket_start < $cutoff
                    GROUP BY 1, domain, process_name
                    ON CONFLICT(bucket_start, domain, process_name) DO UPDATE SET
                        bytes_up = bytes_up + excluded.bytes_up,
                        bytes_down = bytes_down + excluded.bytes_down;
                    """;
                insert.Parameters.AddWithValue("$cutoff", cutoff);
                insert.ExecuteNonQuery();
            }

            using (var delete = conn.CreateCommand())
            {
                delete.Transaction = tx;
                delete.CommandText = "DELETE FROM traffic_hourly WHERE bucket_start < $cutoff;";
                delete.Parameters.AddWithValue("$cutoff", cutoff);
                delete.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public void Dispose() => _timer.Dispose();
}
