using Microsoft.EntityFrameworkCore;
using TireScheduler.Api.Modules.Orders;
using TireScheduler.Api.Modules.Progress;
using TireScheduler.Api.Modules.Scheduling;
using TireScheduler.Engine;

namespace TireScheduler.Api.Demo;

public enum DemoClockSpeed
{
    Paused = 0,
    RealTime = 1,
    Fast = 2,
    TimeLapse = 3,
}

internal sealed class DemoClock
{
    public const int RealTimeMultiplier = 1;
    public const int FastMultiplier = 300;       // 5 virtual minutes per real second
    public const int TimeLapseMultiplier = 3600; // 1 virtual hour per real second

    public DateTimeOffset AnchorVirtualUtc { get; private set; }

    public DateTimeOffset AnchorRealUtc { get; private set; }

    public DemoClockSpeed Speed { get; private set; }

    public bool InteractionPaused { get; private set; }

    public bool EventPaused { get; private set; }

    public bool IsRunning => !InteractionPaused && !EventPaused && Speed != DemoClockSpeed.Paused;

    public int EffectiveMultiplier => IsRunning ? MultiplierOf(Speed) : 0;

    private DemoClock(DateTimeOffset virtualUtc, DateTimeOffset realUtc, DemoClockSpeed speed, bool interactionPaused, bool eventPaused)
    {
        AnchorVirtualUtc = virtualUtc.ToUniversalTime();
        AnchorRealUtc = realUtc.ToUniversalTime();
        Speed = speed;
        InteractionPaused = interactionPaused;
        EventPaused = eventPaused;
    }

    public static DemoClock Create(DateTimeOffset realNow, DemoClockSpeed initialSpeed = DemoClockSpeed.RealTime)
    {
        DateTimeOffset utcNow = realNow.ToUniversalTime();
        return new DemoClock(utcNow, utcNow, initialSpeed, interactionPaused: false, eventPaused: false);
    }

    public void SetEventPaused(bool paused)
    {
        EventPaused = paused;
    }

    public void PauseByUser()
    {
        Speed = DemoClockSpeed.Paused;
    }

    public static int MultiplierOf(DemoClockSpeed speed) => speed switch
    {
        DemoClockSpeed.Paused => 0,
        DemoClockSpeed.RealTime => RealTimeMultiplier,
        DemoClockSpeed.Fast => FastMultiplier,
        DemoClockSpeed.TimeLapse => TimeLapseMultiplier,
        _ => 0,
    };

    public DateTimeOffset Advance(DateTimeOffset realNow)
    {
        DateTimeOffset utcRealNow = realNow.ToUniversalTime();
        if (utcRealNow < AnchorRealUtc)
        {
            utcRealNow = AnchorRealUtc;
        }

        TimeSpan realDelta = utcRealNow - AnchorRealUtc;
        int multiplier = EffectiveMultiplier;
        if (multiplier > 0 && realDelta > TimeSpan.Zero)
        {
            // Cap a single virtual jump at 365 days to prevent DateTimeOffset overflow under extreme leaps.
            double virtualTicksDouble = (double)realDelta.Ticks * multiplier;
            long maxTicks = TimeSpan.FromDays(365).Ticks;
            long virtualTicks = virtualTicksDouble >= maxTicks ? maxTicks : (long)virtualTicksDouble;
            AnchorVirtualUtc = AnchorVirtualUtc.AddTicks(virtualTicks);
        }

        AnchorRealUtc = utcRealNow;
        return AnchorVirtualUtc;
    }

    public DateTimeOffset Update(DateTimeOffset realNow, DemoClockSpeed? speed, bool? interactionPaused)
    {
        DateTimeOffset virtualNow = Advance(realNow);
        if (speed is { } newSpeed)
        {
            Speed = newSpeed;
        }

        if (interactionPaused is { } newPaused)
        {
            InteractionPaused = newPaused;
        }

        return virtualNow;
    }
}

