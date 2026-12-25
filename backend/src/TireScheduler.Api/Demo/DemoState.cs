using TireScheduler.Api.Modules.MasterData;
using TireScheduler.Api.Modules.MasterData.Calendars;
using TireScheduler.Api.Modules.MasterData.Machines;
using TireScheduler.Api.Modules.Orders;
using TireScheduler.Api.Modules.Scheduling;
using TireScheduler.Engine;
using UnavailabilityKind = TireScheduler.Api.Modules.Scheduling.UnavailabilityKind;

namespace TireScheduler.Api.Demo;

internal sealed record DemoResourceType(int Id, string Name, ResourceKind Kind);

internal sealed record DemoResource(int Id, string Name, int ResourceTypeId, int CalendarId, bool IsActive);

internal sealed record DemoShift(DayOfWeek Weekday, int StartMinute, int EndMinute);

internal sealed record DemoCalendar(int Id, string Name, bool IsPlantDefault, string TimeZone, IReadOnlyList<DemoShift> Shifts);

internal sealed record DemoHoliday(int Id, DateOnly Date, string Name);

internal sealed record DemoProduct(int Id, string Code, string Name, string? Spec);

internal sealed record DemoRoutingStage(int SequenceNo, int ResourceTypeId, int SetupMinutes, int CycleMinutes, int UnitsPerCycle);

internal sealed record DemoRoutingDependency(int PredecessorSequenceNo, int SuccessorSequenceNo, int MinLagMinutes);

internal sealed record DemoRouting(IReadOnlyList<DemoRoutingStage> Stages, IReadOnlyList<DemoRoutingDependency> Dependencies);

internal sealed class DemoUnavailability
{
    public required int Id { get; init; }

    public required int ResourceId { get; init; }

    public required UnavailabilityKind Kind { get; set; }

    public required DateTimeOffset Start { get; set; }

    public required DateTimeOffset? End { get; set; }

    public required string? Reason { get; set; }
}

internal sealed class DemoOrder
{
    public required int Id { get; init; }

    public required string OrderNo { get; set; }

    public required string CustomerName { get; set; }

    public required int ProductId { get; set; }

    public required int Quantity { get; set; }

    public required DateOnly DueDate { get; set; }

    public required OrderPriority Priority { get; set; }

    public required DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? CancelledAt { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }
}

internal sealed class DemoOperation
{
    public required int Id { get; init; }

    public required int OrderId { get; init; }

    public required int SequenceNo { get; init; }

    public required int ResourceTypeId { get; init; }

    public required int Quantity { get; init; }

    public required int SetupMinutes { get; init; }

    public required int CycleMinutes { get; init; }

    public required int UnitsPerCycle { get; init; }
}

internal sealed record DemoOperationDependency(int OrderId, int PredecessorOperationId, int SuccessorOperationId, int MinLagMinutes);

internal sealed class DemoLot
{
    public required int Id { get; init; }

    public required int OperationId { get; init; }

    public required int LotNo { get; init; }

    public required int Quantity { get; init; }

    public required int DurationMinutes { get; init; }
}

internal sealed class DemoLotProgress
{
    public required int LotId { get; init; }

    public required DateTimeOffset ActualStart { get; set; }

    public required DateTimeOffset? ActualEnd { get; set; }
}

internal sealed class DemoScheduleVersion
{
    public required int Id { get; init; }

    public required string Name { get; set; }

    public required bool IsLive { get; init; }
}

internal sealed class DemoPlacement
{
    public required int Id { get; init; }

    public required int VersionId { get; init; }

    public required int LotId { get; init; }

    public required int ResourceId { get; set; }

    public required DateTimeOffset PlannedStart { get; set; }

    public required DateTimeOffset PlannedEnd { get; set; }
}

internal sealed class DemoState
{
    public const int LiveVersionId = 1;

    public object SyncRoot { get; } = new();

    public required List<DemoResourceType> ResourceTypes { get; init; }

    public required List<DemoResource> Resources { get; init; }

