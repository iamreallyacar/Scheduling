using Microsoft.EntityFrameworkCore;
using TireScheduler.Api.Modules.MasterData;
using TireScheduler.Api.Modules.MasterData.Calendars;
using TireScheduler.Api.Modules.MasterData.Machines;
using TireScheduler.Api.Modules.MasterData.Products;
using TireScheduler.Api.Modules.MasterData.Routings;
using TireScheduler.Api.Modules.Orders;
using TireScheduler.Api.Modules.Progress;
using TireScheduler.Api.Modules.Scheduling;
using TireScheduler.Engine;
using UnavailabilityKind = TireScheduler.Api.Modules.Scheduling.UnavailabilityKind;

namespace TireScheduler.Api.Demo;

// Loads the initial plant snapshot once (read-only from PostgreSQL, or a built-in fallback plant
// if PostgreSQL has no master data yet) and clones it in memory for every visitor's sandbox.
internal sealed class DemoPlantTemplate
{
    private static readonly Action<ILogger, Exception?> LogFallbackWarning = LoggerMessage.Define(
        LogLevel.Warning,
        new EventId(1, "DemoTemplateFallback"),
        "Failed to load demo plant snapshot from PostgreSQL; using built-in fallback plant for this session.");

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly DemoOptions _options;
    private readonly PlantOptions _plantOptions;
    private readonly ILogger<DemoPlantTemplate>? _logger;
    private readonly object _lock = new();
    private DemoState? _template;
    private DateOnly? _fallbackAnchoredDate;

