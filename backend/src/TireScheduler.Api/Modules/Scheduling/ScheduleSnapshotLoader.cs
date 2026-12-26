using Microsoft.EntityFrameworkCore;
using TireScheduler.Api.Modules.MasterData;
using TireScheduler.Api.Modules.MasterData.Machines;
using TireScheduler.Api.Modules.Orders;
using TireScheduler.Engine;

namespace TireScheduler.Api.Modules.Scheduling;

// Builds the engine snapshot of one version from the owning modules. Only the engine
// converts plant-local shift times.
internal sealed class ScheduleSnapshotLoader(
    SchedulingDbContext context,
    IMasterDataReader masterData,
    EngineWorkingTimeLoader workingTimeLoader,
    IOrderReader orders,
    ILotProgressStates lotProgress)
{
    // Enough to check a lot of the order on the resource.
    public Task<ScheduleSnapshot> ForOrderOnResourceAsync(int versionId, OrderSchedulingFacts order, int resourceId, CancellationToken cancellationToken) =>
        LoadAsync(versionId, new OrdersOnResources { ResourceIds = [resourceId], Orders = [order] }, cancellationToken);

    // Enough to search a lot of the order on every resource of its type (EarliestSlot). Resources
    // are loaded whole, so a given resource of another type is in the snapshot without its
    // placements and unavailabilities, which no check reads, because R1 rejects every start on it.
    public async Task<ScheduleSnapshot> ForOrderOnResourceTypeAsync(int versionId, OrderSchedulingFacts order, int resourceTypeId, CancellationToken cancellationToken)
    {
        IReadOnlyList<ResourceResponse> resourcesOfType = await masterData.ListResourcesAsync(resourceTypeId, isActive: null, cancellationToken);
        return await LoadAsync(versionId, new OrdersOnResources { ResourceIds = [.. resourcesOfType.Select(resource => resource.Id)], Orders = [order] }, cancellationToken);
    }

    // Enough to propose every lot of the order (ScheduleOrderAsap): every resource of each of its
    // lots' types, for the same reason as ForOrderOnResourceTypeAsync.
    public async Task<ScheduleSnapshot> ForOrderAsync(int versionId, OrderSchedulingFacts order, CancellationToken cancellationToken) =>
        await LoadAsync(versionId, new OrdersOnResources { ResourceIds = await ResourceIdsOfLotTypesAsync(order, cancellationToken), Orders = [order] }, cancellationToken);

    // The resources a proposal of the order may use, active or not, in ascending id order.
    public async Task<IReadOnlyList<int>> ResourceIdsOfLotTypesAsync(OrderSchedulingFacts order, CancellationToken cancellationToken)
    {
        List<int> resourceIds = [];
        foreach (int resourceTypeId in order.Lots.Select(lot => lot.ResourceTypeId).Distinct())
        {
            resourceIds.AddRange((await masterData.ListResourcesAsync(resourceTypeId, isActive: null, cancellationToken)).Select(resource => resource.Id));
        }

        return [.. resourceIds.Order()];
    }

    // Every placement of the version with the orders of their lots, for the rules that look at the
    // whole version (FindConflicts, RecomputeEnds).
    public Task<ScheduleSnapshot> ForVersionAsync(int versionId, CancellationToken cancellationToken) =>
        LoadAsync(versionId, scope: null, cancellationToken);

    // Loads version-independent plant data (working time, resources, unavailabilities) once so
    // callers comparing or publishing versions can build multiple snapshots without redundant queries.
    public async Task<SharedPlantSnapshotData> LoadSharedPlantDataAsync(CancellationToken cancellationToken)
    {
        List<SnapshotUnavailability> unavailabilities = await context.Unavailabilities
            .Select(unavailability => new SnapshotUnavailability(unavailability.Id, unavailability.ResourceId, unavailability.StartsAt, unavailability.EndsAt))
            .ToListAsync(cancellationToken);
        EngineWorkingTime workingTime = await workingTimeLoader.LoadAsync(cancellationToken);
        IReadOnlyList<ResourceResponse> resources = await masterData.ListResourcesAsync(resourceTypeId: null, isActive: null, cancellationToken);
        return new SharedPlantSnapshotData(workingTime, resources, unavailabilities);
    }

    public static ScheduleSnapshot BuildFromPreloaded(
        SharedPlantSnapshotData plant,
        IReadOnlyList<OrderDetails> allOrders,
        IReadOnlyDictionary<int, StartedLotState> startedLots,
        IReadOnlyList<Placement> placements)
    {
        List<SnapshotLot> lots = [];
        List<StageDependency> dependencies = [];
        foreach (OrderDetails order in allOrders)
        {
            bool isCancelled = order.Order.CancelledAt is not null;
            Dictionary<int, int> opIdBySequence = order.Operations.ToDictionary(op => op.SequenceNo, op => op.Id);
            foreach (OperationDetails operation in order.Operations)
            {
                foreach (LotDetails lot in operation.Lots)
                {
                    lots.Add(new SnapshotLot(
                        lot.Id,
                        operation.Id,
                        operation.SequenceNo,
                        lot.DurationMinutes,
                        operation.ResourceType.Id,
                        ProgressOf(startedLots, lot.Id),
                        isCancelled));
                }
            }

            foreach (OperationDependencyResponse dep in order.Dependencies)
            {
                if (opIdBySequence.TryGetValue(dep.PredecessorSequenceNo, out int predOpId)
                    && opIdBySequence.TryGetValue(dep.SuccessorSequenceNo, out int succOpId))
                {
                    dependencies.Add(new StageDependency(predOpId, succOpId, dep.MinLagMinutes));
                }
            }
        }

        return new ScheduleSnapshot(
            plant.WorkingTime.TimeZoneId,
            plant.WorkingTime.Calendars,
            plant.WorkingTime.Holidays,
            [.. plant.Resources.Select(resource => new SnapshotResource(resource.Id, resource.Name, resource.ResourceType.Id, resource.Calendar.Id, resource.IsActive))],
            plant.Unavailabilities,
            lots,
            dependencies,
            [.. placements.Select(placement => new SnapshotPlacement(placement.Id, placement.LotId, placement.ResourceId, placement.PlannedStart, placement.PlannedEnd))]);
    }

    // The rows each rule reads, so a scope that leaves one out is visible here and not only as a
    // rule that quietly sees less: R2 the placements on the scoped resources and R3 their
    // unavailabilities; R4 the lots, dependencies and placements of the scoped orders, whose
    // dependencies link only their own lots; R8 the progress of those lots; R1 and R6 every
    // resource and calendar, which are always loaded whole. A scope holds placements of other
    // orders' lots without those lots, so it serves only checks of its own orders' lots (Validate,
    // ValidateRemoval); the rules over every placement get the whole version (scope null), whose
    // orders come from the same placement rows, so every placed lot is in the snapshot.
    private async Task<ScheduleSnapshot> LoadAsync(int versionId, OrdersOnResources? scope, CancellationToken cancellationToken)
    {
        IQueryable<Placement> placements = context.Placements.Where(placement => placement.VersionId == versionId);
        IQueryable<Unavailability> unavailabilities = context.Unavailabilities;
        if (scope is not null)
        {
            int[] lotIdsOfScope = scope.Orders.SelectMany(order => order.Lots).Select(lot => lot.Id).ToArray();
            placements = placements.Where(placement => scope.ResourceIds.Contains(placement.ResourceId) || lotIdsOfScope.Contains(placement.LotId));
            unavailabilities = unavailabilities.Where(unavailability => scope.ResourceIds.Contains(unavailability.ResourceId));
        }

        List<SnapshotPlacement> snapshotPlacements = await placements
            .Select(placement => new SnapshotPlacement(placement.Id, placement.LotId, placement.ResourceId, placement.PlannedStart, placement.PlannedEnd))
            .ToListAsync(cancellationToken);
        IReadOnlyList<OrderSchedulingFacts> ordersInSnapshot = scope?.Orders
            ?? await orders.ListSchedulingFactsOfLotsAsync(snapshotPlacements.Select(placement => placement.LotId).ToArray(), cancellationToken);
        int[] lotIdsInSnapshot = ordersInSnapshot.SelectMany(order => order.Lots).Select(lot => lot.Id).ToArray();
        List<SnapshotUnavailability> snapshotUnavailabilities = await unavailabilities
            .Select(unavailability => new SnapshotUnavailability(unavailability.Id, unavailability.ResourceId, unavailability.StartsAt, unavailability.EndsAt))
            .ToListAsync(cancellationToken);
        IReadOnlyDictionary<int, StartedLotState> startedLots = await lotProgress.StartedLotsAsync(lotIdsInSnapshot, cancellationToken);
        EngineWorkingTime workingTime = await workingTimeLoader.LoadAsync(cancellationToken);
        IReadOnlyList<ResourceResponse> resources = await masterData.ListResourcesAsync(resourceTypeId: null, isActive: null, cancellationToken);

        return new ScheduleSnapshot(
            workingTime.TimeZoneId,
            workingTime.Calendars,
            workingTime.Holidays,
            [.. resources.Select(resource => new SnapshotResource(resource.Id, resource.Name, resource.ResourceType.Id, resource.Calendar.Id, resource.IsActive))],
            snapshotUnavailabilities,
            [.. ordersInSnapshot.SelectMany(order => order.Lots.Select(lot => new SnapshotLot(
                lot.Id,
                lot.OperationId,
                lot.SequenceNo,
                lot.DurationMinutes,
                lot.ResourceTypeId,
                ProgressOf(startedLots, lot.Id),
                order.IsCancelled)))],
            [.. ordersInSnapshot.SelectMany(order => order.Dependencies).Select(dependency => new StageDependency(dependency.PredecessorOperationId, dependency.SuccessorOperationId, dependency.MinLagMinutes))],
            snapshotPlacements);
    }

    private static LotProgressState ProgressOf(IReadOnlyDictionary<int, StartedLotState> startedLots, int lotId) =>
        !startedLots.TryGetValue(lotId, out StartedLotState state) ? LotProgressState.NotStarted
        : state == StartedLotState.Completed ? LotProgressState.Completed
        : LotProgressState.InProgress;

    // The orders are passed whole, not as ids, because a placement command has already read them
    // under the order lock.
    private sealed record OrdersOnResources
    {
        public required IReadOnlyCollection<int> ResourceIds { get; init; }

        public required IReadOnlyList<OrderSchedulingFacts> Orders { get; init; }
    }
}

internal sealed record SharedPlantSnapshotData(
    EngineWorkingTime WorkingTime,
    IReadOnlyList<ResourceResponse> Resources,
    IReadOnlyList<SnapshotUnavailability> Unavailabilities);
