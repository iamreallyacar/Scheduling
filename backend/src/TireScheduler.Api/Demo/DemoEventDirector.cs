using TireScheduler.Api.Modules.MasterData;
using TireScheduler.Api.Modules.Orders;
using TireScheduler.Api.Modules.Scheduling;
using TireScheduler.Engine;
using UnavailabilityKind = TireScheduler.Api.Modules.Scheduling.UnavailabilityKind;

namespace TireScheduler.Api.Demo;

public enum DemoFactoryEventType
{
    RushOrderInjected = 1,
    RushOrderCommitted = 2,
    MachineBreakdown = 3,
    AutoRescheduled = 4,
}

internal sealed class DemoFactoryEvent
{
    public required int Id { get; init; }

    public required DemoFactoryEventType Type { get; init; }

    public required DateTimeOffset Timestamp { get; init; }

    public required string Title { get; init; }

    public required string Message { get; init; }

    public int? OrderId { get; init; }

    public string? OrderNo { get; init; }

    public int? ResourceId { get; init; }

    public string? ResourceName { get; init; }

    public int? LotId { get; init; }

    public int ConflictCount { get; init; }

    public DemoFactoryEventResponse ToResponse() => new()
    {
        Id = Id,
        Type = Type,
        Timestamp = Timestamp,
        Title = Title,
        Message = Message,
        OrderId = OrderId,
        OrderNo = OrderNo,
        ResourceId = ResourceId,
        ResourceName = ResourceName,
        LotId = LotId,
        ConflictCount = ConflictCount,
    };
}

internal sealed class DemoPendingRushOrder
{
    public required int OrderId { get; init; }

    public required string OrderNo { get; init; }

    public required DateOnly DueDate { get; init; }

    public required DateTimeOffset CommitAtVirtualUtc { get; init; }

    public required DateTimeOffset CommitAtRealUtc { get; init; }

    public required List<ProposalLotResponse> ProposedLots { get; init; }

    public DemoPendingRushOrderResponse ToResponse() => new()
    {
        OrderId = OrderId,
        OrderNo = OrderNo,
        DueDate = DueDate,
        Lots = [.. ProposedLots],
    };
}

internal sealed class DemoPendingConflict
{
    public required int UnavailabilityId { get; init; }

    public required int ResourceId { get; init; }

    public required string ResourceName { get; init; }

    public required string Reason { get; init; }

    public required List<int> LotIds { get; init; }

    public required bool AutoPilotResolving { get; set; }

    public DateTimeOffset? AutoRescheduleAtVirtualUtc { get; set; }

    public DateTimeOffset? AutoRescheduleAtRealUtc { get; set; }

    public DemoPendingConflictResponse ToResponse() => new()
    {
        UnavailabilityId = UnavailabilityId,
        ResourceId = ResourceId,
        ResourceName = ResourceName,
        Reason = Reason,
        LotIds = [.. LotIds],
        AutoPilotResolving = AutoPilotResolving,
    };
}

/// <summary>
/// Deterministic, seeded event director that injects paced rush orders (with brief ASAP proposal
/// preview before committing) and sudden machine breakdowns (flagging R3 conflicts) while a demo
/// sandbox clock is running.
/// </summary>
internal sealed class DemoEventDirector
{
    public const int DefaultSeed = 20261225;
    private const int MaxEventHistory = 40;
    private const int SearchHorizonDays = 90;
    private const int MaxInjectedRushOrders = 15;
    private const int MaxInjectedBreakdowns = 30;

    private static readonly TimeSpan FirstEventDelay = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan RushPreviewVirtualDuration = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan RushPreviewRealDuration = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan AutoPilotVirtualDelay = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan AutoPilotRealDelay = TimeSpan.FromSeconds(3);

    private static readonly string[] RushCustomers =
    [
        "Apex Motors",
        "Nordic Fleet",
        "Pacific Tire Co.",
        "Meridian Auto",
        "Summit Logistics",
        "Harbor Freight",
    ];

    private static readonly string[] BreakdownReasons =
    [
        "Hydraulic seal leak",
        "Curing press sensor fault",
        "Conveyor belt jam",
        "Mold heater alarm",
        "Pneumatic valve stick",
    ];

