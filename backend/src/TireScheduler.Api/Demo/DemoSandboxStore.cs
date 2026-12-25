using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace TireScheduler.Api.Demo;

internal sealed class DemoSandbox
{
    public required string Id { get; init; }

    public object SyncRoot { get; } = new();

    public required DemoState State { get; set; }

    public DateTimeOffset LastAccessedUtc { get; set; }
}

internal sealed class DemoSandboxStore
{
    private readonly DemoPlantTemplate _template;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<DemoOptions> _options;
    private readonly object _lock = new();
    private readonly Dictionary<string, DemoSandbox> _sandboxes = new(StringComparer.Ordinal);

    public DemoSandboxStore(
        DemoPlantTemplate template,
        TimeProvider timeProvider,
        IOptions<DemoOptions> options)
    {
        _template = template;
        _timeProvider = timeProvider;
        _options = options;
    }

    public int ActiveCount
    {
        get
        {
            lock (_lock)
            {
                PruneExpiredLocked(_timeProvider.GetUtcNow());
                return _sandboxes.Count;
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
        lock (_lock)
        {
            PruneExpiredLocked(now);
            if (!_sandboxes.TryGetValue(sandboxId, out DemoSandbox? sandbox))
            {
                return null;
            }

            sandbox.LastAccessedUtc = now;
            return sandbox;
        }
    }

    public DemoSandbox GetOrCreate(string? existingId, out bool createdNew)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        lock (_lock)
        {
            PruneExpiredLocked(now);
            if (!string.IsNullOrWhiteSpace(existingId) && _sandboxes.TryGetValue(existingId, out DemoSandbox? existing))
            {
                existing.LastAccessedUtc = now;
                createdNew = false;
                return existing;
            }
        }

        // Build/clone template state outside the global store lock to avoid blocking other visitors.
        DemoState freshState = CreateInitializedState(now);
        lock (_lock)
        {
            PruneExpiredLocked(now);
            if (!string.IsNullOrWhiteSpace(existingId) && _sandboxes.TryGetValue(existingId, out DemoSandbox? existing))
            {
                existing.LastAccessedUtc = now;
                createdNew = false;
                return existing;
            }

            EvictIfFullLocked();
            DemoSandbox created = new()
            {
                Id = GenerateId(),
                State = freshState,
                LastAccessedUtc = now,
            };
            _sandboxes[created.Id] = created;
            createdNew = true;
            return created;
        }
    }

    public DemoSandbox Reset(string? existingId, out bool createdNew)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        DemoState freshState = CreateInitializedState(now);
        DemoSandbox? existingToReset = null;

        lock (_lock)
        {
            PruneExpiredLocked(now);
            if (!string.IsNullOrWhiteSpace(existingId) && _sandboxes.TryGetValue(existingId, out DemoSandbox? existing))
            {
                existing.LastAccessedUtc = now;
                existingToReset = existing;
            }
            else
            {
                EvictIfFullLocked();
                DemoSandbox created = new()
                {
                    Id = GenerateId(),
                    State = freshState,
                    LastAccessedUtc = now,
                };
                _sandboxes[created.Id] = created;
                createdNew = true;
                return created;
            }
        }

        lock (existingToReset.SyncRoot)
        {
            existingToReset.State = freshState;
        }

        createdNew = false;
        return existingToReset;
    }

    private DemoState CreateInitializedState(DateTimeOffset realNow)
    {
        DemoState state = _template.CreateFreshState();
        state.Clock = DemoClock.Create(realNow, DemoClockSpeed.RealTime);
        state.AdvanceClock(realNow);
        return state;
    }

    public void Remove(string? sandboxId)
    {
        if (string.IsNullOrWhiteSpace(sandboxId))
        {
            return;
        }

        lock (_lock)
        {
            _sandboxes.Remove(sandboxId);
        }
    }

    public DateTimeOffset ExpiresAt(DemoSandbox sandbox)
    {
        lock (_lock)
        {
            return sandbox.LastAccessedUtc + IdleTimeout;
        }
    }

    private void PruneExpiredLocked(DateTimeOffset now)
    {
        DateTimeOffset cutoff = now - IdleTimeout;
        List<string>? expired = null;
        foreach ((string id, DemoSandbox sandbox) in _sandboxes)
        {
            if (sandbox.LastAccessedUtc <= cutoff)
            {
                expired ??= [];
                expired.Add(id);
            }
        }

        if (expired is not null)
        {
            foreach (string id in expired)
            {
                _sandboxes.Remove(id);
            }
        }
    }

    private void EvictIfFullLocked()
    {
        int max = MaxSessions;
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

            _sandboxes.Remove(lruId);
        }
    }

    private static string GenerateId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
}
