using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Channels;
using PacketDotNet;
using SharpPcap;
using SharpPcap.LibPcap;
using WindTraffic.Models;

namespace WindTraffic.Capture;

/// <summary>
/// Packet capture loop, SNI/domain attribution, process mapping, and live snapshots.
/// Capture callback only enqueues raw frames; a consumer task parses/aggregates.
/// Snapshots are emitted on a 1s timer.
/// </summary>
public sealed class NetworkCaptureService : IDisposable
{
    private const int PacketQueueCapacity = 8192;

    private readonly ProcessNetworkMapper _processMapper = new();
    private readonly ReverseDnsCache _reverseDns = new();
    private readonly ConcurrentDictionary<string, ConnectionInfo> _connections = new();
    private readonly ConcurrentDictionary<string, UsageCounter> _domainCounters = new();
    private readonly ConcurrentDictionary<string, UsageCounter> _processCounters = new();

    // Domain source quality (lower = better). Only upgrade, never downgrade.
    private const int SourceSni = 1;
    private const int SourceHttpHost = 2;
    private const int SourceReverseDns = 3;
    private const int SourceRawIp = 4;

    private readonly HashSet<IPAddress> _localAddresses = new();
    private ILiveDevice? _device;
    private System.Threading.Timer? _snapshotTimer;
    private System.Threading.Timer? _processMapTimer;
    private long _intervalDown;
    private long _intervalUp;
    private long _totalDown;
    private long _totalUp;
    private bool _running;
    private long _droppedPackets;

    private Channel<RawFrame>? _packetChannel;
    private CancellationTokenSource? _consumerCts;
    private Task? _consumerTask;

    private readonly object _historyLock = new();
    private readonly Queue<SpeedSample> _speedHistory = new();
    private const int SpeedHistorySeconds = 60;

    /// <summary>
    /// Fired every ~1 second with a live traffic snapshot (may be on a thread-pool thread).
    /// </summary>
    public event EventHandler<TrafficSnapshot>? SnapshotReady;

    /// <summary>
    /// Incremental per-(domain,process) samples for the last interval, for SQLite persistence.
    /// </summary>
    public event EventHandler<IReadOnlyList<TrafficSample>>? SamplesReady;

    public bool IsRunning => _running;
    public string? ActiveDeviceName { get; private set; }

    /// <summary>Packets dropped because the bounded processing queue was full.</summary>
    public long DroppedPackets => Interlocked.Read(ref _droppedPackets);

    public static IReadOnlyList<CaptureDeviceInfo> ListDevices()
    {
        var list = new List<CaptureDeviceInfo>();
        try
        {
            foreach (var d in CaptureDeviceList.Instance)
            {
                list.Add(new CaptureDeviceInfo(
                    d.Name ?? "",
                    d.Description ?? d.Name ?? "Unknown adapter"));
            }
        }
        catch
        {
            // Npcap missing or other failure
        }
        return list;
    }