    public required DemoCalendar Calendar { get; init; }

    public required List<DemoHoliday> Holidays { get; init; }

    public required List<DemoProduct> Products { get; init; }

    public required Dictionary<int, DemoRouting> Routings { get; init; }

    public required List<DemoUnavailability> Unavailabilities { get; init; }

    public required List<DemoOrder> Orders { get; init; }

    public required List<DemoOperation> Operations { get; init; }

    public required List<DemoOperationDependency> OperationDependencies { get; init; }

    public required List<DemoLot> Lots { get; init; }

    public required Dictionary<int, DemoLotProgress> LotProgress { get; init; }

    public required List<DemoScheduleVersion> Versions { get; init; }

    public required List<DemoPlacement> Placements { get; init; }

    public int NextUnavailabilityId { get; set; }

    public int NextOrderId { get; set; }

    public int NextOperationId { get; set; }

    public int NextLotId { get; set; }

    public int NextVersionId { get; set; }

    public int NextPlacementId { get; set; }

    public DemoClock Clock { get; set; } = DemoClock.Create(DateTimeOffset.UtcNow);

    public DemoEventDirector EventDirector { get; set; } = DemoEventDirector.Create();

    public DateTimeOffset AdvanceClock(DateTimeOffset realNow)
    {
        DateTimeOffset virtualNow = Clock.Advance(realNow);
        DemoSimulation.AdvanceTo(this, virtualNow);
        EventDirector.Advance(this, virtualNow, realNow);
        return virtualNow;
    }

    public DemoState DeepClone()
    {
        lock (SyncRoot)
        {
            return new DemoState
            {
                ResourceTypes = [.. ResourceTypes],
                Resources = [.. Resources],
                Calendar = Calendar,
                Holidays = [.. Holidays],
                Products = [.. Products],
                Routings = new Dictionary<int, DemoRouting>(Routings),
                Unavailabilities = Unavailabilities.Select(u => new DemoUnavailability
                {
                    Id = u.Id,
                    ResourceId = u.ResourceId,
                    Kind = u.Kind,
                    Start = u.Start,
                    End = u.End,
                    Reason = u.Reason,
                }).ToList(),
                Orders = Orders.Select(o => new DemoOrder
                {
                    Id = o.Id,
                    OrderNo = o.OrderNo,
                    CustomerName = o.CustomerName,
                    ProductId = o.ProductId,
                    Quantity = o.Quantity,
                    DueDate = o.DueDate,
                    Priority = o.Priority,
                    CreatedAt = o.CreatedAt,
                    CancelledAt = o.CancelledAt,
                    DeletedAt = o.DeletedAt,
                }).ToList(),
                Operations = Operations.Select(op => new DemoOperation
                {
                    Id = op.Id,
                    OrderId = op.OrderId,
                    SequenceNo = op.SequenceNo,
                    ResourceTypeId = op.ResourceTypeId,
                    Quantity = op.Quantity,
                    SetupMinutes = op.SetupMinutes,
                    CycleMinutes = op.CycleMinutes,
                    UnitsPerCycle = op.UnitsPerCycle,
                }).ToList(),
                OperationDependencies = [.. OperationDependencies],
                Lots = Lots.Select(l => new DemoLot
                {
                    Id = l.Id,
                    OperationId = l.OperationId,
                    LotNo = l.LotNo,
                    Quantity = l.Quantity,
                    DurationMinutes = l.DurationMinutes,
                }).ToList(),
                LotProgress = LotProgress.ToDictionary(
                    kvp => kvp.Key,
                    kvp => new DemoLotProgress
                    {
                        LotId = kvp.Value.LotId,
                        ActualStart = kvp.Value.ActualStart,
                        ActualEnd = kvp.Value.ActualEnd,
                    }),
                Versions = Versions.Select(v => new DemoScheduleVersion
                {
                    Id = v.Id,
                    Name = v.Name,
                    IsLive = v.IsLive,
                }).ToList(),
                Placements = Placements.Select(p => new DemoPlacement
                {
                    Id = p.Id,
                    VersionId = p.VersionId,
                    LotId = p.LotId,
                    ResourceId = p.ResourceId,
                    PlannedStart = p.PlannedStart,
                    PlannedEnd = p.PlannedEnd,
                }).ToList(),
                NextUnavailabilityId = NextUnavailabilityId,
                NextOrderId = NextOrderId,
                NextOperationId = NextOperationId,
                NextLotId = NextLotId,
                NextVersionId = NextVersionId,
                NextPlacementId = NextPlacementId,
                Clock = Clock.DeepClone(),
                EventDirector = EventDirector.DeepClone(),
            };
        }
    }