    private readonly int _seed;
    private Random _rng;
    private int _rngSteps;
    private int _nextEventId = 1;
    private int _rushCounter = 1;
    private int _injectedRushCount;
    private int _injectedBreakdownCount;
    private bool _nextIsRush = true;

    public bool AutoPilot { get; set; }

    public bool Enabled { get; set; } = true;

    public DateTimeOffset? NextEventAtVirtualUtc { get; private set; }

    public List<DemoFactoryEvent> Events { get; }

    public DemoPendingRushOrder? PendingRushOrder { get; private set; }

    public DemoPendingConflict? PendingConflict { get; private set; }

    private DemoEventDirector(int seed, Random rng, int rngSteps)
    {
        _seed = seed;
        _rng = rng;
        _rngSteps = rngSteps;
        Events = [];
    }

    public static DemoEventDirector Create(int seed = DefaultSeed) =>
        new(seed, new Random(seed), 0);

    public DemoEventDirector DeepClone()
    {
        // Reconstruct an identical PRNG at the exact same step without mutating this instance.
        Random clonedRng = new(_seed);
        for (int i = 0; i < _rngSteps; i++)
        {
            clonedRng.Next();
        }

        DemoEventDirector copy = new(_seed, clonedRng, _rngSteps)
        {
            _nextEventId = _nextEventId,
            _rushCounter = _rushCounter,
            _injectedRushCount = _injectedRushCount,
            _injectedBreakdownCount = _injectedBreakdownCount,
            _nextIsRush = _nextIsRush,
            AutoPilot = AutoPilot,
            Enabled = Enabled,
            NextEventAtVirtualUtc = NextEventAtVirtualUtc,
            PendingRushOrder = PendingRushOrder is null
                ? null
                : new DemoPendingRushOrder
                {
                    OrderId = PendingRushOrder.OrderId,
                    OrderNo = PendingRushOrder.OrderNo,
                    DueDate = PendingRushOrder.DueDate,
                    CommitAtVirtualUtc = PendingRushOrder.CommitAtVirtualUtc,
                    CommitAtRealUtc = PendingRushOrder.CommitAtRealUtc,
                    ProposedLots = [.. PendingRushOrder.ProposedLots],
                },
            PendingConflict = PendingConflict is null
                ? null
                : new DemoPendingConflict
                {
                    UnavailabilityId = PendingConflict.UnavailabilityId,
                    ResourceId = PendingConflict.ResourceId,
                    ResourceName = PendingConflict.ResourceName,
                    Reason = PendingConflict.Reason,
                    LotIds = [.. PendingConflict.LotIds],
                    AutoPilotResolving = PendingConflict.AutoPilotResolving,
                    AutoRescheduleAtVirtualUtc = PendingConflict.AutoRescheduleAtVirtualUtc,
                    AutoRescheduleAtRealUtc = PendingConflict.AutoRescheduleAtRealUtc,
                },
        };
        copy.Events.AddRange(Events);
        return copy;
    }

    public DemoEventsResponse ToResponse() => new()
    {
        AutoPilot = AutoPilot,
        Events = Events.Select(e => e.ToResponse()).ToList(),
        PendingRushOrder = PendingRushOrder?.ToResponse(),
        PendingConflict = PendingConflict?.ToResponse(),
    };

