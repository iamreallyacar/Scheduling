using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using TireScheduler.Api.Database;
using TireScheduler.Api.Modules.Auth;
using TireScheduler.Api.Modules.MasterData;
using TireScheduler.Api.Modules.MasterData.Calendars;
using TireScheduler.Api.Modules.MasterData.Machines;
using TireScheduler.Api.Modules.MasterData.Products;
using TireScheduler.Api.Modules.MasterData.Routings;
using TireScheduler.Api.Modules.Orders;
using TireScheduler.Api.Modules.Progress;
using TireScheduler.Api.Modules.Scheduling;
using TireScheduler.Api.Security;
using TireScheduler.Engine;
using UnavailabilityKind = TireScheduler.Api.Modules.Scheduling.UnavailabilityKind;

namespace TireScheduler.Api.Demo;

// Builds and caches a single in-memory SQLite template database (copied from PostgreSQL if seeded,
// or populated with a built-in fallback plant) and clones it in ~2ms per visitor via BackupDatabase.
internal sealed class DemoPlantTemplate : IDisposable
{
    public const int DemoUserId = 1;
    public const string DemoUserEmail = "demo@tire-scheduler.local";
    public const string DemoUserName = "Demo Planner";

    private static readonly Action<ILogger, Exception?> LogFallbackWarning = LoggerMessage.Define(
        LogLevel.Warning,
        new EventId(1, "DemoTemplateFallback"),
        "Failed to load demo plant snapshot from PostgreSQL; using built-in fallback plant for this session.");

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly DemoOptions _options;
    private readonly PlantOptions _plantOptions;
    private readonly ILogger<DemoPlantTemplate>? _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private SqliteConnection? _templateConnection;
    private DateOnly? _fallbackAnchoredDate;

