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

    public DemoClock DeepClone() => new(AnchorVirtualUtc, AnchorRealUtc, Speed, InteractionPaused, EventPaused);
}

internal static class DemoSimulation
{
    public static void AdvanceTo(DemoState state, DateTimeOffset virtualNow)
    {
        DateTimeOffset nowMinute = DemoSchedulingHandler.FloorToMinute(virtualNow);

        // Fast no-op check: skip dictionary allocations when nothing can start or complete at nowMinute.
        bool anyCandidate = state.Placements.Any(p =>
            p.VersionId == DemoState.LiveVersionId
            && ((p.PlannedStart <= nowMinute && !state.LotProgress.ContainsKey(p.LotId))
                || (p.PlannedEnd <= nowMinute && state.LotProgress.TryGetValue(p.LotId, out DemoLotProgress? prog) && prog.ActualEnd is null)));
        if (!anyCandidate)
        {
            return;
        }

        Dictionary<int, DemoOrder> activeOrders = state.Orders
            .Where(o => o.DeletedAt is null && o.CancelledAt is null)
            .ToDictionary(o => o.Id);
        if (activeOrders.Count == 0)
        {
            return;
        }

        Dictionary<int, DemoOperation> activeOps = state.Operations
            .Where(op => activeOrders.ContainsKey(op.OrderId))
            .ToDictionary(op => op.Id);
        Dictionary<int, DemoLot> activeLots = state.Lots
            .Where(l => activeOps.ContainsKey(l.OperationId))
            .ToDictionary(l => l.Id);

        List<DemoPlacement> livePlacements = state.Placements
            .Where(p => p.VersionId == DemoState.LiveVersionId && activeLots.ContainsKey(p.LotId))
            .OrderBy(p => p.PlannedStart)
            .ThenBy(p => p.LotId)
            .ToList();

        if (livePlacements.Count == 0)
        {
            return;
        }

        bool hasDueUnstarted = livePlacements.Any(p => p.PlannedStart <= nowMinute && !state.LotProgress.ContainsKey(p.LotId));
        HashSet<int>? conflictedPlacementIds = null;
        Dictionary<int, List<int>>? predOpsBySuccOp = null;
        Dictionary<int, List<int>>? lotIdsByOp = null;
        HashSet<int>? livePlacedLotIds = null;

        if (hasDueUnstarted)
        {
            ScheduleSnapshot liveSnapshot = state.BuildSnapshot(DemoState.LiveVersionId);
            conflictedPlacementIds = PlacementRules.FindConflicts(liveSnapshot)
                .Select(c => c.PlacementId)
                .ToHashSet();

            predOpsBySuccOp = [];
            foreach (DemoOperationDependency dep in state.OperationDependencies)
            {
                if (!activeOrders.ContainsKey(dep.OrderId))
                {
                    continue;
                }

                if (!predOpsBySuccOp.TryGetValue(dep.SuccessorOperationId, out List<int>? preds))
                {
                    preds = [];
                    predOpsBySuccOp[dep.SuccessorOperationId] = preds;
                }

                preds.Add(dep.PredecessorOperationId);
            }

            lotIdsByOp = [];
            foreach (DemoLot lot in activeLots.Values)
            {
                if (!lotIdsByOp.TryGetValue(lot.OperationId, out List<int>? ids))
                {
                    ids = [];
                    lotIdsByOp[lot.OperationId] = ids;
                }

                ids.Add(lot.Id);
            }

            livePlacedLotIds = livePlacements.Select(p => p.LotId).ToHashSet();
        }

        foreach (DemoPlacement p in livePlacements)
        {
            if (!state.LotProgress.TryGetValue(p.LotId, out DemoLotProgress? progress))
            {
                if (p.PlannedStart > nowMinute)
                {
                    continue;
                }

                if (conflictedPlacementIds is not null && conflictedPlacementIds.Contains(p.Id))
                {
                    continue;
                }

                if (HasUncompletedPlacedPredecessor(state, activeLots[p.LotId].OperationId, predOpsBySuccOp, lotIdsByOp, livePlacedLotIds))
                {
                    continue;
                }

                progress = new DemoLotProgress
                {
                    LotId = p.LotId,
                    ActualStart = p.PlannedStart,
                    ActualEnd = null,
                };
                state.LotProgress[p.LotId] = progress;
            }

            if (progress.ActualEnd is null && p.PlannedEnd <= nowMinute && p.PlannedEnd > progress.ActualStart)
            {
                progress.ActualEnd = p.PlannedEnd;
            }
        }
    }

    private static bool HasUncompletedPlacedPredecessor(
        DemoState state,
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

                if (!state.LotProgress.TryGetValue(predLotId, out DemoLotProgress? predProg) || predProg.ActualEnd is null)
                {
                    return true;
                }
            }
        }

        return false;
    }
}
