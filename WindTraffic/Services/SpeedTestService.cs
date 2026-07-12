using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using WindTraffic.Models;

namespace WindTraffic.Services;

/// <summary>
/// HTTP-based download/upload/ping/jitter measurement (Cloudflare speed endpoints).
/// Transfers run off the UI thread; progress is throttled (~200ms).
/// </summary>
public sealed class SpeedTestService : IDisposable
{
    public const string DefaultServerLabel = "speed.cloudflare.com";

    private const string PingUrl = "https://speed.cloudflare.com/__down?bytes=0";
    private const string DownloadUrlTemplate = "https://speed.cloudflare.com/__down?bytes={0}";
    private const string UploadUrl = "https://speed.cloudflare.com/__up";

    private const int DownloadBytes = 25_000_000; // 25 MB
    private const int UploadBytes = 10_000_000;   // 10 MB
    private const int PingSamples = 8;
    private const int ProgressThrottleMs = 200;
    private static readonly TimeSpan OverallTimeout = TimeSpan.FromMinutes(2);

    private CancellationTokenSource? _cts;
    private int _running;
    private int _userCancelled;

    public bool IsRunning => Volatile.Read(ref _running) == 1;

    /// <summary>Throttled progress updates (may fire on a thread-pool thread).</summary>
    public event EventHandler<SpeedTestProgress>? ProgressChanged;

    public async Task<SpeedTestResult> RunAsync(CancellationToken externalCt = default)
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            throw new InvalidOperationException("A speed test is already running.");

        Interlocked.Exchange(ref _userCancelled, 0);
        _cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
        _cts.CancelAfter(OverallTimeout);
        var ct = _cts.Token;

        string server = DefaultServerLabel;
        string? iface = TryGetActiveInterfaceName();
        double pingMs = 0, jitterMs = 0, downMbps = 0, upMbps = 0;

