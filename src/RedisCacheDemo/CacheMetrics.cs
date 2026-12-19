using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace RedisCacheDemo;

/// <summary>
/// Hit/miss counters exported through System.Diagnostics.Metrics (picked up by OpenTelemetry)
/// and mirrored in memory for the /stats endpoint.
/// </summary>
public sealed class CacheMetrics
{
    public const string MeterName = "RedisCacheDemo";

    private readonly Counter<long> _lookups;
    private readonly Counter<long> _dbReads;
    private readonly Histogram<double> _duration;
    private readonly ConcurrentDictionary<string, StrategyCounters> _byStrategy = new();

    public CacheMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _lookups = meter.CreateCounter<long>("cache.lookups", description: "Cache lookups by strategy and result (hit/miss)");
        _dbReads = meter.CreateCounter<long>("cache.database.reads", description: "Reads that reached the database");
        _duration = meter.CreateHistogram<double>("cache.lookup.duration", unit: "ms", description: "Time to produce a product, cached or not");
    }

    public void Lookup(string strategy, bool hit, double elapsedMs)
    {
        var tags = new KeyValuePair<string, object?>[] { new("strategy", strategy), new("result", hit ? "hit" : "miss") };
        _lookups.Add(1, tags);
        _duration.Record(elapsedMs, tags);

        var c = _byStrategy.GetOrAdd(strategy, _ => new StrategyCounters());
        if (hit) Interlocked.Increment(ref c.Hits); else Interlocked.Increment(ref c.Misses);
        c.AddElapsed(elapsedMs);
    }

    public void DatabaseRead(string strategy)
    {
        _dbReads.Add(1, new KeyValuePair<string, object?>("strategy", strategy));
        Interlocked.Increment(ref _byStrategy.GetOrAdd(strategy, _ => new StrategyCounters()).DatabaseReads);
    }

    public IReadOnlyDictionary<string, StrategyStats> Snapshot() =>
        _byStrategy.OrderBy(kv => kv.Key).ToDictionary(kv => kv.Key, kv => kv.Value.ToStats());

    public void Reset() => _byStrategy.Clear();

    private sealed class StrategyCounters
    {
        public long Hits;
        public long Misses;
        public long DatabaseReads;
        private long _elapsedMicros;

        public void AddElapsed(double ms) => Interlocked.Add(ref _elapsedMicros, (long)(ms * 1000));

        public StrategyStats ToStats()
        {
            long hits = Interlocked.Read(ref Hits), misses = Interlocked.Read(ref Misses), total = hits + misses;
            return new StrategyStats(
                hits,
                misses,
                Interlocked.Read(ref DatabaseReads),
                total == 0 ? 0 : Math.Round((double)hits / total, 4),
                total == 0 ? 0 : Math.Round(Interlocked.Read(ref _elapsedMicros) / 1000.0 / total, 3));
        }
    }
}

public sealed record StrategyStats(long Hits, long Misses, long DatabaseReads, double HitRatio, double AverageMs);
