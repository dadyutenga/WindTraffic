using System.IO;
using Microsoft.Data.Sqlite;
using WindTraffic.Models;

namespace WindTraffic.Storage;

/// <summary>
/// SQLite access layer for traffic samples and rollups.
/// </summary>
public sealed class TrafficDbContext : IDisposable
{
    private readonly string _connectionString;
    private readonly object _writeLock = new();

    public TrafficDbContext(string? dbPath = null)
    {
        dbPath ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WindTraffic",
            "traffic.db");

        var dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
        }.ToString();

        Initialize();
    }

    public string DatabasePath
    {
        get
        {
            var b = new SqliteConnectionStringBuilder(_connectionString);
            return b.DataSource;
        }
    }

    private void Initialize()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=NORMAL;

            CREATE TABLE IF NOT EXISTS traffic_samples (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                ts TEXT NOT NULL,
                domain TEXT NOT NULL,
                process_name TEXT NOT NULL,
                bytes_up INTEGER NOT NULL DEFAULT 0,
                bytes_down INTEGER NOT NULL DEFAULT 0
            );

            CREATE INDEX IF NOT EXISTS idx_samples_ts ON traffic_samples(ts);
            CREATE INDEX IF NOT EXISTS idx_samples_domain ON traffic_samples(domain);
            CREATE INDEX IF NOT EXISTS idx_samples_process ON traffic_samples(process_name);

            CREATE TABLE IF NOT EXISTS traffic_hourly (
                bucket_start TEXT NOT NULL,
                domain TEXT NOT NULL,
                process_name TEXT NOT NULL,
                bytes_up INTEGER NOT NULL DEFAULT 0,
                bytes_down INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (bucket_start, domain, process_name)
            );

            CREATE TABLE IF NOT EXISTS traffic_daily (
                bucket_start TEXT NOT NULL,
                domain TEXT NOT NULL,
                process_name TEXT NOT NULL,
                bytes_up INTEGER NOT NULL DEFAULT 0,
                bytes_down INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (bucket_start, domain, process_name)
            );

            CREATE TABLE IF NOT EXISTS app_settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS speed_test_results (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                ts TEXT NOT NULL,
                download_mbps REAL NOT NULL DEFAULT 0,
                upload_mbps REAL NOT NULL DEFAULT 0,
                ping_ms REAL NOT NULL DEFAULT 0,
                jitter_ms REAL NOT NULL DEFAULT 0,
                server TEXT NOT NULL DEFAULT '',
                network_interface TEXT,
                status TEXT NOT NULL DEFAULT 'completed',
                error_message TEXT
            );

            CREATE INDEX IF NOT EXISTS idx_speed_test_ts ON speed_test_results(ts);
            """;
        cmd.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    public void InsertSamples(IReadOnlyList<TrafficSample> samples)
    {
        if (samples.Count == 0) return;

        lock (_writeLock)
        {
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO traffic_samples (ts, domain, process_name, bytes_up, bytes_down)
                VALUES ($ts, $domain, $process, $up, $down);
                """;

            var pTs = cmd.Parameters.Add("$ts", SqliteType.Text);
            var pDomain = cmd.Parameters.Add("$domain", SqliteType.Text);
            var pProcess = cmd.Parameters.Add("$process", SqliteType.Text);
            var pUp = cmd.Parameters.Add("$up", SqliteType.Integer);
            var pDown = cmd.Parameters.Add("$down", SqliteType.Integer);

            foreach (var s in samples)
            {
                pTs.Value = s.Timestamp.ToUniversalTime().ToString("o");
                pDomain.Value = s.Domain;
                pProcess.Value = s.ProcessName;
                pUp.Value = s.BytesUp;
                pDown.Value = s.BytesDown;
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public IReadOnlyList<DomainUsageRecord> GetTopDomains(DateTime fromUtc, DateTime toUtc, int topN = 20)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT domain, SUM(bytes_up) AS up, SUM(bytes_down) AS down
            FROM (
                SELECT domain, bytes_up, bytes_down FROM traffic_samples
                WHERE ts >= $from AND ts < $to
                UNION ALL
                SELECT domain, bytes_up, bytes_down FROM traffic_hourly
                WHERE bucket_start >= $from AND bucket_start < $to
                UNION ALL
                SELECT domain, bytes_up, bytes_down FROM traffic_daily
                WHERE bucket_start >= $from AND bucket_start < $to
            )
            GROUP BY domain
            ORDER BY (up + down) DESC
            LIMIT $n;
            """;
        cmd.Parameters.AddWithValue("$from", fromUtc.ToUniversalTime().ToString("o"));
        cmd.Parameters.AddWithValue("$to", toUtc.ToUniversalTime().ToString("o"));
        cmd.Parameters.AddWithValue("$n", topN);

        var list = new List<DomainUsageRecord>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new DomainUsageRecord
            {
                Domain = r.GetString(0),
                BytesUp = r.GetInt64(1),
                BytesDown = r.GetInt64(2),
            });
        }
        return list;
    }

    public IReadOnlyList<ProcessUsageRecord> GetTopProcesses(DateTime fromUtc, DateTime toUtc, int topN = 20)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT process_name, SUM(bytes_up) AS up, SUM(bytes_down) AS down
            FROM (
                SELECT process_name, bytes_up, bytes_down FROM traffic_samples
                WHERE ts >= $from AND ts < $to
                UNION ALL
                SELECT process_name, bytes_up, bytes_down FROM traffic_hourly
                WHERE bucket_start >= $from AND bucket_start < $to
                UNION ALL
                SELECT process_name, bytes_up, bytes_down FROM traffic_daily
                WHERE bucket_start >= $from AND bucket_start < $to
            )
            GROUP BY process_name
            ORDER BY (up + down) DESC
            LIMIT $n;
            """;
        cmd.Parameters.AddWithValue("$from", fromUtc.ToUniversalTime().ToString("o"));
        cmd.Parameters.AddWithValue("$to", toUtc.ToUniversalTime().ToString("o"));
        cmd.Parameters.AddWithValue("$n", topN);

        var list = new List<ProcessUsageRecord>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new ProcessUsageRecord
            {
                ProcessName = r.GetString(0),
                BytesUp = r.GetInt64(1),
                BytesDown = r.GetInt64(2),
            });
        }
        return list;
    }

    public IReadOnlyList<TimeBucketUsage> GetUsageOverTime(DateTime fromUtc, DateTime toUtc, string granularity = "hour")
    {
        // granularity: hour | day
        string fmt = granularity == "day"
            ? "%Y-%m-%dT00:00:00.0000000Z"
            : "%Y-%m-%dT%H:00:00.0000000Z";

        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT bucket, SUM(up), SUM(down) FROM (
                SELECT strftime('{fmt}', ts) AS bucket, bytes_up AS up, bytes_down AS down
                FROM traffic_samples
                WHERE ts >= $from AND ts < $to
                UNION ALL
                SELECT strftime('{fmt}', bucket_start), bytes_up, bytes_down
                FROM traffic_hourly
                WHERE bucket_start >= $from AND bucket_start < $to
                UNION ALL
                SELECT strftime('{fmt}', bucket_start), bytes_up, bytes_down
                FROM traffic_daily
                WHERE bucket_start >= $from AND bucket_start < $to
            )
            GROUP BY bucket
            ORDER BY bucket;
            """;
        cmd.Parameters.AddWithValue("$from", fromUtc.ToUniversalTime().ToString("o"));
        cmd.Parameters.AddWithValue("$to", toUtc.ToUniversalTime().ToString("o"));

        var list = new List<TimeBucketUsage>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var bucketStr = r.GetString(0);
            if (!DateTime.TryParse(bucketStr, null,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var bucket))
            {
                // strftime may not produce full round-trip; parse loosely
                DateTime.TryParse(bucketStr, out bucket);
                bucket = DateTime.SpecifyKind(bucket, DateTimeKind.Utc);
            }

            list.Add(new TimeBucketUsage
            {
                BucketStart = bucket,
                BytesUp = r.GetInt64(1),
                BytesDown = r.GetInt64(2),
            });
        }
        return list;
    }

    public (long Up, long Down) GetTotals(DateTime fromUtc, DateTime toUtc)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT COALESCE(SUM(bytes_up),0), COALESCE(SUM(bytes_down),0)
            FROM (
                SELECT bytes_up, bytes_down FROM traffic_samples
                WHERE ts >= $from AND ts < $to
                UNION ALL
                SELECT bytes_up, bytes_down FROM traffic_hourly
                WHERE bucket_start >= $from AND bucket_start < $to
                UNION ALL
                SELECT bytes_up, bytes_down FROM traffic_daily
                WHERE bucket_start >= $from AND bucket_start < $to
            );
            """;
        cmd.Parameters.AddWithValue("$from", fromUtc.ToUniversalTime().ToString("o"));
        cmd.Parameters.AddWithValue("$to", toUtc.ToUniversalTime().ToString("o"));
        using var r = cmd.ExecuteReader();
        if (r.Read())
            return (r.GetInt64(0), r.GetInt64(1));
        return (0, 0);
    }

    public string? GetSetting(string key)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM app_settings WHERE key = $k;";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    public void SetSetting(string key, string value)
    {
        lock (_writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO app_settings (key, value) VALUES ($k, $v)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                """;
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value);
            cmd.ExecuteNonQuery();
        }
    }

    public void ClearAllTrafficData()
    {
        lock (_writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                DELETE FROM traffic_samples;
                DELETE FROM traffic_hourly;
                DELETE FROM traffic_daily;
                VACUUM;
                """;
            cmd.ExecuteNonQuery();
        }
    }

    public long CountSamples()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
              (SELECT COUNT(*) FROM traffic_samples) +
              (SELECT COUNT(*) FROM traffic_hourly) +
              (SELECT COUNT(*) FROM traffic_daily);
            """;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    // ---------- Speed test results ----------

    public long InsertSpeedTestResult(SpeedTestResult result)
    {
        lock (_writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO speed_test_results
                    (ts, download_mbps, upload_mbps, ping_ms, jitter_ms, server, network_interface, status, error_message)
                VALUES
                    ($ts, $down, $up, $ping, $jitter, $server, $iface, $status, $err);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$ts", result.Timestamp.ToUniversalTime().ToString("o"));
            cmd.Parameters.AddWithValue("$down", result.DownloadMbps);
            cmd.Parameters.AddWithValue("$up", result.UploadMbps);
            cmd.Parameters.AddWithValue("$ping", result.PingMs);
            cmd.Parameters.AddWithValue("$jitter", result.JitterMs);
            cmd.Parameters.AddWithValue("$server", result.Server ?? "");
            cmd.Parameters.AddWithValue("$iface", (object?)result.NetworkInterface ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$status", result.Status ?? "completed");
            cmd.Parameters.AddWithValue("$err", (object?)result.ErrorMessage ?? DBNull.Value);
            return Convert.ToInt64(cmd.ExecuteScalar());
        }
    }

    public IReadOnlyList<SpeedTestResult> GetSpeedTestResults(int limit = 100)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, ts, download_mbps, upload_mbps, ping_ms, jitter_ms,
                   server, network_interface, status, error_message
            FROM speed_test_results
            ORDER BY ts DESC
            LIMIT $n;
            """;
        cmd.Parameters.AddWithValue("$n", limit);

        var list = new List<SpeedTestResult>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(ReadSpeedTestRow(r));
        return list;
    }

    public SpeedTestResult? GetLatestSpeedTestResult()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, ts, download_mbps, upload_mbps, ping_ms, jitter_ms,
                   server, network_interface, status, error_message
            FROM speed_test_results
            WHERE status = 'completed'
            ORDER BY ts DESC
            LIMIT 1;
            """;
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadSpeedTestRow(r) : null;
    }

    public void DeleteSpeedTestResult(long id)
    {
        lock (_writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM speed_test_results WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void ClearSpeedTestResults()
    {
        lock (_writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM speed_test_results;";
            cmd.ExecuteNonQuery();
        }
    }

    private static SpeedTestResult ReadSpeedTestRow(SqliteDataReader r)
    {
        var tsStr = r.GetString(1);
        if (!DateTime.TryParse(tsStr, null,
                System.Globalization.DateTimeStyles.RoundtripKind, out var ts))
        {
            DateTime.TryParse(tsStr, out ts);
            ts = DateTime.SpecifyKind(ts, DateTimeKind.Utc);
        }

        return new SpeedTestResult
        {
            Id = r.GetInt64(0),
            Timestamp = ts,
            DownloadMbps = r.GetDouble(2),
            UploadMbps = r.GetDouble(3),
            PingMs = r.GetDouble(4),
            JitterMs = r.GetDouble(5),
            Server = r.IsDBNull(6) ? "" : r.GetString(6),
            NetworkInterface = r.IsDBNull(7) ? null : r.GetString(7),
            Status = r.IsDBNull(8) ? "completed" : r.GetString(8),
            ErrorMessage = r.IsDBNull(9) ? null : r.GetString(9),
        };
    }

    /// <summary>Used by RollupService — exposed for internal compaction.</summary>
    internal SqliteConnection OpenConnection() => Open();

    internal object WriteLock => _writeLock;

    public void Dispose()
    {
        // connections are short-lived per operation
    }
}