    public void Advance(DemoState state, DateTimeOffset virtualNow, DateTimeOffset realNow)
    {
        DateTimeOffset nowMinute = DemoSchedulingHandler.FloorToMinute(virtualNow);

        // 1. Commit any pending rush-order ASAP preview once its preview window expires.
        if (PendingRushOrder is { } pendingRush
            && (realNow >= pendingRush.CommitAtRealUtc || virtualNow >= pendingRush.CommitAtVirtualUtc))
        {
            CommitPendingRushOrder(state, pendingRush, nowMinute);
        }

        // 2. Complete any pending auto-pilot highlight delay by auto-rescheduling affected lots.
        if (PendingConflict is { AutoPilotResolving: true } pendingConflict
            && ((pendingConflict.AutoRescheduleAtRealUtc is { } ar && realNow >= ar)
                || (pendingConflict.AutoRescheduleAtVirtualUtc is { } av && virtualNow >= av)))
        {
            AutoReschedule(state, nowMinute, resumeClock: true);
        }

        // 3. Only schedule or emit new paced events while the director is enabled, the clock is
        //    actively running, and there is no pending rush preview or unresolved conflict prompt.
        if (!Enabled || !state.Clock.IsRunning)
        {
            return;
        }

        if (NextEventAtVirtualUtc is null)
        {
            NextEventAtVirtualUtc = nowMinute + FirstEventDelay;
            return;
        }

        if (PendingRushOrder is not null || PendingConflict is not null)
        {
            return;
        }

        if (nowMinute < NextEventAtVirtualUtc.Value)
        {
            return;
        }

        // Pace next event deterministically (45–90 virtual minutes ahead).
        int intervalMinutes = NextRng(45, 91);
        NextEventAtVirtualUtc = nowMinute.AddMinutes(intervalMinutes);

        bool emitted;
        if (_nextIsRush)
        {
            emitted = TryInjectRushOrder(state, nowMinute, realNow);
            if (!emitted)
            {
                TryTriggerBreakdown(state, nowMinute, realNow);
            }
        }
        else
        {
            emitted = TryTriggerBreakdown(state, nowMinute, realNow);
            if (!emitted)
            {
                TryInjectRushOrder(state, nowMinute, realNow);
            }
        }

        _nextIsRush = !_nextIsRush;
    }

    public int AutoReschedule(DemoState state, DateTimeOffset virtualNow, bool resumeClock = true)
    {
        DateTimeOffset nowMinute = DemoSchedulingHandler.CeilToMinute(virtualNow);
        List<int> targetLotIds = CollectTargetConflictLotIds(state);

        Dictionary<int, DemoLot> lotById = state.Lots.ToDictionary(l => l.Id);
        Dictionary<int, DemoOperation> opById = state.Operations.ToDictionary(o => o.Id);

        // Start with the affected unstarted lots, and include any placed unstarted downstream
        // successors in the same order so R4 does not trap a predecessor behind the breakdown.
        HashSet<int> affectedSet = ExpandUnstartedSuccessors(state, opById, lotById, targetLotIds);
        List<DemoLot> orderedLots = affectedSet
            .Select(id => lotById[id])
            .OrderBy(l => opById[l.OperationId].SequenceNo)
            .ThenBy(l => l.LotNo)
            .ThenBy(l => l.Id)
            .ToList();

        // Save original placements so we can restore any lot that has no feasible slot.
        Dictionary<int, DemoPlacement> originalPlacements = state.Placements
            .Where(p => p.VersionId == DemoState.LiveVersionId && affectedSet.Contains(p.LotId))
            .ToDictionary(
                p => p.LotId,
                p => new DemoPlacement
                {
                    Id = p.Id,
                    VersionId = p.VersionId,
                    LotId = p.LotId,
                    ResourceId = p.ResourceId,
                    PlannedStart = p.PlannedStart,
                    PlannedEnd = p.PlannedEnd,
                });

        // Pull affected unstarted lots out before running bounded greedy EarliestSlotSearch in order.
        state.Placements.RemoveAll(p => p.VersionId == DemoState.LiveVersionId && affectedSet.Contains(p.LotId));

        int movedCount = 0;
        int? firstMovedLotId = null;
        int? resourceId = PendingConflict?.ResourceId;
        string? resourceName = PendingConflict?.ResourceName;

        foreach (DemoLot lot in orderedLots)
        {
            ScheduleSnapshot snapshot = state.BuildSnapshot(DemoState.LiveVersionId);
            EarliestSlotResult result = EarliestSlot.Find(
                snapshot,
                new EarliestSlotRequest(lot.Id, ResourceIds: null, nowMinute, TimeSpan.FromDays(SearchHorizonDays)));

            if (result.Violations.Count == 0 && result.Slot is { } slot)
            {
                state.Placements.Add(new DemoPlacement
                {
                    Id = originalPlacements.TryGetValue(lot.Id, out DemoPlacement? orig) ? orig.Id : state.NextPlacementId++,
                    VersionId = DemoState.LiveVersionId,
                    LotId = lot.Id,
                    ResourceId = slot.ResourceId,
                    PlannedStart = slot.PlannedStart,
                    PlannedEnd = slot.PlannedEnd,
                });
                movedCount++;
                firstMovedLotId ??= lot.Id;
            }
            else if (originalPlacements.TryGetValue(lot.Id, out DemoPlacement? orig))
            {
                // Only restore the original placement if it does not introduce a new R2 overlap or R4 dependency violation.
                PlacementCheck restoreCheck = PlacementRules.Validate(snapshot, new PlacementRequest(orig.LotId, orig.ResourceId, orig.PlannedStart));
                if (!restoreCheck.Violations.Any(v => v.Rule is "R2" or "R4"))
                {
                    state.Placements.Add(orig);
                }
            }
        }

        if (movedCount > 0)
        {
            string summary = resourceName is not null
                ? $"Auto-rescheduled {movedCount} affected {(movedCount == 1 ? "lot" : "lots")} off {resourceName} using earliest feasible slots."
                : $"Auto-rescheduled {movedCount} conflicted {(movedCount == 1 ? "lot" : "lots")} using earliest feasible slots.";

            AddEvent(new DemoFactoryEvent
            {
                Id = _nextEventId++,
                Type = DemoFactoryEventType.AutoRescheduled,
                Timestamp = nowMinute,
                Title = "Conflicts auto-rescheduled",
                Message = summary,
                ResourceId = resourceId,
                ResourceName = resourceName,
                LotId = firstMovedLotId,
                ConflictCount = movedCount,
            });
        }

        PendingConflict = null;
        if (resumeClock)
        {
            state.Clock.SetEventPaused(false);
        }

        return movedCount;
    }