        try
        {
            using var handler = new SocketsHttpHandler
            {
                // Fresh connection path — avoid measuring a warm keep-alive from prior app traffic
                PooledConnectionLifetime = TimeSpan.Zero,
                MaxConnectionsPerServer = 4,
                AllowAutoRedirect = true,
                AutomaticDecompression = DecompressionMethods.None,
            };
            using var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(45),
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("WindTraffic/1.0 (BIG LITE CODE)");
            client.DefaultRequestHeaders.ConnectionClose = true;

            // --- Connectivity preflight ---
            Report(new SpeedTestProgress
            {
                Phase = SpeedTestPhase.TestingPing,
                StatusMessage = "Checking connectivity…",
                Server = server,
            });

            if (!await HasConnectivityAsync(client, ct).ConfigureAwait(false))
            {
                Report(new SpeedTestProgress
                {
                    Phase = SpeedTestPhase.Failed,
                    StatusMessage = "No internet connection.",
                    Server = server,
                });
                return Fail(server, iface, "No internet connection.");
            }

            // --- Ping / jitter ---
            Report(new SpeedTestProgress
            {
                Phase = SpeedTestPhase.TestingPing,
                StatusMessage = "Measuring ping…",
                Server = server,
            });

            (pingMs, jitterMs) = await MeasurePingAsync(client, ct).ConfigureAwait(false);
            Report(new SpeedTestProgress
            {
                Phase = SpeedTestPhase.TestingPing,
                PingMs = pingMs,
                JitterMs = jitterMs,
                StatusMessage = $"Ping {pingMs:0.0} ms · jitter {jitterMs:0.0} ms",
                Server = server,
            });

            ct.ThrowIfCancellationRequested();

            // --- Download ---
            Report(new SpeedTestProgress
            {
                Phase = SpeedTestPhase.TestingDownload,
                PingMs = pingMs,
                JitterMs = jitterMs,
                StatusMessage = "Testing download…",
                Server = server,
            });

            downMbps = await MeasureDownloadAsync(client, mbps =>
            {
                Report(new SpeedTestProgress
                {
                    Phase = SpeedTestPhase.TestingDownload,
                    CurrentMbps = mbps,
                    DownloadMbps = mbps,
                    PingMs = pingMs,
                    JitterMs = jitterMs,
                    StatusMessage = $"Download {mbps:0.00} Mbps",
                    Server = server,
                });
            }, ct).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();

            // --- Upload ---
            Report(new SpeedTestProgress
            {
                Phase = SpeedTestPhase.TestingUpload,
                DownloadMbps = downMbps,
                PingMs = pingMs,
                JitterMs = jitterMs,
                StatusMessage = "Testing upload…",
                Server = server,
            });

            upMbps = await MeasureUploadAsync(client, mbps =>
            {
                Report(new SpeedTestProgress
                {
                    Phase = SpeedTestPhase.TestingUpload,
                    CurrentMbps = mbps,
                    DownloadMbps = downMbps,
                    UploadMbps = mbps,
                    PingMs = pingMs,
                    JitterMs = jitterMs,
                    StatusMessage = $"Upload {mbps:0.00} Mbps",
                    Server = server,
                });
            }, ct).ConfigureAwait(false);

            var result = new SpeedTestResult
            {
                Timestamp = DateTime.UtcNow,
                DownloadMbps = downMbps,
                UploadMbps = upMbps,
                PingMs = pingMs,
                JitterMs = jitterMs,
                Server = server,
                NetworkInterface = iface,
                Status = "completed",
            };

            Report(new SpeedTestProgress
            {
                Phase = SpeedTestPhase.Complete,
                DownloadMbps = downMbps,
                UploadMbps = upMbps,
                PingMs = pingMs,
                JitterMs = jitterMs,
                CurrentMbps = 0,
                StatusMessage = "Test complete",
                Server = server,
            });

            return result;
        }
        catch (OperationCanceledException)
        {
            bool userCancel = Volatile.Read(ref _userCancelled) == 1
                              || externalCt.IsCancellationRequested;
            if (userCancel)
            {
                Report(new SpeedTestProgress
                {
                    Phase = SpeedTestPhase.Cancelled,
                    DownloadMbps = downMbps,
                    UploadMbps = upMbps,
                    PingMs = pingMs,
                    JitterMs = jitterMs,
                    StatusMessage = "Test cancelled",
                    Server = server,
                });
                return new SpeedTestResult
                {
                    Timestamp = DateTime.UtcNow,
                    DownloadMbps = downMbps,
                    UploadMbps = upMbps,
                    PingMs = pingMs,
                    JitterMs = jitterMs,
                    Server = server,
                    NetworkInterface = iface,
                    Status = "cancelled",
                    ErrorMessage = "Cancelled by user",
                };
            }

            // Timeout or network drop mid-test → incomplete / failed, do not treat as success
            Report(new SpeedTestProgress
            {
                Phase = SpeedTestPhase.Failed,
                DownloadMbps = downMbps,
                UploadMbps = upMbps,
                PingMs = pingMs,
                JitterMs = jitterMs,
                StatusMessage = "Test interrupted or timed out",
                Server = server,
            });
            return Fail(server, iface, "Test interrupted or timed out.", downMbps, upMbps, pingMs, jitterMs);
        }
        catch (Exception ex)
        {
            Report(new SpeedTestProgress
            {
                Phase = SpeedTestPhase.Failed,
                DownloadMbps = downMbps,
                UploadMbps = upMbps,
                PingMs = pingMs,
                JitterMs = jitterMs,
                StatusMessage = ex.Message,
                Server = server,
            });
            return Fail(server, iface, ex.Message, downMbps, upMbps, pingMs, jitterMs);
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
            _cts?.Dispose();
            _cts = null;
        }
    }

    public void Cancel()
    {
        Interlocked.Exchange(ref _userCancelled, 1);
        try { _cts?.Cancel(); } catch { /* ignore */ }
    }

    public void Dispose() => Cancel();

    private void Report(SpeedTestProgress progress)
        => ProgressChanged?.Invoke(this, progress);

    private static SpeedTestResult Fail(
        string server, string? iface, string message,
        double down = 0, double up = 0, double ping = 0, double jitter = 0)
        => new()
        {
            Timestamp = DateTime.UtcNow,
            DownloadMbps = down,
            UploadMbps = up,
            PingMs = ping,
            JitterMs = jitter,
            Server = server,
            NetworkInterface = iface,
            Status = "failed",
            ErrorMessage = message,
        };

    private static async Task<bool> HasConnectivityAsync(HttpClient client, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, PingUrl);
            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            return true; // any response (even non-success) means the network path works
        }
        catch
        {
            try
            {
                using var resp = await client.GetAsync("https://www.cloudflare.com/cdn-cgi/trace", ct)
                    .ConfigureAwait(false);
                return resp.IsSuccessStatusCode;
            }
            catch
            {
                return false;
            }
        }
    }

    private static async Task<(double AvgMs, double JitterMs)> MeasurePingAsync(
        HttpClient client, CancellationToken ct)
    {
        var samples = new List<double>(PingSamples);
        // Warmup (discard)
        try
        {
            using var warm = new HttpRequestMessage(HttpMethod.Head, PingUrl);
            await client.SendAsync(warm, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch { /* ignore warmup failure */ }

        for (int i = 0; i < PingSamples; i++)
        {
            ct.ThrowIfCancellationRequested();
            var sw = Stopwatch.StartNew();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Head, PingUrl);
                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);
                sw.Stop();
                samples.Add(sw.Elapsed.TotalMilliseconds);
            }
            catch
            {
                sw.Stop();
                // network blip mid-ping: skip sample
            }
            if (i + 1 < PingSamples)
                await Task.Delay(40, ct).ConfigureAwait(false);
        }

        if (samples.Count == 0)
            throw new InvalidOperationException("Could not measure latency — network may be down.");

        double avg = samples.Average();
        double variance = samples.Sum(x => (x - avg) * (x - avg)) / samples.Count;
        double jitter = Math.Sqrt(variance);
        return (avg, jitter);
    }

    private static async Task<double> MeasureDownloadAsync(
        HttpClient client, Action<double> onMbps, CancellationToken ct)
    {
        string url = string.Format(DownloadUrlTemplate, DownloadBytes);
        using var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[64 * 1024];
        long total = 0;
        var sw = Stopwatch.StartNew();
        var window = new SlidingWindow();
        long lastReport = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (read <= 0) break;

            total += read;
            long nowTicks = sw.ElapsedTicks;
            window.Add(total, nowTicks);

            long elapsedMs = sw.ElapsedMilliseconds;
            if (elapsedMs - lastReport >= ProgressThrottleMs)
            {
                lastReport = elapsedMs;
                double mbps = window.Mbps(nowTicks);
                if (mbps <= 0 && elapsedMs > 0)
                    mbps = BytesToMbps(total, elapsedMs / 1000.0);
                onMbps(mbps);
            }

            // Cap runtime so a throttled pipe doesn't hang forever
            if (sw.Elapsed > TimeSpan.FromSeconds(30))
                break;
        }

        sw.Stop();
        double final = window.Mbps(sw.ElapsedTicks);
        if (final <= 0 && sw.Elapsed.TotalSeconds > 0)
            final = BytesToMbps(total, sw.Elapsed.TotalSeconds);
        onMbps(final);
        return final;
    }

    private static async Task<double> MeasureUploadAsync(
        HttpClient client, Action<double> onMbps, CancellationToken ct)
    {
        // Stream a generated payload so we don't allocate the full body up front
        var content = new ProgressStreamContent(UploadBytes, onMbps, ct);
        using var resp = await client.PostAsync(UploadUrl, content, ct).ConfigureAwait(false);
        // Cloudflare may return 200 or 400 with body discarded — either is fine if bytes left the host
        _ = resp.StatusCode;

        double final = content.FinalMbps;
        if (final <= 0 && content.ElapsedSeconds > 0)
            final = BytesToMbps(content.BytesSent, content.ElapsedSeconds);
        onMbps(final);
        return final;
    }

    private static double BytesToMbps(long bytes, double seconds)
    {
        if (seconds <= 0) return 0;
        return (bytes * 8.0) / (seconds * 1_000_000.0);
    }

    private static string? TryGetActiveInterfaceName()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback
                    or NetworkInterfaceType.Tunnel) continue;
                var props = ni.GetIPProperties();
                bool hasGateway = props.GatewayAddresses.Any(g =>
                    g.Address != null
                    && !IPAddress.IsLoopback(g.Address)
                    && g.Address.AddressFamily == AddressFamily.InterNetwork);
                if (hasGateway)
                    return ni.Name;
            }
        }
        catch { /* best effort */ }
        return null;
    }

    /// <summary>Sliding ~1s window of (bytes, ticks) for live Mbps without ramp-up bias.</summary>
    private sealed class SlidingWindow
    {
        private readonly Queue<(long Bytes, long Ticks)> _q = new();
        private static readonly long WindowTicks = Stopwatch.Frequency; // ~1s

        public void Add(long totalBytes, long ticks)
        {
            _q.Enqueue((totalBytes, ticks));
            while (_q.Count > 1 && ticks - _q.Peek().Ticks > WindowTicks)
                _q.Dequeue();
        }

        public double Mbps(long nowTicks)
        {
            if (_q.Count < 2) return 0;
            var first = _q.Peek();
            var last = _q.Last();
            long dBytes = last.Bytes - first.Bytes;
            double seconds = (last.Ticks - first.Ticks) / (double)Stopwatch.Frequency;
            if (seconds <= 0.05) return 0;
            return BytesToMbps(dBytes, seconds);
        }
    }

    /// <summary>HttpContent that generates zeros and reports sliding-window upload Mbps.</summary>
    private sealed class ProgressStreamContent : HttpContent
    {
        private readonly int _totalBytes;
        private readonly Action<double> _onMbps;
        private readonly CancellationToken _ct;
        private readonly SlidingWindow _window = new();
        private readonly Stopwatch _sw = new();

        public long BytesSent { get; private set; }
        public double ElapsedSeconds => _sw.Elapsed.TotalSeconds;
        public double FinalMbps { get; private set; }

        public ProgressStreamContent(int totalBytes, Action<double> onMbps, CancellationToken ct)
        {
            _totalBytes = totalBytes;
            _onMbps = onMbps;
            _ct = ct;
            Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            Headers.ContentLength = totalBytes;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var buffer = new byte[64 * 1024];
            int remaining = _totalBytes;
            long lastReport = 0;
            _sw.Restart();

            while (remaining > 0)
            {
                _ct.ThrowIfCancellationRequested();
                int chunk = Math.Min(buffer.Length, remaining);
                await stream.WriteAsync(buffer.AsMemory(0, chunk), _ct).ConfigureAwait(false);
                remaining -= chunk;
                BytesSent += chunk;

                long ticks = _sw.ElapsedTicks;
                _window.Add(BytesSent, ticks);

                long elapsedMs = _sw.ElapsedMilliseconds;
                if (elapsedMs - lastReport >= ProgressThrottleMs)
                {
                    lastReport = elapsedMs;
                    double mbps = _window.Mbps(ticks);
                    if (mbps <= 0 && elapsedMs > 0)
                        mbps = BytesToMbps(BytesSent, elapsedMs / 1000.0);
                    _onMbps(mbps);
                }
            }

            await stream.FlushAsync(_ct).ConfigureAwait(false);
            _sw.Stop();
            FinalMbps = _window.Mbps(_sw.ElapsedTicks);
            if (FinalMbps <= 0 && _sw.Elapsed.TotalSeconds > 0)
                FinalMbps = BytesToMbps(BytesSent, _sw.Elapsed.TotalSeconds);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _totalBytes;
            return true;
        }
    }
}
