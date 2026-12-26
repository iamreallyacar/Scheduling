using Microsoft.EntityFrameworkCore;
using TireScheduler.Api.Modules.MasterData;
using TireScheduler.Api.Modules.MasterData.Machines;
using TireScheduler.Api.Modules.MasterData.Products;
using TireScheduler.Api.Modules.MasterData.Routings;
using TireScheduler.Api.Modules.Orders;
using TireScheduler.Api.Modules.Progress;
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

    private readonly Random _rng;
    private int _nextEventId = 1;
    private int _rushCounter = 1;
    private int _injectedRushCount;
    private int _injectedBreakdownCount;
    private bool _nextIsRush = true;

    public bool AutoPilot { get; set; }

    public bool Enabled { get; set; } = true;

    public DateTimeOffset? NextEventAtVirtualUtc { get; private set; }

    public List<DemoFactoryEvent> Events { get; } = [];

    public DemoPendingRushOrder? PendingRushOrder { get; private set; }

    public DemoPendingConflict? PendingConflict { get; private set; }

    private DemoEventDirector(Random rng)
    {
        _rng = rng;
    }

    public static DemoEventDirector Create(int seed = DefaultSeed) =>
        new(new Random(seed));

    public DemoEventsResponse ToResponse() => new()
    {
        AutoPilot = AutoPilot,
        Events = [.. Events.Select(e => e.ToResponse())],
        PendingRushOrder = PendingRushOrder?.ToResponse(),
        PendingConflict = PendingConflict?.ToResponse(),
    };

    public async Task AdvanceAsync(
        IServiceProvider services,
        DemoClock clock,
        DateTimeOffset virtualNow,
        DateTimeOffset realNow,
        CancellationToken cancellationToken)
    {
        DateTimeOffset nowMinute = DemoPlantTemplate.FloorToMinute(virtualNow);

        // 1. Commit any pending rush-order ASAP preview once its preview window expires.
        if (PendingRushOrder is { } pendingRush
            && (realNow >= pendingRush.CommitAtRealUtc || virtualNow >= pendingRush.CommitAtVirtualUtc))
        {
            await CommitPendingRushOrderAsync(services, pendingRush, nowMinute, cancellationToken);
        }

        // 2. Complete any pending auto-pilot highlight delay by auto-rescheduling affected lots.
        if (PendingConflict is { AutoPilotResolving: true } pendingConflict
            && ((pendingConflict.AutoRescheduleAtRealUtc is { } ar && realNow >= ar)
                || (pendingConflict.AutoRescheduleAtVirtualUtc is { } av && virtualNow >= av)))
        {
            await AutoRescheduleAsync(services, clock, nowMinute, resumeClock: true, cancellationToken);
        }

        // 3. Only schedule or emit new paced events while the director is enabled, the clock is
        //    actively running, and there is no pending rush preview or unresolved conflict prompt.
        if (!Enabled || !clock.IsRunning)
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
        int intervalMinutes = _rng.Next(45, 91);
        NextEventAtVirtualUtc = nowMinute.AddMinutes(intervalMinutes);

        bool emitted;
        if (_nextIsRush)
        {
            emitted = await TryInjectRushOrderAsync(services, nowMinute, realNow, cancellationToken);
            if (!emitted)
            {
                await TryTriggerBreakdownAsync(services, clock, nowMinute, realNow, cancellationToken);
            }
        }
        else
        {
            emitted = await TryTriggerBreakdownAsync(services, clock, nowMinute, realNow, cancellationToken);
            if (!emitted)
            {
                await TryInjectRushOrderAsync(services, nowMinute, realNow, cancellationToken);
            }
        }

        _nextIsRush = !_nextIsRush;
    }

    public async Task<int> AutoRescheduleAsync(
        IServiceProvider services,
        DemoClock clock,
        DateTimeOffset virtualNow,
        bool resumeClock,
        CancellationToken cancellationToken)
    {
        DateTimeOffset nowMinute = DemoPlantTemplate.CeilToMinute(virtualNow);
        SchedulingDbContext schedDb = services.GetRequiredService<SchedulingDbContext>();
        OrdersDbContext ordersDb = services.GetRequiredService<OrdersDbContext>();
        ProgressDbContext progressDb = services.GetRequiredService<ProgressDbContext>();
        IOrderReader orderReader = services.GetRequiredService<IOrderReader>();
        ScheduleSnapshotLoader snapshotLoader = services.GetRequiredService<ScheduleSnapshotLoader>();

        ScheduleVersion liveVersion = await schedDb.ScheduleVersions.AsNoTracking().SingleAsync(v => v.IsLive, cancellationToken);
        List<int> targetLotIds = await CollectTargetConflictLotIdsAsync(schedDb, snapshotLoader, liveVersion.Id, cancellationToken);

        HashSet<int> startedLotIds = (await progressDb.LotProgress.AsNoTracking().Select(lp => lp.LotId).ToListAsync(cancellationToken)).ToHashSet();
        Dictionary<int, Lot> lotById = await ordersDb.Lots.AsNoTracking().ToDictionaryAsync(l => l.Id, cancellationToken);
        Dictionary<int, Operation> opById = await ordersDb.Operations.AsNoTracking().ToDictionaryAsync(o => o.Id, cancellationToken);
        List<OperationDependency> deps = await ordersDb.OperationDependencies.AsNoTracking().ToListAsync(cancellationToken);
        List<Placement> livePlacements = await schedDb.Placements.Where(p => p.VersionId == liveVersion.Id).ToListAsync(cancellationToken);

        HashSet<int> affectedSet = ExpandUnstartedSuccessors(livePlacements, deps, startedLotIds, opById, lotById, targetLotIds);
        List<Lot> orderedLots = [.. affectedSet
            .Select(id => lotById[id])
            .OrderBy(l => opById[l.OperationId].SequenceNo)
            .ThenBy(l => l.LotNo)
            .ThenBy(l => l.Id)];

        Dictionary<int, (int ResourceId, DateTimeOffset Start, DateTimeOffset End)> originalPlacements = [];
        List<Placement> toRemove = [.. livePlacements.Where(p => affectedSet.Contains(p.LotId))];
        foreach (Placement p in toRemove)
        {
            originalPlacements[p.LotId] = (p.ResourceId, p.PlannedStart, p.PlannedEnd);
            schedDb.Placements.Remove(p);
        }

        if (toRemove.Count > 0)
        {
            await schedDb.SaveChangesAsync(cancellationToken);
        }

        int movedCount = 0;
        int? firstMovedLotId = null;
        int? resourceId = PendingConflict?.ResourceId;
        string? resourceName = PendingConflict?.ResourceName;

        foreach (Lot lot in orderedLots)
        {
            Operation lotOp = opById[lot.OperationId];
            OrderSchedulingFacts orderFacts = (await orderReader.FindSchedulingFactsAsync(lotOp.OrderId, cancellationToken))!;
            ScheduleSnapshot snapshot = await snapshotLoader.ForOrderOnResourceTypeAsync(liveVersion.Id, orderFacts, lotOp.ResourceTypeId, cancellationToken);
            EarliestSlotResult result = EarliestSlot.Find(
                snapshot,
                new EarliestSlotRequest(lot.Id, ResourceIds: null, nowMinute, TimeSpan.FromDays(SearchHorizonDays)));

            if (result.Violations.Count == 0 && result.Slot is { } slot)
            {
                schedDb.Placements.Add(new Placement
                {
                    VersionId = liveVersion.Id,
                    LotId = lot.Id,
                    ResourceId = slot.ResourceId,
                    PlannedStart = slot.PlannedStart,
                    PlannedEnd = slot.PlannedEnd,
                });
                await schedDb.SaveChangesAsync(cancellationToken);
                movedCount++;
                firstMovedLotId ??= lot.Id;
            }
            else if (originalPlacements.TryGetValue(lot.Id, out (int ResourceId, DateTimeOffset Start, DateTimeOffset End) orig))
            {
                PlacementCheck restoreCheck = PlacementRules.Validate(snapshot, new PlacementRequest(lot.Id, orig.ResourceId, orig.Start));
                if (!restoreCheck.Violations.Any(v => v.Rule is "R2" or "R4"))
                {
                    schedDb.Placements.Add(new Placement
                    {
                        VersionId = liveVersion.Id,
                        LotId = lot.Id,
                        ResourceId = orig.ResourceId,
                        PlannedStart = orig.Start,
                        PlannedEnd = orig.End,
                    });
                    await schedDb.SaveChangesAsync(cancellationToken);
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
            clock.SetEventPaused(false);
        }

        return movedCount;
    }

    public void DismissForManualFix(DemoClock clock)
    {
        PendingConflict = null;
        clock.SetEventPaused(false);
        clock.PauseByUser();
    }

    public void ClearEventPauseOnAutoPilotToggle(DemoClock clock, bool autoPilot, DateTimeOffset realNow)
    {
        AutoPilot = autoPilot;
        if (autoPilot && PendingConflict is { AutoPilotResolving: false } pending)
        {
            pending.AutoPilotResolving = true;
            pending.AutoRescheduleAtRealUtc = realNow.ToUniversalTime() + AutoPilotRealDelay;
            pending.AutoRescheduleAtVirtualUtc = DemoPlantTemplate.FloorToMinute(clock.AnchorVirtualUtc) + AutoPilotVirtualDelay;
            clock.SetEventPaused(false);
        }
    }

    public async Task ReconcileConflictsAsync(IServiceProvider services, DemoClock clock, CancellationToken cancellationToken)
    {
        if (PendingConflict is null)
        {
            return;
        }

        SchedulingDbContext schedDb = services.GetRequiredService<SchedulingDbContext>();
        ProgressDbContext progressDb = services.GetRequiredService<ProgressDbContext>();
        ScheduleSnapshotLoader snapshotLoader = services.GetRequiredService<ScheduleSnapshotLoader>();

        ScheduleVersion liveVersion = await schedDb.ScheduleVersions.AsNoTracking().SingleAsync(v => v.IsLive, cancellationToken);
        ScheduleSnapshot liveSnapshot = await snapshotLoader.ForVersionAsync(liveVersion.Id, cancellationToken);
        HashSet<int> r3LotIds = PlacementRules.FindConflicts(liveSnapshot)
            .Where(c => c.Violations.Any(v => v.Rule == "R3"))
            .Select(c => c.LotId)
            .ToHashSet();

        HashSet<int> startedLotIds = (await progressDb.LotProgress.AsNoTracking().Select(lp => lp.LotId).ToListAsync(cancellationToken)).ToHashSet();
        PendingConflict.LotIds.RemoveAll(lotId => !r3LotIds.Contains(lotId) || startedLotIds.Contains(lotId));
        if (PendingConflict.LotIds.Count == 0)
        {
            PendingConflict = null;
            clock.SetEventPaused(false);
        }
    }

    private async Task<bool> TryInjectRushOrderAsync(
        IServiceProvider services,
        DateTimeOffset nowMinute,
        DateTimeOffset realNow,
        CancellationToken cancellationToken)
    {
        if (_injectedRushCount >= MaxInjectedRushOrders)
        {
            return false;
        }

        MasterDataDbContext masterDb = services.GetRequiredService<MasterDataDbContext>();
        OrdersDbContext ordersDb = services.GetRequiredService<OrdersDbContext>();
        SchedulingDbContext schedDb = services.GetRequiredService<SchedulingDbContext>();
        IMasterDataReader masterReader = services.GetRequiredService<IMasterDataReader>();
        ScheduleSnapshotLoader snapshotLoader = services.GetRequiredService<ScheduleSnapshotLoader>();

        List<RoutingStage> allStages = await masterDb.RoutingStages.AsNoTracking().OrderBy(s => s.SequenceNo).ToListAsync(cancellationToken);
        HashSet<int> routedProductIds = allStages.Select(s => s.ProductId).ToHashSet();
        List<Product> routedProducts = await masterDb.Products
            .AsNoTracking()
            .Where(p => routedProductIds.Contains(p.Id))
            .OrderBy(p => p.Id)
            .ToListAsync(cancellationToken);
        if (routedProducts.Count == 0)
        {
            return false;
        }

        Product product = routedProducts[_rng.Next(routedProducts.Count)];
        List<RoutingStage> productStages = [.. allStages.Where(s => s.ProductId == product.Id).OrderBy(s => s.SequenceNo)];
        List<RoutingDependency> productDeps = await masterDb.RoutingDependencies
            .AsNoTracking()
            .Where(d => d.ProductId == product.Id)
            .ToListAsync(cancellationToken);

        string customer = RushCustomers[_rng.Next(RushCustomers.Length)];
        int quantity = _rng.Next(2, 5) * 40; // 80, 120, or 160 tires

        List<(RoutingStage Stage, int DurationMinutes)> validatedStages = [];
        foreach (RoutingStage stage in productStages)
        {
            long duration = LotDuration.Minutes(stage.SetupMinutes, stage.CycleMinutes, stage.UnitsPerCycle, quantity);
            if (duration is <= 0 or > 525_600)
            {
                return false;
            }

            validatedStages.Add((stage, (int)duration));
        }

        HashSet<string> existingOrderNos = (await ordersDb.Orders.AsNoTracking().Select(o => o.OrderNo).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        string orderNo = $"RUSH-{_rushCounter++:000}";
        while (existingOrderNos.Contains(orderNo))
        {
            orderNo = $"RUSH-{_rushCounter++:000}";
        }

        DateOnly todayLocal = PlantTime.DateOf(nowMinute, masterReader.PlantTimeZoneId);
        DateOnly dueDate = todayLocal.AddDays(_rng.Next(1, 3));

        Order order = new()
        {
            OrderNo = orderNo,
            CustomerName = customer,
            ProductId = product.Id,
            Quantity = quantity,
            DueDate = dueDate,
            Priority = OrderPriority.High,
            CreatedAt = nowMinute,
        };
        ordersDb.Orders.Add(order);
        await ordersDb.SaveChangesAsync(cancellationToken);
        _injectedRushCount++;

        Dictionary<int, Operation> opByStageId = [];
        foreach ((RoutingStage stage, int _) in validatedStages)
        {
            Operation op = new()
            {
                OrderId = order.Id,
                SequenceNo = stage.SequenceNo,
                ResourceTypeId = stage.ResourceTypeId,
                Quantity = quantity,
                SetupMinutes = stage.SetupMinutes,
                CycleMinutes = stage.CycleMinutes,
                UnitsPerCycle = stage.UnitsPerCycle,
            };
            ordersDb.Operations.Add(op);
            opByStageId[stage.Id] = op;
        }

        await ordersDb.SaveChangesAsync(cancellationToken);

        List<Lot> createdLots = [];
        foreach ((RoutingStage stage, int durationMinutes) in validatedStages)
        {
            Lot lot = new()
            {
                OperationId = opByStageId[stage.Id].Id,
                LotNo = 1,
                Quantity = quantity,
                DurationMinutes = durationMinutes,
            };
            ordersDb.Lots.Add(lot);
            createdLots.Add(lot);
        }

        foreach (RoutingDependency dep in productDeps)
        {
            if (opByStageId.TryGetValue(dep.PredecessorStageId, out Operation? predOp)
                && opByStageId.TryGetValue(dep.SuccessorStageId, out Operation? succOp))
            {
                ordersDb.OperationDependencies.Add(new OperationDependency
                {
                    OrderId = order.Id,
                    PredecessorOperationId = predOp.Id,
                    SuccessorOperationId = succOp.Id,
                    MinLagMinutes = dep.MinLagMinutes,
                });
            }
        }

        await ordersDb.SaveChangesAsync(cancellationToken);

        List<int> lotIds = [.. createdLots.Select(l => l.Id)];
        IOrderReader orderReader = services.GetRequiredService<IOrderReader>();
        ScheduleVersion liveVersion = await schedDb.ScheduleVersions.AsNoTracking().SingleAsync(v => v.IsLive, cancellationToken);
        OrderSchedulingFacts orderFacts = (await orderReader.FindSchedulingFactsAsync(order.Id, cancellationToken))!;
        ScheduleSnapshot snapshot = await snapshotLoader.ForOrderAsync(liveVersion.Id, orderFacts, cancellationToken);
        OrderProposal proposal = ScheduleOrderAsap.Propose(
            snapshot,
            new OrderProposalRequest(lotIds, nowMinute, TimeSpan.FromDays(SearchHorizonDays)));

        List<ProposalLotResponse> proposedLots = [];
        if (proposal.Violations.Count == 0 && proposal.LotWithoutSlot is null)
        {
            Dictionary<int, Resource> resById = await masterDb.Resources.AsNoTracking().ToDictionaryAsync(r => r.Id, cancellationToken);
            Dictionary<int, ResourceType> typeById = await masterDb.ResourceTypes.AsNoTracking().ToDictionaryAsync(t => t.Id, cancellationToken);
            Dictionary<int, Operation> opById = opByStageId.Values.ToDictionary(o => o.Id);
            Dictionary<int, Lot> lotById = createdLots.ToDictionary(l => l.Id);

            foreach (ProposedPlacement p in proposal.Placements)
            {
                Lot lot = lotById[p.LotId];
                Operation op = opById[lot.OperationId];
                Resource res = resById[p.ResourceId];
                ResourceType rt = typeById[op.ResourceTypeId];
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

    private async Task CommitPendingRushOrderAsync(
        IServiceProvider services,
        DemoPendingRushOrder pending,
        DateTimeOffset nowMinute,
        CancellationToken cancellationToken)
    {
        PendingRushOrder = null;
        OrdersDbContext ordersDb = services.GetRequiredService<OrdersDbContext>();
        SchedulingDbContext schedDb = services.GetRequiredService<SchedulingDbContext>();
        ProgressDbContext progressDb = services.GetRequiredService<ProgressDbContext>();
        ScheduleSnapshotLoader snapshotLoader = services.GetRequiredService<ScheduleSnapshotLoader>();

        Order? order = await ordersDb.Orders
            .AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == pending.OrderId && o.CancelledAt == null, cancellationToken);
        if (order is null)
        {
            return;
        }

        ScheduleVersion liveVersion = await schedDb.ScheduleVersions.AsNoTracking().SingleAsync(v => v.IsLive, cancellationToken);
        Dictionary<int, int> opSeqById = await ordersDb.Operations
            .AsNoTracking()
            .Where(o => o.OrderId == order.Id)
            .ToDictionaryAsync(o => o.Id, o => o.SequenceNo, cancellationToken);
        List<Lot> orderLots = await ordersDb.Lots
            .AsNoTracking()
            .Where(l => opSeqById.Keys.Contains(l.OperationId))
            .ToListAsync(cancellationToken);

        HashSet<int> startedLotIds = (await progressDb.LotProgress.AsNoTracking().Select(lp => lp.LotId).ToListAsync(cancellationToken)).ToHashSet();
        HashSet<int> placedLotIds = (await schedDb.Placements
            .AsNoTracking()
            .Where(p => p.VersionId == liveVersion.Id)
            .Select(p => p.LotId)
            .ToListAsync(cancellationToken)).ToHashSet();

        List<int> unplacedLotIds = [.. orderLots
            .Where(l => !startedLotIds.Contains(l.Id) && !placedLotIds.Contains(l.Id))
            .OrderBy(l => opSeqById[l.OperationId])
            .ThenBy(l => l.LotNo)
            .Select(l => l.Id)];
        if (unplacedLotIds.Count == 0)
        {
            return;
        }

        IOrderReader orderReader = services.GetRequiredService<IOrderReader>();
        OrderSchedulingFacts orderFacts = (await orderReader.FindSchedulingFactsAsync(order.Id, cancellationToken))!;
        ScheduleSnapshot snapshot = await snapshotLoader.ForOrderAsync(liveVersion.Id, orderFacts, cancellationToken);
        OrderProposal proposal = ScheduleOrderAsap.Propose(
            snapshot,
            new OrderProposalRequest(unplacedLotIds, nowMinute, TimeSpan.FromDays(SearchHorizonDays)));
        if (proposal.Violations.Count > 0 || proposal.LotWithoutSlot is not null)
        {
            return;
        }

        foreach (ProposedPlacement p in proposal.Placements)
        {
            schedDb.Placements.Add(new Placement
            {
                VersionId = liveVersion.Id,
                LotId = p.LotId,
                ResourceId = p.ResourceId,
                PlannedStart = p.PlannedStart,
                PlannedEnd = p.PlannedEnd,
            });
        }

        await schedDb.SaveChangesAsync(cancellationToken);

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

    private async Task<bool> TryTriggerBreakdownAsync(
        IServiceProvider services,
        DemoClock clock,
        DateTimeOffset nowMinute,
        DateTimeOffset realNow,
        CancellationToken cancellationToken)
    {
        if (_injectedBreakdownCount >= MaxInjectedBreakdowns)
        {
            return false;
        }

        MasterDataDbContext masterDb = services.GetRequiredService<MasterDataDbContext>();
        SchedulingDbContext schedDb = services.GetRequiredService<SchedulingDbContext>();
        ProgressDbContext progressDb = services.GetRequiredService<ProgressDbContext>();
        ScheduleSnapshotLoader snapshotLoader = services.GetRequiredService<ScheduleSnapshotLoader>();

        ScheduleVersion liveVersion = await schedDb.ScheduleVersions.AsNoTracking().SingleAsync(v => v.IsLive, cancellationToken);
        List<Resource> activeResources = await masterDb.Resources.AsNoTracking().Where(r => r.IsActive).ToListAsync(cancellationToken);
        Dictionary<int, Resource> activeById = activeResources.ToDictionary(r => r.Id);
        HashSet<int> startedLotIds = (await progressDb.LotProgress.AsNoTracking().Select(lp => lp.LotId).ToListAsync(cancellationToken)).ToHashSet();

        List<Placement> livePlacements = await schedDb.Placements
            .AsNoTracking()
            .Where(p => p.VersionId == liveVersion.Id && p.PlannedEnd > nowMinute)
            .OrderBy(p => p.PlannedStart)
            .ToListAsync(cancellationToken);

        List<int> candidatesWithUpcoming = [.. livePlacements
            .Where(p => activeById.ContainsKey(p.ResourceId) && !startedLotIds.Contains(p.LotId))
            .Select(p => p.ResourceId)
            .Distinct()];
        if (candidatesWithUpcoming.Count == 0)
        {
            return false;
        }

        int resourceId = candidatesWithUpcoming[_rng.Next(candidatesWithUpcoming.Count)];
        Resource resource = activeById[resourceId];

        Placement? targetPlacement = livePlacements
            .FirstOrDefault(p => p.ResourceId == resourceId && !startedLotIds.Contains(p.LotId));

        int durationMinutes = _rng.Next(2, 5) * 60; // 2–4 hours
        bool hasStartedLotNow = livePlacements.Any(p => p.ResourceId == resourceId && startedLotIds.Contains(p.LotId));

        DateTimeOffset start;
        DateTimeOffset end;
        if (!hasStartedLotNow && targetPlacement is not null && targetPlacement.PlannedStart > nowMinute && targetPlacement.PlannedStart <= nowMinute.AddHours(6))
        {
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

        string reason = BreakdownReasons[_rng.Next(BreakdownReasons.Length)];
        _injectedBreakdownCount++;

        Unavailability breakdown = new()
        {
            ResourceId = resourceId,
            Kind = UnavailabilityKind.Breakdown,
            StartsAt = start,
            EndsAt = end,
            Reason = reason,
        };
        schedDb.Unavailabilities.Add(breakdown);
        await schedDb.SaveChangesAsync(cancellationToken);

        ScheduleSnapshot liveSnapshot = await snapshotLoader.ForVersionAsync(liveVersion.Id, cancellationToken);
        HashSet<int> conflictedPlacementIds = PlacementRules.FindConflicts(liveSnapshot)
            .Where(c => c.Violations.Any(v => v.Rule == "R3"))
            .Select(c => c.PlacementId)
            .ToHashSet();

        List<int> affectedUnstartedLotIds = [.. livePlacements
            .Where(p => p.ResourceId == resourceId
                && conflictedPlacementIds.Contains(p.Id)
                && !startedLotIds.Contains(p.LotId))
            .OrderBy(p => p.PlannedStart)
            .Select(p => p.LotId)];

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
                clock.SetEventPaused(true);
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

    private async Task<List<int>> CollectTargetConflictLotIdsAsync(
        SchedulingDbContext schedDb,
        ScheduleSnapshotLoader snapshotLoader,
        int liveVersionId,
        CancellationToken cancellationToken)
    {
        ScheduleSnapshot liveSnapshot = await snapshotLoader.ForVersionAsync(liveVersionId, cancellationToken);
        HashSet<int> r3PlacementIds = PlacementRules.FindConflicts(liveSnapshot)
            .Where(c => c.Violations.Any(v => v.Rule == "R3"))
            .Select(c => c.PlacementId)
            .ToHashSet();

        HashSet<int> currentlyConflictedLotIds = (await schedDb.Placements
            .AsNoTracking()
            .Where(p => p.VersionId == liveVersionId && r3PlacementIds.Contains(p.Id))
            .Select(p => p.LotId)
            .ToListAsync(cancellationToken)).ToHashSet();

        if (PendingConflict is { LotIds.Count: > 0 } pending)
        {
            return [.. pending.LotIds.Where(currentlyConflictedLotIds.Contains).Distinct()];
        }

        return [.. currentlyConflictedLotIds];
    }

    private static HashSet<int> ExpandUnstartedSuccessors(
        List<Placement> livePlacements,
        List<OperationDependency> deps,
        HashSet<int> startedLotIds,
        Dictionary<int, Operation> opById,
        Dictionary<int, Lot> lotById,
        List<int> seedLotIds)
    {
        HashSet<int> affected = [];
        Queue<int> queue = new();

        foreach (int lotId in seedLotIds)
        {
            if (lotById.ContainsKey(lotId) && !startedLotIds.Contains(lotId) && affected.Add(lotId))
            {
                queue.Enqueue(lotId);
            }
        }

        Dictionary<int, List<int>> succOpsByPredOp = [];
        foreach (OperationDependency dep in deps)
        {
            if (!succOpsByPredOp.TryGetValue(dep.PredecessorOperationId, out List<int>? list))
            {
                list = [];
                succOpsByPredOp[dep.PredecessorOperationId] = list;
            }

            list.Add(dep.SuccessorOperationId);
        }

        Dictionary<int, List<int>> lotIdsByOp = [];
        foreach (Lot lot in lotById.Values)
        {
            if (!lotIdsByOp.TryGetValue(lot.OperationId, out List<int>? list))
            {
                list = [];
                lotIdsByOp[lot.OperationId] = list;
            }

            list.Add(lot.Id);
        }

        HashSet<int> placedLiveLotIds = livePlacements.Select(p => p.LotId).ToHashSet();

        while (queue.Count > 0)
        {
            int currentLotId = queue.Dequeue();
            Lot currentLot = lotById[currentLotId];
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
                        && !startedLotIds.Contains(succLotId)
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