internal static class DemoSimulation
{
    public static async Task AdvanceToAsync(IServiceProvider services, DateTimeOffset virtualNow, CancellationToken cancellationToken)
    {
        DateTimeOffset nowMinute = DemoPlantTemplate.FloorToMinute(virtualNow);

        SchedulingDbContext schedDb = services.GetRequiredService<SchedulingDbContext>();
        ScheduleVersion? liveVersion = await schedDb.ScheduleVersions
            .AsNoTracking()
            .FirstOrDefaultAsync(v => v.IsLive, cancellationToken);
        if (liveVersion is null)
        {
            return;
        }

        ProgressDbContext progressDb = services.GetRequiredService<ProgressDbContext>();
        List<Placement> livePlacements = await schedDb.Placements
            .AsNoTracking()
            .Where(p => p.VersionId == liveVersion.Id)
            .OrderBy(p => p.PlannedStart)
            .ThenBy(p => p.LotId)
            .ToListAsync(cancellationToken);
        if (livePlacements.Count == 0)
        {
            return;
        }

        Dictionary<int, LotProgress> progressByLot = await progressDb.LotProgress
            .ToDictionaryAsync(lp => lp.LotId, cancellationToken);

        bool anyCandidate = livePlacements.Any(p =>
            (p.PlannedStart <= nowMinute && !progressByLot.ContainsKey(p.LotId))
            || (p.PlannedEnd <= nowMinute && progressByLot.TryGetValue(p.LotId, out LotProgress? prog) && prog.ActualEnd is null));
        if (!anyCandidate)
        {
            return;
        }

        OrdersDbContext ordersDb = services.GetRequiredService<OrdersDbContext>();
        HashSet<int> activeOrderIds = (await ordersDb.Orders
            .AsNoTracking()
            .Where(o => o.CancelledAt == null)
            .Select(o => o.Id)
            .ToListAsync(cancellationToken)).ToHashSet();
        if (activeOrderIds.Count == 0)
        {
            return;
        }

        Dictionary<int, int> opOrderById = await ordersDb.Operations
            .AsNoTracking()
            .Where(op => activeOrderIds.Contains(op.OrderId))
            .ToDictionaryAsync(op => op.Id, op => op.OrderId, cancellationToken);

        Dictionary<int, int> lotOpById = await ordersDb.Lots
            .AsNoTracking()
            .Where(l => opOrderById.Keys.Contains(l.OperationId))
            .ToDictionaryAsync(l => l.Id, l => l.OperationId, cancellationToken);

        List<Placement> activeLivePlacements = [.. livePlacements.Where(p => lotOpById.ContainsKey(p.LotId))];
        if (activeLivePlacements.Count == 0)
        {
            return;
        }

        bool hasDueUnstarted = activeLivePlacements.Any(p => p.PlannedStart <= nowMinute && !progressByLot.ContainsKey(p.LotId));
        HashSet<int>? conflictedPlacementIds = null;
        Dictionary<int, List<int>>? predOpsBySuccOp = null;
        Dictionary<int, List<int>>? lotIdsByOp = null;
        HashSet<int>? livePlacedLotIds = null;

        if (hasDueUnstarted)
        {
            ScheduleSnapshotLoader snapshotLoader = services.GetRequiredService<ScheduleSnapshotLoader>();
            ScheduleSnapshot liveSnapshot = await snapshotLoader.ForVersionAsync(liveVersion.Id, cancellationToken);
            conflictedPlacementIds = PlacementRules.FindConflicts(liveSnapshot)
                .Select(c => c.PlacementId)
                .ToHashSet();

            List<OperationDependency> deps = await ordersDb.OperationDependencies
                .AsNoTracking()
                .Where(d => activeOrderIds.Contains(d.OrderId))
                .ToListAsync(cancellationToken);

            predOpsBySuccOp = [];
            foreach (OperationDependency dep in deps)
            {
                if (!predOpsBySuccOp.TryGetValue(dep.SuccessorOperationId, out List<int>? preds))
                {
                    preds = [];
                    predOpsBySuccOp[dep.SuccessorOperationId] = preds;
                }

                preds.Add(dep.PredecessorOperationId);
            }

            lotIdsByOp = [];
            foreach ((int lotId, int opId) in lotOpById)
            {
                if (!lotIdsByOp.TryGetValue(opId, out List<int>? ids))
                {
                    ids = [];
                    lotIdsByOp[opId] = ids;
                }

                ids.Add(lotId);
            }

            livePlacedLotIds = activeLivePlacements.Select(p => p.LotId).ToHashSet();
        }

        bool changed = false;
        foreach (Placement p in activeLivePlacements)
        {
            if (!progressByLot.TryGetValue(p.LotId, out LotProgress? progress))
            {
                if (p.PlannedStart > nowMinute)
                {
                    continue;
                }

                if (conflictedPlacementIds is not null && conflictedPlacementIds.Contains(p.Id))
                {
                    continue;
                }

                if (HasUncompletedPlacedPredecessor(progressByLot, lotOpById[p.LotId], predOpsBySuccOp, lotIdsByOp, livePlacedLotIds))
                {
                    continue;
                }

                progress = new LotProgress
                {
                    LotId = p.LotId,
                    ActualStart = p.PlannedStart,
                    ActualEnd = null,
                };
                progressDb.LotProgress.Add(progress);
                progressByLot[p.LotId] = progress;
                changed = true;
            }

            if (progress.ActualEnd is null && p.PlannedEnd <= nowMinute && p.PlannedEnd > progress.ActualStart)
            {
                progress.ActualEnd = p.PlannedEnd;
                changed = true;
            }
        }

        if (changed)
        {
            await progressDb.SaveChangesAsync(cancellationToken);
        }
    }

    private static bool HasUncompletedPlacedPredecessor(
        Dictionary<int, LotProgress> progressByLot,
        int operationId,
        Dictionary<int, List<int>>? predOpsBySuccOp,
        Dictionary<int, List<int>>? lotIdsByOp,
        HashSet<int>? livePlacedLotIds)
    {
        if (predOpsBySuccOp is null || lotIdsByOp is null || livePlacedLotIds is null)
        {
            return false;
        }

        if (!predOpsBySuccOp.TryGetValue(operationId, out List<int>? predOps))
        {
            return false;
        }

        foreach (int predOpId in predOps)
        {
            if (!lotIdsByOp.TryGetValue(predOpId, out List<int>? predLotIds))
            {
                continue;
            }

            foreach (int predLotId in predLotIds)
            {
                if (!livePlacedLotIds.Contains(predLotId))
                {
                    continue;
                }

                if (!progressByLot.TryGetValue(predLotId, out LotProgress? predProg) || predProg.ActualEnd is null)
                {
                    return true;
                }
            }
        }

        return false;
    }
}