    public ScheduleSnapshot BuildSnapshot(int versionId)
    {
        Dictionary<int, DemoOperation> opById = Operations.ToDictionary(o => o.Id);
        Dictionary<int, DemoOrder> orderById = Orders.Where(o => o.DeletedAt is null).ToDictionary(o => o.Id);
        HashSet<int> activeLotIds = Lots.Where(l => opById.TryGetValue(l.OperationId, out DemoOperation? op) && orderById.ContainsKey(op.OrderId))
            .Select(l => l.Id)
            .ToHashSet();

        SnapshotCalendar snapshotCalendar = new(
            Calendar.Id,
            Calendar.Shifts.Select(s => new SnapshotShift(s.Weekday, s.StartMinute, s.EndMinute)).ToList());

        HashSet<DateOnly> holidays = Holidays.Select(h => h.Date).ToHashSet();

        SnapshotResource[] resources = Resources
            .Select(r => new SnapshotResource(r.Id, r.Name, r.ResourceTypeId, r.CalendarId, r.IsActive))
            .ToArray();

        SnapshotUnavailability[] unavailabilities = Unavailabilities
            .Select(u => new SnapshotUnavailability(u.Id, u.ResourceId, u.Start, u.End))
            .ToArray();

        List<SnapshotLot> snapshotLots = [];
        foreach (DemoLot lot in Lots)
        {
            if (!activeLotIds.Contains(lot.Id))
            {
                continue;
            }

            DemoOperation op = opById[lot.OperationId];
            DemoOrder order = orderById[op.OrderId];
            LotProgressState progressState = LotProgress.TryGetValue(lot.Id, out DemoLotProgress? prog)
                ? prog.ActualEnd is not null ? LotProgressState.Completed : LotProgressState.InProgress
                : LotProgressState.NotStarted;

            snapshotLots.Add(new SnapshotLot(
                lot.Id,
                op.Id,
                op.SequenceNo,
                lot.DurationMinutes,
                op.ResourceTypeId,
                progressState,
                order.CancelledAt is not null));
        }

        StageDependency[] dependencies = OperationDependencies
            .Where(d => orderById.ContainsKey(d.OrderId))
            .Select(d => new StageDependency(d.PredecessorOperationId, d.SuccessorOperationId, d.MinLagMinutes))
            .ToArray();

        SnapshotPlacement[] placements = Placements
            .Where(p => p.VersionId == versionId && activeLotIds.Contains(p.LotId))
            .Select(p => new SnapshotPlacement(p.Id, p.LotId, p.ResourceId, p.PlannedStart, p.PlannedEnd))
            .ToArray();

        return new ScheduleSnapshot(
            Calendar.TimeZone,
            [snapshotCalendar],
            holidays,
            resources,
            unavailabilities,
            snapshotLots,
            dependencies,
            placements);
    }

    public SnapshotCalendar SnapshotCalendar =>
        new(Calendar.Id, Calendar.Shifts.Select(s => new SnapshotShift(s.Weekday, s.StartMinute, s.EndMinute)).ToList());

    public IReadOnlySet<DateOnly> HolidayDates => Holidays.Select(h => h.Date).ToHashSet();

    public static string FormatMinute(int minute) => $"{minute / 60:00}:{minute % 60:00}";
}