    public void DismissForManualFix(DemoState state)
    {
        PendingConflict = null;
        // Clear the event pause and switch to explicit Paused so the visitor can fix conflicts safely
        // via drag-and-drop or drawer, then press Play/Fast when ready.
        state.Clock.SetEventPaused(false);
        state.Clock.PauseByUser();
    }

    public void ClearEventPauseOnAutoPilotToggle(DemoState state, bool autoPilot, DateTimeOffset realNow)
    {
        AutoPilot = autoPilot;
        if (autoPilot && PendingConflict is { AutoPilotResolving: false } pending)
        {
            pending.AutoPilotResolving = true;
            pending.AutoRescheduleAtRealUtc = realNow.ToUniversalTime() + AutoPilotRealDelay;
            pending.AutoRescheduleAtVirtualUtc = DemoSchedulingHandler.FloorToMinute(state.Clock.AnchorVirtualUtc) + AutoPilotVirtualDelay;
            state.Clock.SetEventPaused(false);
        }
    }

    public void ReconcileConflicts(DemoState state)
    {
        if (PendingConflict is null)
        {
            return;
        }

        ScheduleSnapshot liveSnapshot = state.BuildSnapshot(DemoState.LiveVersionId);
        HashSet<int> r3LotIds = PlacementRules.FindConflicts(liveSnapshot)
            .Where(c => c.Violations.Any(v => v.Rule == "R3"))
            .Select(c => c.LotId)
            .ToHashSet();

        PendingConflict.LotIds.RemoveAll(lotId => !r3LotIds.Contains(lotId) || state.LotProgress.ContainsKey(lotId));
        if (PendingConflict.LotIds.Count == 0)
        {
            PendingConflict = null;
            state.Clock.SetEventPaused(false);
        }
    }

    private int NextRng(int maxValue)
    {
        _rngSteps++;
        return _rng.Next(maxValue);
    }

    private int NextRng(int minValue, int maxValue)
    {
        _rngSteps++;
        return _rng.Next(minValue, maxValue);
    }

    private bool TryInjectRushOrder(DemoState state, DateTimeOffset nowMinute, DateTimeOffset realNow)
    {
        if (_injectedRushCount >= MaxInjectedRushOrders)
        {
            return false;
        }

        List<DemoProduct> routedProducts = state.Products
            .Where(p => state.Routings.TryGetValue(p.Id, out DemoRouting? r) && r.Stages.Count > 0)
            .ToList();
        if (routedProducts.Count == 0)
        {
            return false;
        }

        DemoProduct product = routedProducts[NextRng(routedProducts.Count)];
        DemoRouting routing = state.Routings[product.Id];
        string customer = RushCustomers[NextRng(RushCustomers.Length)];
        int quantity = NextRng(2, 5) * 40; // 80, 120, or 160 tires

        // Validate 64-bit lot durations before mutating sandbox state.
        List<(DemoRoutingStage Stage, int DurationMinutes)> validatedStages = [];
        foreach (DemoRoutingStage stage in routing.Stages.OrderBy(s => s.SequenceNo))
        {
            long duration = LotDuration.Minutes(stage.SetupMinutes, stage.CycleMinutes, stage.UnitsPerCycle, quantity);
            if (duration is <= 0 or > 525_600)
            {
                return false;
            }

            validatedStages.Add((stage, (int)duration));
        }

        string orderNo = $"RUSH-{_rushCounter++:000}";
        while (state.Orders.Any(o => string.Equals(o.OrderNo, orderNo, StringComparison.OrdinalIgnoreCase)))
        {
            orderNo = $"RUSH-{_rushCounter++:000}";
        }

        TimeZoneInfo tz = TimeZoneInfo.FindSystemTimeZoneById(state.Calendar.TimeZone);
        DateOnly todayLocal = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(nowMinute, tz).DateTime);
        DateOnly dueDate = todayLocal.AddDays(NextRng(1, 3));