    public DemoPlantTemplate(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        Microsoft.Extensions.Options.IOptions<DemoOptions> options,
        Microsoft.Extensions.Options.IOptions<PlantOptions> plantOptions,
        ILogger<DemoPlantTemplate>? logger = null)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _options = options.Value;
        _plantOptions = plantOptions.Value;
        _logger = logger;
    }

    public DemoState CreateFreshState()
    {
        DemoState template;
        bool cacheable = true;
        lock (_lock)
        {
            string tz = EffectiveTimeZone();
            DateOnly today = PlantTime.DateOf(_timeProvider.GetUtcNow(), tz);
            if (_template is not null && (_fallbackAnchoredDate is null || _fallbackAnchoredDate == today))
            {
                template = _template;
            }
            else
            {
                (template, cacheable, bool isFallback) = LoadTemplate(today);
                if (cacheable)
                {
                    _template = template;
                    _fallbackAnchoredDate = isFallback ? today : null;
                }
            }
        }

        return template.DeepClone();
    }

    private string EffectiveTimeZone() =>
        !string.IsNullOrWhiteSpace(_plantOptions.TimeZone) ? _plantOptions.TimeZone : _options.TimeZone;

    private (DemoState State, bool Cacheable, bool IsFallback) LoadTemplate(DateOnly today)
    {
        try
        {
            DemoState? fromDb = TryLoadFromDatabase();
            if (fromDb is not null)
            {
                return (fromDb, Cacheable: true, IsFallback: false);
            }
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                LogFallbackWarning(_logger, ex);
            }

            // Do not permanently cache an exception fallback so recovery works when PostgreSQL becomes available.
            return (BuildDefaultPlant(), Cacheable: false, IsFallback: true);
        }

        return (BuildDefaultPlant(), Cacheable: true, IsFallback: true);
    }

    private DemoState? TryLoadFromDatabase()
    {
        using IServiceScope scope = _scopeFactory.CreateScope();
        MasterDataDbContext masterDb = scope.ServiceProvider.GetRequiredService<MasterDataDbContext>();
        List<ResourceType> dbTypes = masterDb.ResourceTypes.AsNoTracking().OrderBy(t => t.Id).ToList();
        List<Resource> dbResources = masterDb.Resources.AsNoTracking().OrderBy(r => r.Id).ToList();
        Calendar? dbCalendar = masterDb.Calendars.AsNoTracking().Include(c => c.Shifts).FirstOrDefault(c => c.IsPlantDefault);

        if (dbTypes.Count == 0 || dbResources.Count == 0 || dbCalendar is null)
        {
            return null;
        }

        List<Holiday> dbHolidays = masterDb.Holidays.AsNoTracking().OrderBy(h => h.Date).ToList();
        List<Product> dbProducts = masterDb.Products.AsNoTracking().OrderBy(p => p.Id).ToList();
        List<RoutingStage> dbStages = masterDb.RoutingStages.AsNoTracking().OrderBy(s => s.ProductId).ThenBy(s => s.SequenceNo).ToList();
        List<RoutingDependency> dbRoutingDeps = masterDb.RoutingDependencies.AsNoTracking().ToList();

        OrdersDbContext ordersDb = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();
        List<Order> dbOrders = ordersDb.Orders.AsNoTracking().Where(o => !o.IsDeleted).OrderBy(o => o.Id).ToList();
        List<Operation> dbOps = ordersDb.Operations.AsNoTracking().OrderBy(o => o.Id).ToList();
        List<OperationDependency> dbOpDeps = ordersDb.OperationDependencies.AsNoTracking().ToList();
        List<Lot> dbLots = ordersDb.Lots.AsNoTracking().OrderBy(l => l.Id).ToList();

        SchedulingDbContext schedDb = scope.ServiceProvider.GetRequiredService<SchedulingDbContext>();
        List<Unavailability> dbUnavails = schedDb.Unavailabilities.AsNoTracking().OrderBy(u => u.Id).ToList();
        List<ScheduleVersion> dbVersions = schedDb.ScheduleVersions.AsNoTracking().OrderBy(v => v.Id).ToList();
        List<Placement> dbPlacements = schedDb.Placements.AsNoTracking().OrderBy(p => p.Id).ToList();

        ProgressDbContext progressDb = scope.ServiceProvider.GetRequiredService<ProgressDbContext>();
        List<LotProgress> dbProgress = progressDb.LotProgress.AsNoTracking().ToList();

        ScheduleVersion? liveVersion = dbVersions.FirstOrDefault(v => v.IsLive);
        Dictionary<int, int> versionIdMap = [];
        List<DemoScheduleVersion> versions = [];
        if (liveVersion is not null)
        {
            versionIdMap[liveVersion.Id] = DemoState.LiveVersionId;
            versions.Add(new DemoScheduleVersion { Id = DemoState.LiveVersionId, Name = liveVersion.Name, IsLive = true });
        }
        else
        {
            versions.Add(new DemoScheduleVersion { Id = DemoState.LiveVersionId, Name = "Live", IsLive = true });
        }

        int nextVersionId = 2;
        foreach (ScheduleVersion v in dbVersions.Where(v => !v.IsLive))
        {
            versionIdMap[v.Id] = nextVersionId;
            versions.Add(new DemoScheduleVersion { Id = nextVersionId, Name = v.Name, IsLive = false });
            nextVersionId++;
        }

        Dictionary<int, int> stageSeqById = dbStages.ToDictionary(s => s.Id, s => s.SequenceNo);
        Dictionary<int, DemoRouting> routings = [];
        foreach (Product p in dbProducts)
        {
            List<DemoRoutingStage> stages = dbStages
                .Where(s => s.ProductId == p.Id)
                .Select(s => new DemoRoutingStage(s.SequenceNo, s.ResourceTypeId, s.SetupMinutes, s.CycleMinutes, s.UnitsPerCycle))
                .ToList();
            List<DemoRoutingDependency> deps = dbRoutingDeps
                .Where(d => d.ProductId == p.Id && stageSeqById.ContainsKey(d.PredecessorStageId) && stageSeqById.ContainsKey(d.SuccessorStageId))
                .Select(d => new DemoRoutingDependency(stageSeqById[d.PredecessorStageId], stageSeqById[d.SuccessorStageId], d.MinLagMinutes))
                .ToList();
            routings[p.Id] = new DemoRouting(stages, deps);
        }

        Dictionary<int, int> opToOrder = dbOps.ToDictionary(o => o.Id, o => o.OrderId);
        List<DemoPlacement> placements = dbPlacements
            .Where(p => versionIdMap.ContainsKey(p.VersionId))
            .Select(p => new DemoPlacement
            {
                Id = p.Id,
                VersionId = versionIdMap[p.VersionId],
                LotId = p.LotId,
                ResourceId = p.ResourceId,
                PlannedStart = p.PlannedStart,
                PlannedEnd = p.PlannedEnd,
            })
            .ToList();

        string plantTimeZone = string.IsNullOrWhiteSpace(_plantOptions.TimeZone) ? _options.TimeZone : _plantOptions.TimeZone;

        return new DemoState
        {
            ResourceTypes = dbTypes.Select(t => new DemoResourceType(t.Id, t.Name, t.Kind)).ToList(),
            Resources = dbResources.Select(r => new DemoResource(r.Id, r.Name, r.ResourceTypeId, r.CalendarId, r.IsActive)).ToList(),
            Calendar = new DemoCalendar(
                dbCalendar.Id,
                dbCalendar.Name,
                dbCalendar.IsPlantDefault,
                plantTimeZone,
                dbCalendar.Shifts.OrderBy(s => s.Weekday).ThenBy(s => s.StartMinuteOfDay)
                    .Select(s => new DemoShift(s.Weekday, s.StartMinuteOfDay, s.EndMinuteOfDay))
                    .ToList()),
            Holidays = dbHolidays.Select(h => new DemoHoliday(h.Id, h.Date, h.Name)).ToList(),
            Products = dbProducts.Select(p => new DemoProduct(p.Id, p.Code, p.Name, p.Spec)).ToList(),
            Routings = routings,
            Unavailabilities = dbUnavails.Select(u => new DemoUnavailability
            {
                Id = u.Id,
                ResourceId = u.ResourceId,
                Kind = u.Kind,
                Start = u.StartsAt,
                End = u.EndsAt,
                Reason = u.Reason,
            }).ToList(),
            Orders = dbOrders.Select(o => new DemoOrder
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
            }).ToList(),
            Operations = dbOps.Select(o => new DemoOperation
            {
                Id = o.Id,
                OrderId = o.OrderId,
                SequenceNo = o.SequenceNo,
                ResourceTypeId = o.ResourceTypeId,
                Quantity = o.Quantity,
                SetupMinutes = o.SetupMinutes,
                CycleMinutes = o.CycleMinutes,
                UnitsPerCycle = o.UnitsPerCycle,
            }).ToList(),
            OperationDependencies = dbOpDeps
                .Where(d => opToOrder.ContainsKey(d.PredecessorOperationId))
                .Select(d => new DemoOperationDependency(opToOrder[d.PredecessorOperationId], d.PredecessorOperationId, d.SuccessorOperationId, d.MinLagMinutes))
                .ToList(),
            Lots = dbLots.Select(l => new DemoLot
            {
                Id = l.Id,
                OperationId = l.OperationId,
                LotNo = l.LotNo,
                Quantity = l.Quantity,
                DurationMinutes = l.DurationMinutes,
            }).ToList(),
            LotProgress = dbProgress.ToDictionary(
                p => p.LotId,
                p => new DemoLotProgress { LotId = p.LotId, ActualStart = p.ActualStart, ActualEnd = p.ActualEnd }),
            Versions = versions,
            Placements = placements,
            NextUnavailabilityId = dbUnavails.Count > 0 ? dbUnavails.Max(u => u.Id) + 1 : 1,
            NextOrderId = dbOrders.Count > 0 ? dbOrders.Max(o => o.Id) + 1 : 1,
            NextOperationId = dbOps.Count > 0 ? dbOps.Max(o => o.Id) + 1 : 1,
            NextLotId = dbLots.Count > 0 ? dbLots.Max(l => l.Id) + 1 : 1,
            NextVersionId = nextVersionId,
            NextPlacementId = placements.Count > 0 ? placements.Max(p => p.Id) + 1 : 1,
        };
    }

    private DemoState BuildDefaultPlant()
    {
        string timeZone = EffectiveTimeZone();
        DateTimeOffset now = new(_timeProvider.GetUtcNow().UtcDateTime.Ticks - (_timeProvider.GetUtcNow().UtcDateTime.Ticks % TimeSpan.TicksPerMinute), TimeSpan.Zero);
        DateOnly today = PlantTime.DateOf(now, timeZone);

        // Start scheduling from the next Monday (or today if weekday).
        DateOnly startDay = today;
        while (startDay.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            startDay = startDay.AddDays(1);
        }

        DateTimeOffset scheduleStart = PlantTime.LocalToUtc(startDay.ToDateTime(new TimeOnly(6, 0)), timeZone);

        List<DemoResourceType> resourceTypes =
        [
            new(1, "Extrusion line", ResourceKind.Machine),
            new(2, "Building machine", ResourceKind.Machine),
            new(3, "Curing press", ResourceKind.Machine),
            new(4, "Inspection station", ResourceKind.Machine),
        ];

        List<DemoResource> resources =
        [
            new(1, "Extruder 1", 1, 1, true),
            new(2, "Extruder 2", 1, 1, true),
            new(3, "Builder 1", 2, 1, true),
            new(4, "Builder 2", 2, 1, true),
            new(5, "Press 1", 3, 1, true),
            new(6, "Press 2", 3, 1, true),
            new(7, "Press 3", 3, 1, true),
            new(8, "Inspection 1", 4, 1, true),
        ];

        List<DemoShift> shifts = [];
        foreach (DayOfWeek day in new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday })
        {
            shifts.Add(new(day, 0, 480));
            shifts.Add(new(day, 480, 960));
            shifts.Add(new(day, 960, 1440));
        }

        List<DemoProduct> products =
        [
            new(1, "TS-205-55R16", "Touring All-Season 205/55R16", "91V"),
            new(2, "SP-225-45R17", "Sport Performance 225/45R17", "94Y"),
            new(3, "AT-265-70R17", "All-Terrain SUV 265/70R17", "115T"),
        ];

        Dictionary<int, DemoRouting> routings = new()
        {
            [1] = new(
                [
                    new(1, 1, 20, 2, 1),
                    new(2, 2, 15, 3, 1),
                    new(3, 3, 30, 12, 2),
                    new(4, 4, 0, 1, 1),
                ],
                [new(1, 2, 0), new(2, 3, 60), new(3, 4, 15)]),
            [2] = new(
                [
                    new(1, 1, 25, 2, 1),
                    new(2, 2, 20, 4, 1),
                    new(3, 3, 35, 14, 2),
                    new(4, 4, 0, 1, 1),
                ],
                [new(1, 2, 0), new(2, 3, 90), new(3, 4, 15)]),
            [3] = new(
                [
                    new(1, 1, 30, 3, 1),
                    new(2, 2, 25, 4, 1),
                    new(3, 3, 40, 16, 2),
                    new(4, 4, 0, 2, 1),
                ],
                [new(1, 2, 0), new(2, 3, 120), new(3, 4, 30)]),
        };

        List<DemoUnavailability> unavailabilities =
        [
            new()
            {
                Id = 1,
                ResourceId = 6,
                Kind = UnavailabilityKind.Planned,
                Start = scheduleStart.AddDays(1).AddHours(2),
                End = scheduleStart.AddDays(1).AddHours(6),
                Reason = "Quarterly press calibration",
            },
        ];

        DemoState state = new()
        {
            ResourceTypes = resourceTypes,
            Resources = resources,
            Calendar = new DemoCalendar(1, "Plant Default", true, timeZone, shifts),
            Holidays = [],
            Products = products,
            Routings = routings,
            Unavailabilities = unavailabilities,
            Orders = [],
            Operations = [],
            OperationDependencies = [],
            Lots = [],
            LotProgress = [],
            Versions = [new DemoScheduleVersion { Id = DemoState.LiveVersionId, Name = "Live", IsLive = true }],
            Placements = [],
            NextUnavailabilityId = 2,
            NextOrderId = 1,
            NextOperationId = 1,
            NextLotId = 1,
            NextVersionId = 2,
            NextPlacementId = 1,
        };

        (string orderNo, string customer, int productId, int qty, int dueDays, OrderPriority priority, bool schedule)[] seeds =
        [
            ("DEMO-1001", "Northline Motors", 1, 80, 4, OrderPriority.High, true),
            ("DEMO-1002", "Crestview Auto", 2, 60, 6, OrderPriority.Normal, true),
            ("DEMO-1003", "Summit Fleet", 3, 48, 8, OrderPriority.Normal, true),
            ("DEMO-1004", "Harbor Tires", 1, 100, 10, OrderPriority.Low, true),
            ("DEMO-1005", "Redwood Rentals", 2, 50, 5, OrderPriority.High, false),
        ];

        foreach ((string orderNo, string customer, int productId, int qty, int dueDays, OrderPriority priority, bool schedule) in seeds)
        {
            int orderId = state.NextOrderId++;
            state.Orders.Add(new DemoOrder
            {
                Id = orderId,
                OrderNo = orderNo,
                CustomerName = customer,
                ProductId = productId,
                Quantity = qty,
                DueDate = today.AddDays(dueDays),
                Priority = priority,
                CreatedAt = now.AddHours(-6),
            });

            DemoRouting routing = state.Routings[productId];
            Dictionary<int, int> opBySeq = [];
            List<int> lotIds = [];
            foreach (DemoRoutingStage stage in routing.Stages.OrderBy(s => s.SequenceNo))
            {
                int opId = state.NextOperationId++;
                opBySeq[stage.SequenceNo] = opId;
                state.Operations.Add(new DemoOperation
                {
                    Id = opId,
                    OrderId = orderId,
                    SequenceNo = stage.SequenceNo,
                    ResourceTypeId = stage.ResourceTypeId,
                    Quantity = qty,
                    SetupMinutes = stage.SetupMinutes,
                    CycleMinutes = stage.CycleMinutes,
                    UnitsPerCycle = stage.UnitsPerCycle,
                });

                int lotId = state.NextLotId++;
                lotIds.Add(lotId);
                state.Lots.Add(new DemoLot
                {
                    Id = lotId,
                    OperationId = opId,
                    LotNo = 1,
                    Quantity = qty,
                    DurationMinutes = checked((int)LotDuration.Minutes(stage.SetupMinutes, stage.CycleMinutes, stage.UnitsPerCycle, qty)),
                });
            }

            foreach (DemoRoutingDependency dep in routing.Dependencies)
            {
                state.OperationDependencies.Add(new DemoOperationDependency(
                    orderId,
                    opBySeq[dep.PredecessorSequenceNo],
                    opBySeq[dep.SuccessorSequenceNo],
                    dep.MinLagMinutes));
            }

            if (schedule)
            {
                ScheduleSnapshot snapshot = state.BuildSnapshot(DemoState.LiveVersionId);
                OrderProposal proposal = ScheduleOrderAsap.Propose(snapshot, new OrderProposalRequest(lotIds, scheduleStart, TimeSpan.FromDays(60)));
                if (proposal.LotWithoutSlot is null && proposal.Violations.Count == 0)
                {
                    foreach (ProposedPlacement planned in proposal.Placements)
                    {
                        state.Placements.Add(new DemoPlacement
                        {
                            Id = state.NextPlacementId++,
                            VersionId = DemoState.LiveVersionId,
                            LotId = planned.LotId,
                            ResourceId = planned.ResourceId,
                            PlannedStart = planned.PlannedStart,
                            PlannedEnd = planned.PlannedEnd,
                        });
                    }
                }
            }
        }

        return state;
    }
}
