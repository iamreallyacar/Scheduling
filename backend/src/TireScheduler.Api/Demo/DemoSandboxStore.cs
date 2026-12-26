using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using TireScheduler.Api.Database;

namespace TireScheduler.Api.Demo;

internal sealed class DemoSandbox : IDisposable
{
    private bool _disposed;

    public required string Id { get; init; }

    public SemaphoreSlim Lock { get; } = new(1, 1);

    public required SqliteConnection Connection { get; set; }

    public required DemoClock Clock { get; set; }

    public required DemoEventDirector EventDirector { get; set; }

    public DateTimeOffset LastAccessedUtc { get; set; }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Connection.Dispose();
        Lock.Dispose();
    }
}

internal sealed class DemoSandboxStore : IDisposable
{
    private readonly DemoPlantTemplate _template;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<DemoOptions> _options;
    private readonly object _lock = new();
    private readonly Dictionary<string, DemoSandbox> _sandboxes = new(StringComparer.Ordinal);

    public DemoSandboxStore(
        DemoPlantTemplate template,
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        IOptions<DemoOptions> options)
    {
        _template = template;
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _options = options;
    }

    public int ActiveCount
    {
        get
        {
            List<DemoSandbox>? toDispose;
            lock (_lock)
            {
                toDispose = PruneExpiredLocked(_timeProvider.GetUtcNow());
                int count = _sandboxes.Count;
                DisposeAll(toDispose);
                return count;
            }
        }
    }

    public TimeSpan IdleTimeout => TimeSpan.FromMinutes(Math.Max(1, _options.Value.IdleTimeoutMinutes));

    public int MaxSessions => Math.Max(1, _options.Value.MaxSessions);

    public DemoSandbox? TryGet(string? sandboxId)
    {
        if (string.IsNullOrWhiteSpace(sandboxId))
        {
            return null;
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        List<DemoSandbox>? toDispose;
        DemoSandbox? found;
        lock (_lock)
        {
            toDispose = PruneExpiredLocked(now);
            if (_sandboxes.TryGetValue(sandboxId, out found))
            {
                found.LastAccessedUtc = now;
            }
        }

        DisposeAll(toDispose);
        return found;
    }

    public async Task<DemoSandbox> GetOrCreateAsync(string? existingId, CancellationToken cancellationToken)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        List<DemoSandbox>? toDispose;
        lock (_lock)
        {
            toDispose = PruneExpiredLocked(now);
            if (!string.IsNullOrWhiteSpace(existingId) && _sandboxes.TryGetValue(existingId, out DemoSandbox? existing))
            {
                existing.LastAccessedUtc = now;
                DisposeAll(toDispose);
                return existing;
            }
        }

        DisposeAll(toDispose);

        // Clone and initialize SQLite sandbox outside the global store lock.
        (SqliteConnection conn, DemoClock clock, DemoEventDirector director) = await CreateInitializedStateAsync(now, cancellationToken);
        List<DemoSandbox>? evicted = null;
        lock (_lock)
        {
            evicted = PruneExpiredLocked(now);
            if (!string.IsNullOrWhiteSpace(existingId) && _sandboxes.TryGetValue(existingId, out DemoSandbox? existing))
            {
                existing.LastAccessedUtc = now;
                conn.Dispose();
                DisposeAll(evicted);
                return existing;
            }

            evicted = Merge(evicted, EvictIfFullLocked());
            DemoSandbox created = new()
            {
                Id = GenerateId(),
                Connection = conn,
                Clock = clock,
                EventDirector = director,
                LastAccessedUtc = now,
            };
            _sandboxes[created.Id] = created;
            DisposeAll(evicted);
            return created;
        }
    }

    public async Task<DemoSandbox> ResetAsync(string? existingId, CancellationToken cancellationToken)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        (SqliteConnection freshConn, DemoClock freshClock, DemoEventDirector freshDirector) = await CreateInitializedStateAsync(now, cancellationToken);
        DemoSandbox? existingToReset = null;
        List<DemoSandbox>? toDispose = null;

        lock (_lock)
        {
            toDispose = PruneExpiredLocked(now);
            if (!string.IsNullOrWhiteSpace(existingId) && _sandboxes.TryGetValue(existingId, out DemoSandbox? existing))
            {
                existing.LastAccessedUtc = now;
                existingToReset = existing;
            }
            else
            {
                toDispose = Merge(toDispose, EvictIfFullLocked());
                DemoSandbox created = new()
                {
                    Id = GenerateId(),
                    Connection = freshConn,
                    Clock = freshClock,
                    EventDirector = freshDirector,
                    LastAccessedUtc = now,
                };
                _sandboxes[created.Id] = created;
                DisposeAll(toDispose);
                return created;
            }
        }