        DemoOrder order = new()
        {
            Id = state.NextOrderId++,
            OrderNo = orderNo,
            CustomerName = customer,
            ProductId = product.Id,
            Quantity = quantity,
            DueDate = dueDate,
            Priority = OrderPriority.High,
            CreatedAt = nowMinute,
        };
        state.Orders.Add(order);
        _injectedRushCount++;

        Dictionary<int, int> opIdBySeq = [];
        List<int> lotIds = [];
        foreach ((DemoRoutingStage stage, int durationMinutes) in validatedStages)
        {
            int opId = state.NextOperationId++;
            DemoOperation op = new()
            {
                Id = opId,
                OrderId = order.Id,
                SequenceNo = stage.SequenceNo,
                ResourceTypeId = stage.ResourceTypeId,
                Quantity = quantity,
                SetupMinutes = stage.SetupMinutes,
                CycleMinutes = stage.CycleMinutes,
                UnitsPerCycle = stage.UnitsPerCycle,
            };
            state.Operations.Add(op);
            opIdBySeq[stage.SequenceNo] = opId;

            int lotId = state.NextLotId++;
            state.Lots.Add(new DemoLot
            {
                Id = lotId,
                OperationId = opId,
                LotNo = 1,
                Quantity = quantity,
                DurationMinutes = durationMinutes,
            });
            lotIds.Add(lotId);
        }

        foreach (DemoRoutingDependency dep in routing.Dependencies)
        {
            if (opIdBySeq.TryGetValue(dep.PredecessorSequenceNo, out int predOpId)
                && opIdBySeq.TryGetValue(dep.SuccessorSequenceNo, out int succOpId))
            {
                state.OperationDependencies.Add(new DemoOperationDependency(order.Id, predOpId, succOpId, dep.MinLagMinutes));
            }
        }

        // Compute ASAP proposal preview for the rush order so the timeline can show it before committing.
        ScheduleSnapshot snapshot = state.BuildSnapshot(DemoState.LiveVersionId);
        OrderProposal proposal = ScheduleOrderAsap.Propose(
            snapshot,
            new OrderProposalRequest(lotIds, nowMinute, TimeSpan.FromDays(SearchHorizonDays)));

        Dictionary<int, DemoResource> resById = state.Resources.ToDictionary(r => r.Id);
        Dictionary<int, DemoResourceType> typeById = state.ResourceTypes.ToDictionary(t => t.Id);
        Dictionary<int, DemoOperation> opById = state.Operations.Where(o => o.OrderId == order.Id).ToDictionary(o => o.Id);
        Dictionary<int, DemoLot> lotById = state.Lots.Where(l => opById.ContainsKey(l.OperationId)).ToDictionary(l => l.Id);

        List<ProposalLotResponse> proposedLots = [];
        if (proposal.Violations.Count == 0 && proposal.LotWithoutSlot is null)
        {
            foreach (ProposedPlacement p in proposal.Placements)
            {
                DemoLot lot = lotById[p.LotId];
                DemoOperation op = opById[lot.OperationId];
                DemoResource res = resById[p.ResourceId];
                DemoResourceType rt = typeById[op.ResourceTypeId];
                proposedLots.Add(new ProposalLotResponse
                {
                    LotId = lot.Id,
                    LotNo = lot.LotNo,
                    SequenceNo = op.SequenceNo,
                    ResourceType = new NamedReference { Id = rt.Id, Name = rt.Name },
                    Resource = new NamedReference { Id = res.Id, Name = res.Name },
                    PlannedStart = p.PlannedStart,
                    PlannedEnd = p.PlannedEnd,
                    IsProposed = true,
                });
            }
        }