    public DemoPlantTemplate(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        IOptions<DemoOptions> options,
        IOptions<PlantOptions> plantOptions,
        ILogger<DemoPlantTemplate>? logger = null)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _options = options.Value;
        _plantOptions = plantOptions.Value;
        _logger = logger;
    }

    public async Task<SqliteConnection> CreateFreshConnectionAsync(CancellationToken cancellationToken)
    {
        SqliteConnection destination = new("Data Source=:memory:");
        destination.Open();

        try
        {
            await _lock.WaitAsync(cancellationToken);
            try
            {
                string tz = EffectiveTimeZone();
                DateOnly today = PlantTime.DateOf(_timeProvider.GetUtcNow(), tz);
                if (_templateConnection is not null && (_fallbackAnchoredDate is null || _fallbackAnchoredDate == today))
                {
                    _templateConnection.BackupDatabase(destination);
                    return destination;
                }

                (SqliteConnection built, bool cacheable, bool isFallback) = await BuildTemplateConnectionAsync(today, cancellationToken);
                if (cacheable)
                {
                    _templateConnection?.Dispose();
                    _templateConnection = built;
                    _fallbackAnchoredDate = isFallback ? today : null;
                    _templateConnection.BackupDatabase(destination);
                    return destination;
                }

                using (built)
                {
                    built.BackupDatabase(destination);
                }

                return destination;
            }
            finally
            {
                _lock.Release();
            }
        }
        catch
        {
            destination.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        _templateConnection?.Dispose();
        _templateConnection = null;
        _lock.Dispose();
    }

    private string EffectiveTimeZone() =>
        !string.IsNullOrWhiteSpace(_plantOptions.TimeZone) ? _plantOptions.TimeZone : _options.TimeZone;

    private async Task<(SqliteConnection Connection, bool Cacheable, bool IsFallback)> BuildTemplateConnectionAsync(
        DateOnly today,
        CancellationToken cancellationToken)
    {
        SqliteConnection conn = new("Data Source=:memory:");
        conn.Open();
        try
        {
            await CreateAllModuleTablesAsync(conn);
            await SeedDemoPlannerUserAsync(conn, cancellationToken);

            try
            {
                if (await TryCopyFromPostgresAsync(conn, cancellationToken))
                {
                    return (conn, Cacheable: true, IsFallback: false);
                }
            }
            catch (Exception ex)
            {
                if (_logger is not null)
                {
                    LogFallbackWarning(_logger, ex);
                }

                await SeedFallbackPlantAsync(conn, today, cancellationToken);
                return (conn, Cacheable: false, IsFallback: true);
            }

            await SeedFallbackPlantAsync(conn, today, cancellationToken);
            return (conn, Cacheable: true, IsFallback: true);
        }
        catch
        {
            conn.Dispose();
            throw;
        }
    }

    private async Task CreateAllModuleTablesAsync(SqliteConnection conn)
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SchedulerDatabaseSession>().UseSqlite(conn);

        CreateTables(scope.ServiceProvider.GetRequiredService<AuthDbContext>());
        CreateTables(scope.ServiceProvider.GetRequiredService<MasterDataDbContext>());
        CreateTables(scope.ServiceProvider.GetRequiredService<OrdersDbContext>());
        CreateTables(scope.ServiceProvider.GetRequiredService<SchedulingDbContext>());
        CreateTables(scope.ServiceProvider.GetRequiredService<ProgressDbContext>());
    }

    private static void CreateTables(DbContext context)
    {
        IRelationalDatabaseCreator creator = context.GetService<IRelationalDatabaseCreator>();
        creator.CreateTables();
    }

    private async Task SeedDemoPlannerUserAsync(SqliteConnection conn, CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SchedulerDatabaseSession>().UseSqlite(conn);
        AuthDbContext authDb = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        authDb.Users.Add(new User
        {
            Id = DemoUserId,
            UserName = DemoUserEmail,
            NormalizedUserName = DemoUserEmail.ToUpperInvariant(),
            Email = DemoUserEmail,
            NormalizedEmail = DemoUserEmail.ToUpperInvariant(),
            EmailConfirmed = true,
            Name = DemoUserName,
            Role = UserRole.Planner,
            IsActive = true,
            SecurityStamp = "demo-sandbox-security-stamp",
            ConcurrencyStamp = "demo-sandbox-concurrency-stamp",
        });
        await authDb.SaveChangesAsync(cancellationToken);
    }

    private async Task<bool> TryCopyFromPostgresAsync(SqliteConnection targetConn, CancellationToken cancellationToken)
    {
        await using AsyncServiceScope pgScope = _scopeFactory.CreateAsyncScope();
        MasterDataDbContext pgMaster = pgScope.ServiceProvider.GetRequiredService<MasterDataDbContext>();
        List<ResourceType> dbTypes = await pgMaster.ResourceTypes.AsNoTracking().OrderBy(t => t.Id).ToListAsync(cancellationToken);
        List<Resource> dbResources = await pgMaster.Resources.AsNoTracking().OrderBy(r => r.Id).ToListAsync(cancellationToken);
        Calendar? dbCalendar = await pgMaster.Calendars.AsNoTracking().Include(c => c.Shifts).FirstOrDefaultAsync(c => c.IsPlantDefault, cancellationToken);

        if (dbTypes.Count == 0 || dbResources.Count == 0 || dbCalendar is null)
        {
            return false;
        }

        List<Holiday> dbHolidays = await pgMaster.Holidays.AsNoTracking().OrderBy(h => h.Date).ToListAsync(cancellationToken);
        List<Product> dbProducts = await pgMaster.Products.AsNoTracking().OrderBy(p => p.Id).ToListAsync(cancellationToken);
        List<RoutingStage> dbStages = await pgMaster.RoutingStages.AsNoTracking().OrderBy(s => s.Id).ToListAsync(cancellationToken);
        List<RoutingDependency> dbRoutingDeps = await pgMaster.RoutingDependencies.AsNoTracking().ToListAsync(cancellationToken);

        OrdersDbContext pgOrders = pgScope.ServiceProvider.GetRequiredService<OrdersDbContext>();
        List<Order> dbOrders = await pgOrders.Orders.AsNoTracking().Where(o => !o.IsDeleted).OrderBy(o => o.Id).ToListAsync(cancellationToken);
        List<Operation> dbOps = await pgOrders.Operations.AsNoTracking().OrderBy(o => o.Id).ToListAsync(cancellationToken);
        List<OperationDependency> dbOpDeps = await pgOrders.OperationDependencies.AsNoTracking().ToListAsync(cancellationToken);
        List<Lot> dbLots = await pgOrders.Lots.AsNoTracking().OrderBy(l => l.Id).ToListAsync(cancellationToken);

        SchedulingDbContext pgSched = pgScope.ServiceProvider.GetRequiredService<SchedulingDbContext>();
        List<Unavailability> dbUnavails = await pgSched.Unavailabilities.AsNoTracking().OrderBy(u => u.Id).ToListAsync(cancellationToken);
        List<ScheduleVersion> dbVersions = await pgSched.ScheduleVersions.AsNoTracking().OrderBy(v => v.Id).ToListAsync(cancellationToken);
        List<Placement> dbPlacements = await pgSched.Placements.AsNoTracking().OrderBy(p => p.Id).ToListAsync(cancellationToken);

        ProgressDbContext pgProgress = pgScope.ServiceProvider.GetRequiredService<ProgressDbContext>();
        List<LotProgress> dbProgress = await pgProgress.LotProgress.AsNoTracking().ToListAsync(cancellationToken);

        await using AsyncServiceScope sqliteScope = _scopeFactory.CreateAsyncScope();
        sqliteScope.ServiceProvider.GetRequiredService<SchedulerDatabaseSession>().UseSqlite(targetConn);

        MasterDataDbContext sqMaster = sqliteScope.ServiceProvider.GetRequiredService<MasterDataDbContext>();
        sqMaster.ResourceTypes.AddRange(dbTypes);
        sqMaster.Calendars.Add(dbCalendar);
        sqMaster.Holidays.AddRange(dbHolidays);
        sqMaster.Products.AddRange(dbProducts);
        await sqMaster.SaveChangesAsync(cancellationToken);

        sqMaster.Resources.AddRange(dbResources);
        sqMaster.RoutingStages.AddRange(dbStages);
        await sqMaster.SaveChangesAsync(cancellationToken);

        sqMaster.RoutingDependencies.AddRange(dbRoutingDeps);
        await sqMaster.SaveChangesAsync(cancellationToken);

        OrdersDbContext sqOrders = sqliteScope.ServiceProvider.GetRequiredService<OrdersDbContext>();
        sqOrders.Orders.AddRange(dbOrders);
        await sqOrders.SaveChangesAsync(cancellationToken);

        sqOrders.Operations.AddRange(dbOps);
        await sqOrders.SaveChangesAsync(cancellationToken);

        sqOrders.OperationDependencies.AddRange(dbOpDeps);
        sqOrders.Lots.AddRange(dbLots);
        await sqOrders.SaveChangesAsync(cancellationToken);

        SchedulingDbContext sqSched = sqliteScope.ServiceProvider.GetRequiredService<SchedulingDbContext>();
        if (!dbVersions.Any(v => v.IsLive))
        {
            dbVersions.Insert(0, new ScheduleVersion { Name = "Live", IsLive = true });
        }

        sqSched.ScheduleVersions.AddRange(dbVersions);
        sqSched.Unavailabilities.AddRange(dbUnavails);
        await sqSched.SaveChangesAsync(cancellationToken);

        sqSched.Placements.AddRange(dbPlacements);
        await sqSched.SaveChangesAsync(cancellationToken);

        ProgressDbContext sqProgress = sqliteScope.ServiceProvider.GetRequiredService<ProgressDbContext>();
        sqProgress.LotProgress.AddRange(dbProgress);
        await sqProgress.SaveChangesAsync(cancellationToken);

        return true;
    }

    private async Task SeedFallbackPlantAsync(SqliteConnection targetConn, DateOnly today, CancellationToken cancellationToken)
    {
        string timeZone = EffectiveTimeZone();
        DateTimeOffset now = FloorToMinute(_timeProvider.GetUtcNow());

        DateOnly startDay = today;
        while (startDay.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            startDay = startDay.AddDays(1);
        }

        DateTimeOffset scheduleStart = PlantTime.LocalToUtc(startDay.ToDateTime(new TimeOnly(6, 0)), timeZone);

        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SchedulerDatabaseSession>().UseSqlite(targetConn);
        using IDisposable clockOverride = RequestTimeProvider.BeginOverride(now);

        MasterDataDbContext masterDb = scope.ServiceProvider.GetRequiredService<MasterDataDbContext>();
        ResourceType[] resourceTypes =
        [
            new() { Name = "Extrusion line", Kind = ResourceKind.Machine },
            new() { Name = "Building machine", Kind = ResourceKind.Machine },
            new() { Name = "Curing press", Kind = ResourceKind.Machine },
            new() { Name = "Inspection station", Kind = ResourceKind.Machine },
        ];
        masterDb.ResourceTypes.AddRange(resourceTypes);

        Calendar calendar = new() { Name = "Plant Default", IsPlantDefault = true };
        foreach (DayOfWeek day in new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday })
        {
            calendar.Shifts.Add(new CalendarShift { Weekday = day, StartMinuteOfDay = 0, EndMinuteOfDay = 480 });
            calendar.Shifts.Add(new CalendarShift { Weekday = day, StartMinuteOfDay = 480, EndMinuteOfDay = 960 });
            calendar.Shifts.Add(new CalendarShift { Weekday = day, StartMinuteOfDay = 960, EndMinuteOfDay = 1440 });
        }

        masterDb.Calendars.Add(calendar);

        Product[] products =
        [
            new() { Code = "TS-205-55R16", Name = "Touring All-Season 205/55R16", Spec = "91V" },
            new() { Code = "SP-225-45R17", Name = "Sport Performance 225/45R17", Spec = "94Y" },
            new() { Code = "AT-265-70R17", Name = "All-Terrain SUV 265/70R17", Spec = "115T" },
        ];
        masterDb.Products.AddRange(products);
        masterDb.SaveChanges();

        Resource[] resources =
        [
            new() { Name = "Extruder 1", ResourceTypeId = resourceTypes[0].Id, CalendarId = calendar.Id, IsActive = true },
            new() { Name = "Extruder 2", ResourceTypeId = resourceTypes[0].Id, CalendarId = calendar.Id, IsActive = true },
            new() { Name = "Builder 1", ResourceTypeId = resourceTypes[1].Id, CalendarId = calendar.Id, IsActive = true },
            new() { Name = "Builder 2", ResourceTypeId = resourceTypes[1].Id, CalendarId = calendar.Id, IsActive = true },
            new() { Name = "Press 1", ResourceTypeId = resourceTypes[2].Id, CalendarId = calendar.Id, IsActive = true },
            new() { Name = "Press 2", ResourceTypeId = resourceTypes[2].Id, CalendarId = calendar.Id, IsActive = true },
            new() { Name = "Press 3", ResourceTypeId = resourceTypes[2].Id, CalendarId = calendar.Id, IsActive = true },
            new() { Name = "Inspection 1", ResourceTypeId = resourceTypes[3].Id, CalendarId = calendar.Id, IsActive = true },
        ];
        masterDb.Resources.AddRange(resources);

        (int ProductId, (int Seq, int TypeId, int Setup, int Cycle, int Upc)[] Stages, (int Pred, int Succ, int Lag)[] Deps)[] routingDefs =
        [
            (products[0].Id, [(1, resourceTypes[0].Id, 20, 2, 1), (2, resourceTypes[1].Id, 15, 3, 1), (3, resourceTypes[2].Id, 30, 12, 2), (4, resourceTypes[3].Id, 0, 1, 1)], [(1, 2, 0), (2, 3, 60), (3, 4, 15)]),
            (products[1].Id, [(1, resourceTypes[0].Id, 25, 2, 1), (2, resourceTypes[1].Id, 20, 4, 1), (3, resourceTypes[2].Id, 35, 14, 2), (4, resourceTypes[3].Id, 0, 1, 1)], [(1, 2, 0), (2, 3, 90), (3, 4, 15)]),
            (products[2].Id, [(1, resourceTypes[0].Id, 30, 3, 1), (2, resourceTypes[1].Id, 25, 4, 1), (3, resourceTypes[2].Id, 40, 16, 2), (4, resourceTypes[3].Id, 0, 2, 1)], [(1, 2, 0), (2, 3, 120), (3, 4, 30)]),
        ];

        Dictionary<int, Dictionary<int, RoutingStage>> stagesByProduct = [];
        foreach ((int productId, var stageList, _) in routingDefs)
        {
            Dictionary<int, RoutingStage> bySeq = [];
            foreach ((int seq, int typeId, int setup, int cycle, int upc) in stageList)
            {
                RoutingStage stage = new()
                {
                    ProductId = productId,
                    SequenceNo = seq,
                    ResourceTypeId = typeId,
                    SetupMinutes = setup,
                    CycleMinutes = cycle,
                    UnitsPerCycle = upc,
                };
                masterDb.RoutingStages.Add(stage);
                bySeq[seq] = stage;
            }

            stagesByProduct[productId] = bySeq;
        }

        masterDb.SaveChanges();

        foreach ((int productId, _, var depList) in routingDefs)
        {
            Dictionary<int, RoutingStage> bySeq = stagesByProduct[productId];
            foreach ((int pred, int succ, int lag) in depList)
            {
                masterDb.RoutingDependencies.Add(new RoutingDependency
                {
                    ProductId = productId,
                    PredecessorStageId = bySeq[pred].Id,
                    SuccessorStageId = bySeq[succ].Id,
                    MinLagMinutes = lag,
                });
            }
        }

        masterDb.SaveChanges();

        SchedulingDbContext schedDb = scope.ServiceProvider.GetRequiredService<SchedulingDbContext>();
        ScheduleVersion liveVersion = new() { Name = "Live", IsLive = true };
        schedDb.ScheduleVersions.Add(liveVersion);
        schedDb.Unavailabilities.Add(new Unavailability
        {
            ResourceId = resources[5].Id,
            Kind = UnavailabilityKind.Planned,
            StartsAt = scheduleStart.AddDays(1).AddHours(2),
            EndsAt = scheduleStart.AddDays(1).AddHours(6),
            Reason = "Quarterly press calibration",
        });
        schedDb.SaveChanges();

        OrdersDbContext ordersDb = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();
        IOrderReader orderReader = scope.ServiceProvider.GetRequiredService<IOrderReader>();
        ScheduleSnapshotLoader snapshotLoader = scope.ServiceProvider.GetRequiredService<ScheduleSnapshotLoader>();

        (string orderNo, string customer, int productId, int qty, int dueDays, OrderPriority priority, bool schedule)[] seeds =
        [
            ("DEMO-1001", "Northline Motors", products[0].Id, 80, 4, OrderPriority.High, true),
            ("DEMO-1002", "Crestview Auto", products[1].Id, 60, 6, OrderPriority.Normal, true),
            ("DEMO-1003", "Summit Fleet", products[2].Id, 48, 8, OrderPriority.Normal, true),
            ("DEMO-1004", "Harbor Tires", products[0].Id, 100, 10, OrderPriority.Low, true),
            ("DEMO-1005", "Redwood Rentals", products[1].Id, 50, 5, OrderPriority.High, false),
        ];

        foreach ((string orderNo, string customer, int productId, int qty, int dueDays, OrderPriority priority, bool schedule) in seeds)
        {
            Order order = new()
            {
                OrderNo = orderNo,
                CustomerName = customer,
                ProductId = productId,
                Quantity = qty,
                DueDate = today.AddDays(dueDays),
                Priority = priority,
                CreatedAt = now.AddHours(-6),
            };
            ordersDb.Orders.Add(order);
            ordersDb.SaveChanges();

            (_, var stageList, var depList) = routingDefs.First(d => d.ProductId == productId);
            Dictionary<int, Operation> opBySeq = [];
            List<int> lotIds = [];
            foreach ((int seq, int typeId, int setup, int cycle, int upc) in stageList)
            {
                Operation op = new()
                {
                    OrderId = order.Id,
                    SequenceNo = seq,
                    ResourceTypeId = typeId,
                    Quantity = qty,
                    SetupMinutes = setup,
                    CycleMinutes = cycle,
                    UnitsPerCycle = upc,
                };
                ordersDb.Operations.Add(op);
                opBySeq[seq] = op;
            }

            ordersDb.SaveChanges();

            foreach ((int seq, int _, int setup, int cycle, int upc) in stageList)
            {
                Lot lot = new()
                {
                    OperationId = opBySeq[seq].Id,
                    LotNo = 1,
                    Quantity = qty,
                    DurationMinutes = checked((int)LotDuration.Minutes(setup, cycle, upc, qty)),
                };
                ordersDb.Lots.Add(lot);
            }

            foreach ((int pred, int succ, int lag) in depList)
            {
                ordersDb.OperationDependencies.Add(new OperationDependency
                {
                    OrderId = order.Id,
                    PredecessorOperationId = opBySeq[pred].Id,
                    SuccessorOperationId = opBySeq[succ].Id,
                    MinLagMinutes = lag,
                });
            }

            ordersDb.SaveChanges();

            lotIds.AddRange(ordersDb.Lots
                .AsNoTracking()
                .Where(l => opBySeq.Values.Select(o => o.Id).Contains(l.OperationId))
                .OrderBy(l => l.Id)
                .Select(l => l.Id));

            if (schedule)
            {
                OrderSchedulingFacts orderFacts = (await orderReader.FindSchedulingFactsAsync(order.Id, cancellationToken))!;
                ScheduleSnapshot snapshot = await snapshotLoader.ForOrderAsync(liveVersion.Id, orderFacts, cancellationToken);
                OrderProposal proposal = ScheduleOrderAsap.Propose(snapshot, new OrderProposalRequest(lotIds, scheduleStart, TimeSpan.FromDays(60)));
                if (proposal.LotWithoutSlot is null && proposal.Violations.Count == 0)
                {
                    foreach (ProposedPlacement planned in proposal.Placements)
                    {
                        schedDb.Placements.Add(new Placement
                        {
                            VersionId = liveVersion.Id,
                            LotId = planned.LotId,
                            ResourceId = planned.ResourceId,
                            PlannedStart = planned.PlannedStart,
                            PlannedEnd = planned.PlannedEnd,
                        });
                    }

                    await schedDb.SaveChangesAsync(cancellationToken);
                }
            }
        }
    }

    internal static DateTimeOffset FloorToMinute(DateTimeOffset utc)
    {
        DateTimeOffset u = utc.ToUniversalTime();
        return new DateTimeOffset(u.Ticks - (u.Ticks % TimeSpan.TicksPerMinute), TimeSpan.Zero);
    }

    internal static DateTimeOffset CeilToMinute(DateTimeOffset utc)
    {
        DateTimeOffset u = utc.ToUniversalTime();
        long rem = u.Ticks % TimeSpan.TicksPerMinute;
        return rem == 0 ? u : new DateTimeOffset(u.Ticks - rem + TimeSpan.TicksPerMinute, TimeSpan.Zero);
    }
}