        DisposeAll(toDispose);

        await existingToReset.Lock.WaitAsync(cancellationToken);
        try
        {
            SqliteConnection oldConn = existingToReset.Connection;
            existingToReset.Connection = freshConn;
            existingToReset.Clock = freshClock;
            existingToReset.EventDirector = freshDirector;
            oldConn.Dispose();
        }
        finally
        {
            existingToReset.Lock.Release();
        }

        return existingToReset;
    }

    public void Remove(string? sandboxId)
    {
        if (string.IsNullOrWhiteSpace(sandboxId))
        {
            return;
        }

        DemoSandbox? removed = null;
        lock (_lock)
        {
            if (_sandboxes.Remove(sandboxId, out DemoSandbox? existing))
            {
                removed = existing;
            }
        }

        removed?.Dispose();
    }

    public DateTimeOffset ExpiresAt(DemoSandbox sandbox)
    {
        lock (_lock)
        {
            return sandbox.LastAccessedUtc + IdleTimeout;
        }
    }

    public void Dispose()
    {
        List<DemoSandbox> all;
        lock (_lock)
        {
            all = [.. _sandboxes.Values];
            _sandboxes.Clear();
        }

        DisposeAll(all);
    }

    private async Task<(SqliteConnection Connection, DemoClock Clock, DemoEventDirector Director)> CreateInitializedStateAsync(
        DateTimeOffset realNow,
        CancellationToken cancellationToken)
    {
        SqliteConnection conn = await _template.CreateFreshConnectionAsync(cancellationToken);
        try
        {
            DemoClock clock = DemoClock.Create(realNow, DemoClockSpeed.RealTime);
            DemoEventDirector director = DemoEventDirector.Create();
            DateTimeOffset virtualNow = clock.Advance(realNow);

            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<SchedulerDatabaseSession>().UseSqlite(conn);
            using IDisposable clockOverride = RequestTimeProvider.BeginOverride(virtualNow);
            await DemoSimulation.AdvanceToAsync(scope.ServiceProvider, virtualNow, cancellationToken);
            await director.AdvanceAsync(scope.ServiceProvider, clock, virtualNow, realNow, cancellationToken);

            return (conn, clock, director);
        }
        catch
        {
            conn.Dispose();
            throw;
        }
    }

    private List<DemoSandbox>? PruneExpiredLocked(DateTimeOffset now)
    {
        DateTimeOffset cutoff = now - IdleTimeout;
        List<string>? expiredIds = null;
        foreach ((string id, DemoSandbox sandbox) in _sandboxes)
        {
            if (sandbox.LastAccessedUtc <= cutoff)
            {
                expiredIds ??= [];
                expiredIds.Add(id);
            }
        }

        if (expiredIds is null)
        {
            return null;
        }

        List<DemoSandbox> removed = [];
        foreach (string id in expiredIds)
        {
            if (_sandboxes.Remove(id, out DemoSandbox? sandbox))
            {
                removed.Add(sandbox);
            }
        }

        return removed;
    }

    private List<DemoSandbox>? EvictIfFullLocked()
    {
        int max = MaxSessions;
        List<DemoSandbox>? evicted = null;
        while (_sandboxes.Count >= max)
        {
            string? lruId = null;
            DateTimeOffset oldest = DateTimeOffset.MaxValue;
            foreach ((string id, DemoSandbox sandbox) in _sandboxes)
            {
                if (sandbox.LastAccessedUtc < oldest)
                {
                    oldest = sandbox.LastAccessedUtc;
                    lruId = id;
                }
            }

            if (lruId is null)
            {
                break;
            }

            if (_sandboxes.Remove(lruId, out DemoSandbox? evictedSandbox))
            {
                evicted ??= [];
                evicted.Add(evictedSandbox);
            }
        }

        return evicted;
    }

    private static List<DemoSandbox>? Merge(List<DemoSandbox>? first, List<DemoSandbox>? second)
    {
        if (first is null)
        {
            return second;
        }

        if (second is not null)
        {
            first.AddRange(second);
        }

        return first;
    }

    private static void DisposeAll(List<DemoSandbox>? sandboxes)
    {
        if (sandboxes is null)
        {
            return;
        }

        foreach (DemoSandbox sandbox in sandboxes)
        {
            sandbox.Dispose();
        }
    }

    private static string GenerateId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
}