        if (proposedLots.Count > 0)
        {
            PendingRushOrder = new DemoPendingRushOrder
            {
                OrderId = order.Id,
                OrderNo = order.OrderNo,
                DueDate = order.DueDate,
                CommitAtVirtualUtc = nowMinute + RushPreviewVirtualDuration,
                CommitAtRealUtc = realNow + RushPreviewRealDuration,
                ProposedLots = proposedLots,
            };
        }

        AddEvent(new DemoFactoryEvent
        {
            Id = _nextEventId++,
            Type = DemoFactoryEventType.RushOrderInjected,
            Timestamp = nowMinute,
            Title = $"Urgent rush order {order.OrderNo}",
            Message = proposedLots.Count > 0
                ? $"{customer} requested {quantity}× {product.Code} due {dueDate:yyyy-MM-dd}. Previewing ASAP slot."
                : $"{customer} requested {quantity}× {product.Code} due {dueDate:yyyy-MM-dd}. Added to unscheduled queue.",
            OrderId = order.Id,
            OrderNo = order.OrderNo,
            LotId = lotIds.FirstOrDefault(),
        });

        return true;
    }

    private void CommitPendingRushOrder(DemoState state, DemoPendingRushOrder pending, DateTimeOffset nowMinute)
    {
        PendingRushOrder = null;
        DemoOrder? order = state.Orders.FirstOrDefault(o => o.Id == pending.OrderId && o.DeletedAt is null && o.CancelledAt is null);
        if (order is null)
        {
            return;
        }

        Dictionary<int, DemoOperation> opById = state.Operations.Where(o => o.OrderId == order.Id).ToDictionary(o => o.Id);
        List<int> unplacedLotIds = state.Lots
            .Where(l => opById.ContainsKey(l.OperationId)
                && !state.LotProgress.ContainsKey(l.Id)
                && !state.Placements.Any(p => p.VersionId == DemoState.LiveVersionId && p.LotId == l.Id))
            .OrderBy(l => opById[l.OperationId].SequenceNo)
            .ThenBy(l => l.LotNo)
            .Select(l => l.Id)
            .ToList();

        if (unplacedLotIds.Count == 0)
        {
            return;
        }

        ScheduleSnapshot snapshot = state.BuildSnapshot(DemoState.LiveVersionId);
        OrderProposal proposal = ScheduleOrderAsap.Propose(
            snapshot,
            new OrderProposalRequest(unplacedLotIds, nowMinute, TimeSpan.FromDays(SearchHorizonDays)));

        if (proposal.Violations.Count > 0 || proposal.LotWithoutSlot is not null)
        {
            return;
        }

        foreach (ProposedPlacement p in proposal.Placements)
        {
            state.Placements.Add(new DemoPlacement
            {
                Id = state.NextPlacementId++,
                VersionId = DemoState.LiveVersionId,
                LotId = p.LotId,
                ResourceId = p.ResourceId,
                PlannedStart = p.PlannedStart,
                PlannedEnd = p.PlannedEnd,
            });
        }

        AddEvent(new DemoFactoryEvent
        {
            Id = _nextEventId++,
            Type = DemoFactoryEventType.RushOrderCommitted,
            Timestamp = nowMinute,
            Title = $"Rush order {order.OrderNo} scheduled",
            Message = $"Committed {proposal.Placements.Count} ASAP {(proposal.Placements.Count == 1 ? "lot" : "lots")} onto the live timeline.",
            OrderId = order.Id,
            OrderNo = order.OrderNo,
            LotId = proposal.Placements.Count > 0 ? proposal.Placements[0].LotId : null,
        });
    }

    private bool TryTriggerBreakdown(DemoState state, DateTimeOffset nowMinute, DateTimeOffset realNow)
    {
        // Prefer an active machine that has upcoming unstarted live placements so the breakdown
        // visibly introduces an R3 conflict on the timeline.
        HashSet<int> activeResourceIds = state.Resources.Where(r => r.IsActive).Select(r => r.Id).ToHashSet();
        List<int> candidatesWithUpcoming = state.Placements
            .Where(p => p.VersionId == DemoState.LiveVersionId
                && activeResourceIds.Contains(p.ResourceId)
                && !state.LotProgress.ContainsKey(p.LotId)
                && p.PlannedEnd > nowMinute)
            .OrderBy(p => p.PlannedStart)
            .Select(p => p.ResourceId)
            .Distinct()
            .ToList();

        if (_injectedBreakdownCount >= MaxInjectedBreakdowns || candidatesWithUpcoming.Count == 0)
        {
            return false;
        }

        int resourceId = candidatesWithUpcoming[NextRng(candidatesWithUpcoming.Count)];
        DemoResource resource = state.Resources.First(r => r.Id == resourceId);

        // Find the soonest upcoming unstarted placement on this machine to ensure the breakdown overlaps it.
        DemoPlacement? targetPlacement = state.Placements
            .Where(p => p.VersionId == DemoState.LiveVersionId
                && p.ResourceId == resourceId
                && !state.LotProgress.ContainsKey(p.LotId)
                && p.PlannedEnd > nowMinute)
            .OrderBy(p => p.PlannedStart)
            .FirstOrDefault();

        int durationMinutes = NextRng(2, 5) * 60; // 2–4 hours
        bool hasStartedLotNow = state.Placements.Any(p =>
            p.VersionId == DemoState.LiveVersionId
            && p.ResourceId == resourceId
            && state.LotProgress.ContainsKey(p.LotId)
            && p.PlannedEnd > nowMinute);

        DateTimeOffset start;
        DateTimeOffset end;
        if (!hasStartedLotNow && targetPlacement is not null && targetPlacement.PlannedStart > nowMinute && targetPlacement.PlannedStart <= nowMinute.AddHours(6))
        {
            // Start immediately when no started lot is running on this machine so status flips to Down right away.
            start = nowMinute;
            DateTimeOffset minOverlapEnd = targetPlacement.PlannedStart.AddMinutes(60);
            DateTimeOffset baseEnd = nowMinute.AddMinutes(durationMinutes);
            end = minOverlapEnd > baseEnd ? minOverlapEnd : baseEnd;
        }
        else
        {
            start = targetPlacement is not null && targetPlacement.PlannedStart > nowMinute
                ? targetPlacement.PlannedStart
                : nowMinute;
            end = start.AddMinutes(durationMinutes);
        }

        string reason = BreakdownReasons[NextRng(BreakdownReasons.Length)];
        _injectedBreakdownCount++;

        DemoUnavailability breakdown = new()
        {
            Id = state.NextUnavailabilityId++,
            ResourceId = resourceId,
            Kind = UnavailabilityKind.Breakdown,
            Start = start,
            End = end,
            Reason = reason,
        };
        state.Unavailabilities.Add(breakdown);

        ScheduleSnapshot liveSnapshot = state.BuildSnapshot(DemoState.LiveVersionId);
        List<PlacementConflict> conflicts = PlacementRules.FindConflicts(liveSnapshot)
            .Where(c => c.Violations.Any(v => v.Rule == "R3"))
            .ToList();

        HashSet<int> conflictedPlacementIds = conflicts.Select(c => c.PlacementId).ToHashSet();
        List<int> affectedUnstartedLotIds = state.Placements
            .Where(p => p.VersionId == DemoState.LiveVersionId
                && p.ResourceId == resourceId
                && conflictedPlacementIds.Contains(p.Id)
                && !state.LotProgress.ContainsKey(p.LotId))
            .OrderBy(p => p.PlannedStart)
            .Select(p => p.LotId)
            .ToList();

        if (affectedUnstartedLotIds.Count > 0)
        {
            bool autoPilotResolving = AutoPilot;
            PendingConflict = new DemoPendingConflict
            {
                UnavailabilityId = breakdown.Id,
                ResourceId = resource.Id,
                ResourceName = resource.Name,
                Reason = reason,
                LotIds = affectedUnstartedLotIds,
                AutoPilotResolving = autoPilotResolving,
                AutoRescheduleAtVirtualUtc = autoPilotResolving ? nowMinute + AutoPilotVirtualDelay : null,
                AutoRescheduleAtRealUtc = autoPilotResolving ? realNow + AutoPilotRealDelay : null,
            };

            if (!autoPilotResolving)
            {
                state.Clock.SetEventPaused(true);
            }
        }

        AddEvent(new DemoFactoryEvent
        {
            Id = _nextEventId++,
            Type = DemoFactoryEventType.MachineBreakdown,
            Timestamp = nowMinute,
            Title = $"Breakdown on {resource.Name}",
            Message = affectedUnstartedLotIds.Count > 0
                ? $"{reason} — flagged {affectedUnstartedLotIds.Count} R3 {(affectedUnstartedLotIds.Count == 1 ? "conflict" : "conflicts")}."
                : $"{reason} — machine offline for {durationMinutes / 60}h.",
            ResourceId = resource.Id,
            ResourceName = resource.Name,
            LotId = affectedUnstartedLotIds.FirstOrDefault(),
            ConflictCount = affectedUnstartedLotIds.Count,
        });

        return true;
    }

    private List<int> CollectTargetConflictLotIds(DemoState state)
    {
        ScheduleSnapshot liveSnapshot = state.BuildSnapshot(DemoState.LiveVersionId);
        HashSet<int> r3PlacementIds = PlacementRules.FindConflicts(liveSnapshot)
            .Where(c => c.Violations.Any(v => v.Rule == "R3"))
            .Select(c => c.PlacementId)
            .ToHashSet();

        HashSet<int> currentlyConflictedLotIds = state.Placements
            .Where(p => p.VersionId == DemoState.LiveVersionId && r3PlacementIds.Contains(p.Id))
            .Select(p => p.LotId)
            .ToHashSet();

        if (PendingConflict is { LotIds.Count: > 0 } pending)
        {
            return pending.LotIds.Where(currentlyConflictedLotIds.Contains).Distinct().ToList();
        }

        return [.. currentlyConflictedLotIds];
    }

    private static HashSet<int> ExpandUnstartedSuccessors(
        DemoState state,
        Dictionary<int, DemoOperation> opById,
        Dictionary<int, DemoLot> lotById,
        List<int> seedLotIds)
    {
        HashSet<int> affected = [];
        Queue<int> queue = new();

        foreach (int lotId in seedLotIds)
        {
            if (lotById.ContainsKey(lotId) && !state.LotProgress.ContainsKey(lotId) && affected.Add(lotId))
            {
                queue.Enqueue(lotId);
            }
        }

        Dictionary<int, List<int>> succOpsByPredOp = [];
        foreach (DemoOperationDependency dep in state.OperationDependencies)
        {
            if (!succOpsByPredOp.TryGetValue(dep.PredecessorOperationId, out List<int>? list))
            {
                list = [];
                succOpsByPredOp[dep.PredecessorOperationId] = list;
            }

            list.Add(dep.SuccessorOperationId);
        }

        Dictionary<int, List<int>> lotIdsByOp = [];
        foreach (DemoLot lot in lotById.Values)
        {
            if (!lotIdsByOp.TryGetValue(lot.OperationId, out List<int>? list))
            {
                list = [];
                lotIdsByOp[lot.OperationId] = list;
            }

            list.Add(lot.Id);
        }

        HashSet<int> placedLiveLotIds = state.Placements
            .Where(p => p.VersionId == DemoState.LiveVersionId)
            .Select(p => p.LotId)
            .ToHashSet();

        while (queue.Count > 0)
        {
            int currentLotId = queue.Dequeue();
            DemoLot currentLot = lotById[currentLotId];
            if (!succOpsByPredOp.TryGetValue(currentLot.OperationId, out List<int>? succOps))
            {
                continue;
            }

            foreach (int succOpId in succOps)
            {
                if (!opById.ContainsKey(succOpId) || !lotIdsByOp.TryGetValue(succOpId, out List<int>? succLots))
                {
                    continue;
                }

                foreach (int succLotId in succLots)
                {
                    if (placedLiveLotIds.Contains(succLotId)
                        && !state.LotProgress.ContainsKey(succLotId)
                        && affected.Add(succLotId))
                    {
                        queue.Enqueue(succLotId);
                    }
                }
            }
        }

        return affected;
    }

    private void AddEvent(DemoFactoryEvent ev)
    {
        Events.Insert(0, ev);
        if (Events.Count > MaxEventHistory)
        {
            Events.RemoveRange(MaxEventHistory, Events.Count - MaxEventHistory);
        }
    }
}
