using System.Collections.Concurrent;
using WindTraffic.Models;

namespace WindTraffic.Storage;

/// <summary>
/// Buffers traffic samples from the 1s capture tick and flushes them to SQLite
/// in batched transactions so disk I/O never blocks the capture path.
/// </summary>
public sealed class SampleWriteBuffer : IDisposable
{
    private readonly TrafficDbContext _db;
    private readonly ConcurrentQueue<TrafficSample> _queue = new();
    private readonly System.Threading.Timer _flushTimer;
    private readonly int _maxBatch;
    private int _pending;
    private int _flushing;
    private bool _disposed;

    public SampleWriteBuffer(TrafficDbContext db, int flushIntervalMs = 3000, int maxBatch = 2000)
    {
        _db = db;
        _maxBatch = Math.Max(100, maxBatch);
        _flushTimer = new System.Threading.Timer(
            _ => Flush(),
            null,
            TimeSpan.FromMilliseconds(flushIntervalMs),
            TimeSpan.FromMilliseconds(flushIntervalMs));
    }

    public void Enqueue(IReadOnlyList<TrafficSample> samples)
    {
        if (_disposed || samples.Count == 0) return;

        foreach (var s in samples)
        {
            _queue.Enqueue(s);
            Interlocked.Increment(ref _pending);
        }

        // Hard cap: under sustained overload, drop oldest so memory stays bounded
        while (Volatile.Read(ref _pending) > _maxBatch * 4
               && _queue.TryDequeue(out _))
        {
            Interlocked.Decrement(ref _pending);
        }

        if (Volatile.Read(ref _pending) >= _maxBatch)
            ThreadPool.UnsafeQueueUserWorkItem(_ => Flush(), null);
    }

    public void Flush()
    {
        if (_disposed) return;
        if (Interlocked.CompareExchange(ref _flushing, 1, 0) != 0) return;

        try
        {
            var batch = new List<TrafficSample>(Math.Min(_maxBatch, Math.Max(16, Volatile.Read(ref _pending))));
            while (batch.Count < _maxBatch && _queue.TryDequeue(out var s))
            {
                Interlocked.Decrement(ref _pending);
                batch.Add(s);
            }

            if (batch.Count == 0) return;

            try
            {
                _db.InsertSamples(batch);
            }
            catch
            {
                // Re-queue on failure so a transient lock/IO blip does not lose data forever
                foreach (var s in batch)
                {
                    _queue.Enqueue(s);
                    Interlocked.Increment(ref _pending);
                }
            }
        }
        finally
        {
            Interlocked.Exchange(ref _flushing, 0);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _flushTimer.Dispose();
        Flush();
    }
}
