using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using WindTraffic.Services;

namespace WindTraffic.Capture;

/// <summary>
/// Async reverse-DNS (PTR) cache. Never blocks the packet capture path.
/// Positive and negative results are cached with TTL.
/// </summary>
public sealed class ReverseDnsCache
{
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _inFlight = new(StringComparer.OrdinalIgnoreCase);

    private static readonly TimeSpan PositiveTtl = TimeSpan.FromHours(6);
    private static readonly TimeSpan NegativeTtl = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Returns a cached hostname if available; otherwise queues a lookup and returns null.
    /// </summary>
    public string? TryResolve(IPAddress ip)
    {
        if (ip == null) return null;
        if (IPAddress.IsLoopback(ip)) return "localhost";

        string key = ip.ToString();

        if (_cache.TryGetValue(key, out var entry))
        {
            if (entry.ExpiresUtc > DateTime.UtcNow)
                return entry.Host; // may be null for negative cache
            _cache.TryRemove(key, out _);
        }

        // Fire-and-forget background PTR lookup
        if (_inFlight.TryAdd(key, 0))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    string? host = await LookupAsync(ip).ConfigureAwait(false);
                    _cache[key] = new CacheEntry
                    {
                        Host = host,
                        ExpiresUtc = DateTime.UtcNow + (host != null ? PositiveTtl : NegativeTtl),
                    };
                    if (host != null)
                        AppLog.Info($"PTR {key} → {host}");
                }
                catch
                {
                    _cache[key] = new CacheEntry
                    {
                        Host = null,
                        ExpiresUtc = DateTime.UtcNow + NegativeTtl,
                    };
                }
                finally
                {
                    _inFlight.TryRemove(key, out _);
                }
            });
        }

        return null;
    }

    /// <summary>Synchronous cache peek only — no lookup.</summary>
    public string? Peek(IPAddress ip)
    {
        string key = ip.ToString();
        if (_cache.TryGetValue(key, out var entry) && entry.ExpiresUtc > DateTime.UtcNow)
            return entry.Host;
        return null;
    }

    private static async Task<string?> LookupAsync(IPAddress ip)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var entry = await Dns.GetHostEntryAsync(ip.ToString(), cts.Token).ConfigureAwait(false);
            var name = entry.HostName;
            if (string.IsNullOrWhiteSpace(name))
                return null;

            name = name.Trim().TrimEnd('.').ToLowerInvariant();

            // Reject if PTR just echoes the IP
            if (string.Equals(name, ip.ToString(), StringComparison.OrdinalIgnoreCase))
                return null;

            // Reject pure IP-like results
            if (IPAddress.TryParse(name, out _))
                return null;

            return name;
        }
        catch (SocketException)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    private sealed class CacheEntry
    {
        public string? Host;
        public DateTime ExpiresUtc;
    }
}