    public static bool IsNpcapAvailable()
    {
        try
        {
            var devices = CaptureDeviceList.Instance;
            return devices.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    public void Start(string? deviceName = null)
    {
        if (_running) return;

        RefreshLocalAddresses();

        var devices = CaptureDeviceList.Instance;
        if (devices.Count == 0)
            throw new InvalidOperationException("No capture devices found. Is Npcap installed?");

        ILiveDevice device;
        if (!string.IsNullOrEmpty(deviceName))
        {
            device = devices.FirstOrDefault(d =>
                string.Equals(d.Name, deviceName, StringComparison.OrdinalIgnoreCase)
                || (d.Description?.Contains(deviceName, StringComparison.OrdinalIgnoreCase) ?? false))
                ?? devices[0];
        }
        else
        {
            // Prefer a non-loopback device with an IPv4 address
            device = devices.FirstOrDefault(d =>
            {
                if (d is not LibPcapLiveDevice lib) return false;
                return lib.Addresses.Any(a =>
                    a.Addr?.ipAddress != null
                    && a.Addr.ipAddress.AddressFamily == AddressFamily.InterNetwork
                    && !IPAddress.IsLoopback(a.Addr.ipAddress));
            }) ?? devices[0];
        }

        _device = device;
        ActiveDeviceName = device.Description ?? device.Name;

        _packetChannel = Channel.CreateBounded<RawFrame>(new BoundedChannelOptions(PacketQueueCapacity)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
        _consumerCts = new CancellationTokenSource();
        _consumerTask = Task.Factory.StartNew(
            () => ConsumePackets(_consumerCts.Token),
            _consumerCts.Token,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        device.OnPacketArrival += OnPacketArrival;
        device.Open(new DeviceConfiguration
        {
            Mode = DeviceModes.Promiscuous,
            ReadTimeout = 1000,
        });
        // Capture IP traffic only
        try { device.Filter = "ip or ip6"; } catch { /* filter optional */ }
        device.StartCapture();

        _processMapper.Refresh();
        _processMapTimer = new System.Threading.Timer(_ =>
        {
            try { _processMapper.Refresh(); } catch { /* never crash */ }
        }, null, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(750));

        _snapshotTimer = new System.Threading.Timer(_ => EmitSnapshot(), null,
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));

        _running = true;
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;

        _snapshotTimer?.Dispose();
        _snapshotTimer = null;
        _processMapTimer?.Dispose();
        _processMapTimer = null;

        if (_device != null)
        {
            try
            {
                _device.OnPacketArrival -= OnPacketArrival;
                _device.StopCapture();
                _device.Close();
            }
            catch { /* ignore shutdown races */ }
            _device = null;
        }

        try { _packetChannel?.Writer.TryComplete(); } catch { /* ignore */ }
        try { _consumerCts?.Cancel(); } catch { /* ignore */ }
        try { _consumerTask?.Wait(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }
        _consumerCts?.Dispose();
        _consumerCts = null;
        _consumerTask = null;
        _packetChannel = null;
    }

    public void Dispose() => Stop();

    private void RefreshLocalAddresses()
    {
        _localAddresses.Clear();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    _localAddresses.Add(ua.Address);
            }
        }
        catch { /* best effort */ }

        _localAddresses.Add(IPAddress.Loopback);
        _localAddresses.Add(IPAddress.IPv6Loopback);
    }

    /// <summary>
    /// Capture-thread callback: copy the frame into a pooled buffer and enqueue.
    /// No parsing, no process lookup, no dictionary work.
    /// </summary>
    private void OnPacketArrival(object sender, PacketCapture e)
    {
        try
        {
            var channel = _packetChannel;
            if (channel == null) return;

            var raw = e.GetPacket();
            int len = raw.Data.Length;
            if (len <= 0) return;

            byte[] rented = ArrayPool<byte>.Shared.Rent(len);
            Buffer.BlockCopy(raw.Data, 0, rented, 0, len);

            var frame = new RawFrame(raw.LinkLayerType, rented, len);
            if (!channel.Writer.TryWrite(frame))
            {
                ArrayPool<byte>.Shared.Return(rented);
                Interlocked.Increment(ref _droppedPackets);
            }
        }
        catch
        {
            // Malformed/partial packets must never crash the capture loop
        }
    }

    private void ConsumePackets(CancellationToken ct)
    {
        var channel = _packetChannel;
        if (channel == null) return;

        try
        {
            var reader = channel.Reader;
            while (!ct.IsCancellationRequested)
            {
                while (reader.TryRead(out var frame))
                {
                    try
                    {
                        // ArrayPool may rent larger than requested; PacketDotNet uses array.Length
                        byte[] parseData = frame.Data;
                        if (frame.Data.Length != frame.Length)
                        {
                            parseData = new byte[frame.Length];
                            Buffer.BlockCopy(frame.Data, 0, parseData, 0, frame.Length);
                        }
                        var packet = Packet.ParsePacket(frame.LinkLayer, parseData);
                        ProcessPacket(packet, frame.Length);
                    }
                    catch
                    {
                        // skip bad frames
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(frame.Data);
                    }
                }

                try
                {
                    // Wait for more work without busy-spinning
                    if (!reader.WaitToReadAsync(ct).AsTask().GetAwaiter().GetResult())
                        break;
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            // Drain remaining frames so pooled buffers are returned
            while (reader.TryRead(out var leftover))
            {
                ArrayPool<byte>.Shared.Return(leftover.Data);
            }
        }
        catch
        {
            // consumer must not tear down the process
        }
    }

    private void ProcessPacket(Packet packet, int wireLength)
    {
        var ip = packet.Extract<IPPacket>();
        if (ip == null) return;

        bool isV6 = ip is IPv6Packet;
        var src = ip.SourceAddress;
        var dst = ip.DestinationAddress;
        bool srcLocal = IsLocal(src);
        bool dstLocal = IsLocal(dst);

        // Direction: upload if we are source, download if we are destination
        bool isUpload;
        bool isDownload;
        if (srcLocal && !dstLocal)
        {
            isUpload = true;
            isDownload = false;
        }
        else if (dstLocal && !srcLocal)
        {
            isUpload = false;
            isDownload = true;
        }
        else if (srcLocal && dstLocal)
        {
            // Loopback / internal — count as download for visibility
            isUpload = false;
            isDownload = true;
        }
        else
        {
            // Neither endpoint looks local (promiscuous/foreign traffic) — skip
            return;
        }

        int localPort = 0;
        int remotePort = 0;
        bool isTcp = false;
        IPAddress remoteIp = srcLocal ? dst : src;
        IPAddress localIp = srcLocal ? src : dst;
        string connectionKey;

        var tcp = packet.Extract<TcpPacket>();
        var udp = packet.Extract<UdpPacket>();
        byte[]? payload = null;

        if (tcp != null)
        {
            isTcp = true;
            if (srcLocal)
            {
                localPort = tcp.SourcePort;
                remotePort = tcp.DestinationPort;
            }
            else
            {
                localPort = tcp.DestinationPort;
                remotePort = tcp.SourcePort;
            }

            // Normalized 5-tuple so upload + download share the same connection state
            connectionKey = BuildNormalizedKey(localIp, localPort, remoteIp, remotePort, "tcp");

            if (tcp.PayloadData is { Length: > 0 } p)
                payload = p;
        }
        else if (udp != null)
        {
            if (srcLocal)
            {
                localPort = udp.SourcePort;
                remotePort = udp.DestinationPort;
            }
            else
            {
                localPort = udp.DestinationPort;
                remotePort = udp.SourcePort;
            }

            connectionKey = BuildNormalizedKey(localIp, localPort, remoteIp, remotePort, "udp");
        }
        else
        {
            connectionKey = BuildNormalizedKey(localIp, 0, remoteIp, 0, "ip");
        }

        var conn = _connections.GetOrAdd(connectionKey, _ => new ConnectionInfo
        {
            RemoteIp = remoteIp.ToString(),
        });
        conn.RemoteIp ??= remoteIp.ToString();

        // --- Domain attribution priority ---
        // 1) SNI  2) HTTP Host  3) Reverse DNS  4) Raw IP
        if (payload != null && isUpload)
        {
            // 1. TLS ClientHello SNI (most accurate)
            if (conn.DomainSource > SourceSni)
            {
                var sni = SniExtractor.TryExtract(payload);
                if (!string.IsNullOrEmpty(sni))
                    conn.SetDomain(sni, SourceSni);
            }

            // 2. HTTP Host header (plain HTTP only)
            if (conn.DomainSource > SourceHttpHost)
            {
                var host = HttpHostExtractor.TryExtract(payload);
                if (!string.IsNullOrEmpty(host))
                    conn.SetDomain(host, SourceHttpHost);
            }
        }

        // 3. Reverse DNS PTR (async cache; never blocks)
        if (conn.DomainSource > SourceReverseDns)
        {
            var ptr = _reverseDns.TryResolve(remoteIp);
            if (!string.IsNullOrEmpty(ptr))
                conn.SetDomain(ptr, SourceReverseDns);
        }

        // 4. Raw IP last resort
        if (string.IsNullOrEmpty(conn.Domain))
            conn.SetDomain(remoteIp.ToString(), SourceRawIp);

        string domain = conn.Domain!;

        // Resolve from cached map only — never call GetExtendedTcpTable per packet
        string process = localPort > 0
            ? _processMapper.Resolve(localPort, isTcp, isV6)
            : "Unknown";
        conn.ProcessName = process;

        long bytes = wireLength;
        if (isUpload)
        {
            Interlocked.Add(ref _intervalUp, bytes);
            Interlocked.Add(ref _totalUp, bytes);
            AddUsage(_domainCounters, domain, up: bytes, down: 0);
            AddUsage(_processCounters, process, up: bytes, down: 0);
            conn.AddSample(domain, process, up: bytes, down: 0);
        }
        else if (isDownload)
        {
            Interlocked.Add(ref _intervalDown, bytes);
            Interlocked.Add(ref _totalDown, bytes);
            AddUsage(_domainCounters, domain, up: 0, down: bytes);
            AddUsage(_processCounters, process, up: 0, down: bytes);
            conn.AddSample(domain, process, up: 0, down: bytes);
        }

        // Bound connection cache
        if (_connections.Count > 50_000)
            PruneConnections();
    }

    /// <summary>
    /// Direction-independent connection key so SNI/Host learned on outbound
    /// also attributes inbound bytes on the same flow.
    /// </summary>
    private static string BuildNormalizedKey(
        IPAddress localIp, int localPort, IPAddress remoteIp, int remotePort, string proto)
        => $"{localIp}:{localPort}|{remoteIp}:{remotePort}|{proto}";

    private bool IsLocal(IPAddress addr)
    {
        if (_localAddresses.Contains(addr)) return true;
        if (IPAddress.IsLoopback(addr)) return true;
        // Link-local
        if (addr.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = addr.GetAddressBytes();
            if (bytes[0] == 169 && bytes[1] == 254) return true;
        }
        return false;
    }

    private static void AddUsage(ConcurrentDictionary<string, UsageCounter> map, string key, long up, long down)
    {
        var c = map.GetOrAdd(key, _ => new UsageCounter());
        if (up != 0) Interlocked.Add(ref c.BytesUp, up);
        if (down != 0) Interlocked.Add(ref c.BytesDown, down);
        if (up != 0) Interlocked.Add(ref c.IntervalUp, up);
        if (down != 0) Interlocked.Add(ref c.IntervalDown, down);
    }

    private void PruneConnections()
    {
        // Drop entries without a known domain first (least valuable)
        foreach (var kv in _connections)
        {
            if (kv.Value.Domain == null)
                _connections.TryRemove(kv.Key, out _);
            if (_connections.Count < 25_000) break;
        }
    }

    private void EmitSnapshot()
    {
        try
        {
            long down = Interlocked.Exchange(ref _intervalDown, 0);
            long up = Interlocked.Exchange(ref _intervalUp, 0);
            var now = DateTime.UtcNow;

            List<SpeedSample> historyCopy;
            lock (_historyLock)
            {
                _speedHistory.Enqueue(new SpeedSample
                {
                    Timestamp = now,
                    BytesDown = down,
                    BytesUp = up,
                });
                while (_speedHistory.Count > SpeedHistorySeconds)
                    _speedHistory.Dequeue();
                historyCopy = _speedHistory.ToList();
            }

            // Sorting / formatting work stays OFF the UI thread
            var allProcesses = SnapshotAll(_processCounters);
            var topDomains = SnapshotTop(_domainCounters, 20);
            var topProcesses = allProcesses.Take(20).ToList();

            var snapshot = new TrafficSnapshot
            {
                Timestamp = now,
                BytesDownPerSecond = down,
                BytesUpPerSecond = up,
                TotalBytesDown = Interlocked.Read(ref _totalDown),
                TotalBytesUp = Interlocked.Read(ref _totalUp),
                TopDomains = topDomains,
                TopProcesses = topProcesses,
                AllProcesses = allProcesses,
                SpeedHistory = historyCopy,
            };

            SnapshotReady?.Invoke(this, snapshot);

            // Collect interval samples for persistence
            var samples = new List<TrafficSample>();
            CollectIntervalSamples(_domainCounters, _processCounters, now, samples);
            DrainConnectionSamples(now, samples);

            if (samples.Count > 0)
                SamplesReady?.Invoke(this, samples);
        }
        catch
        {
            // Never let timer callback crash
        }
    }

    private static List<NamedUsage> SnapshotTop(ConcurrentDictionary<string, UsageCounter> map, int n)
        => SnapshotAll(map).Take(n).ToList();

    private static List<NamedUsage> SnapshotAll(ConcurrentDictionary<string, UsageCounter> map)
    {
        return map
            .Select(kv => new NamedUsage
            {
                Name = kv.Key,
                BytesUp = Interlocked.Read(ref kv.Value.BytesUp),
                BytesDown = Interlocked.Read(ref kv.Value.BytesDown),
            })
            .OrderByDescending(x => x.TotalBytes)
            .ToList();
    }

    private static void CollectIntervalSamples(
        ConcurrentDictionary<string, UsageCounter> domains,
        ConcurrentDictionary<string, UsageCounter> processes,
        DateTime now,
        List<TrafficSample> samples)
    {
        // Domain-only and process-only samples are redundant if we use connection samples;
        // keep a lightweight domain roll for orphan traffic without process pair.
        foreach (var kv in domains)
        {
            long iu = Interlocked.Exchange(ref kv.Value.IntervalUp, 0);
            long id = Interlocked.Exchange(ref kv.Value.IntervalDown, 0);
            // Zeroed for speed display tracking only; persistence uses connection drain
            _ = iu; _ = id;
        }
        foreach (var kv in processes)
        {
            Interlocked.Exchange(ref kv.Value.IntervalUp, 0);
            Interlocked.Exchange(ref kv.Value.IntervalDown, 0);
        }
    }

    private void DrainConnectionSamples(DateTime now, List<TrafficSample> samples)
    {
        // Aggregate interval bytes by (domain, process)
        var agg = new Dictionary<(string Domain, string Process), (long Up, long Down)>();

        foreach (var kv in _connections)
        {
            var info = kv.Value;
            long up = Interlocked.Exchange(ref info.IntervalUp, 0);
            long down = Interlocked.Exchange(ref info.IntervalDown, 0);
            if (up == 0 && down == 0) continue;

            // Prefer live domain; fall back to reverse-DNS cache, then remote IP
            string domain = info.Domain
                ?? info.RemoteIp
                ?? "unknown";
            string process = info.ProcessName ?? "Unknown";
            var key = (domain, process);
            if (agg.TryGetValue(key, out var cur))
                agg[key] = (cur.Up + up, cur.Down + down);
            else
                agg[key] = (up, down);
        }

        foreach (var kv in agg)
        {
            samples.Add(new TrafficSample
            {
                Timestamp = now,
                Domain = kv.Key.Domain,
                ProcessName = kv.Key.Process,
                BytesUp = kv.Value.Up,
                BytesDown = kv.Value.Down,
            });
        }
    }

    private readonly struct RawFrame
    {
        public readonly LinkLayers LinkLayer;
        public readonly byte[] Data;
        public readonly int Length;

        public RawFrame(LinkLayers linkLayer, byte[] data, int length)
        {
            LinkLayer = linkLayer;
            Data = data;
            Length = length;
        }
    }

    private sealed class UsageCounter
    {
        public long BytesUp;
        public long BytesDown;
        public long IntervalUp;
        public long IntervalDown;
    }

    private sealed class ConnectionInfo
    {
        public string? Domain;
        public string? RemoteIp;
        public int DomainSource = 99; // start worse than any real source
        public string? ProcessName;
        public long IntervalUp;
        public long IntervalDown;

        public void SetDomain(string name, int source)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            // Only upgrade quality (lower source number wins)
            if (source > DomainSource) return;
            // Don't replace a real hostname with an IP at same/worse quality
            if (source == DomainSource && Domain != null && !IsIpLiteral(Domain) && IsIpLiteral(name))
                return;

            Domain = name.Trim().ToLowerInvariant();
            DomainSource = source;
        }

        public void AddSample(string domain, string process, long up, long down)
        {
            ProcessName = process;
            if (up != 0) Interlocked.Add(ref IntervalUp, up);
            if (down != 0) Interlocked.Add(ref IntervalDown, down);
        }

        private static bool IsIpLiteral(string s)
            => IPAddress.TryParse(s, out _);
    }
}

public sealed record CaptureDeviceInfo(string Name, string Description);
