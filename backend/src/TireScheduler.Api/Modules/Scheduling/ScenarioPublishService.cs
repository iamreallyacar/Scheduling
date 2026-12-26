using Microsoft.EntityFrameworkCore;
using TireScheduler.Api.Database;
using TireScheduler.Api.Errors;
using TireScheduler.Api.Modules.MasterData;
using TireScheduler.Api.Modules.Orders;
using TireScheduler.Engine;

namespace TireScheduler.Api.Modules.Scheduling;

// Atomically publishes a scenario to live under exclusive row locks.
internal sealed class ScenarioPublishService(
    SchedulingDbContext context,
    ScheduleVersions versions,
    ScheduleSnapshotLoader snapshots,
    IOrderReader orders,
    IOrderLocks orderLocks,
    IMasterDataLocks masterDataLocks,
    ILotProgressStates lotProgress,
    RequestTransaction requestTransaction)
{
    public async Task<PublishScheduleVersionResponse> PublishAsync(string versionPath, PublishScheduleVersionRequest request, CancellationToken cancellationToken)
    {
        ScheduleVersion scenarioBeforeLock = await ScenarioDiffService.FindScenarioAsync(
            context,
            versions,
            versionPath,
            "The live schedule version cannot be published to itself.",
            cancellationToken);
        int liveVersionId = await versions.LiveVersionIdAsync(cancellationToken);

        await using OpenTransaction transaction = await requestTransaction.BeginAsync(context, cancellationToken);
        // Lock hierarchy: Resources (asc) -> Orders (asc) -> ScheduleVersions (asc).
        await masterDataLocks.LockEveryResourceAsync(cancellationToken);
        await orderLocks.LockEveryOrderAsync(cancellationToken);
        foreach (int versionIdToLock in new[] { liveVersionId, scenarioBeforeLock.Id }.Order())
        {
            await context.LockRowAsync<ScheduleVersion>(versionIdToLock, cancellationToken);
        }

        ScheduleVersion? scenarioVersion = await context.ScheduleVersions
            .SingleOrDefaultAsync(version => version.Id == scenarioBeforeLock.Id, cancellationToken);
        if (scenarioVersion is null)
        {
            throw ApiProblemException.NotFound("This schedule version");
        }

        List<Placement> livePlacements = await context.Placements
            .Where(placement => placement.VersionId == liveVersionId)
            .ToListAsync(cancellationToken);
        List<Placement> scenarioPlacements = await context.Placements
            .AsNoTracking()
            .Where(placement => placement.VersionId == scenarioVersion.Id)
            .ToListAsync(cancellationToken);

        IReadOnlyList<OrderDetails> allOrders = await orders.ListAllDetailsAsync(cancellationToken);
        int[] allLotIds = [.. allOrders.SelectMany(order => order.Operations).SelectMany(op => op.Lots).Select(lot => lot.Id)];
        IReadOnlyDictionary<int, StartedLotState> startedLots = await lotProgress.StartedLotsAsync(allLotIds, cancellationToken);

        string currentLiveFingerprint = ScenarioFingerprint.Compute(livePlacements, startedLots);
        if (!string.Equals(currentLiveFingerprint, request.LiveFingerprint.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw ApiProblemException.Rejected(
                StatusCodes.Status409Conflict,
                ProblemCodes.PublishStale,
                "The live schedule changed since this diff was reviewed. Refresh the diff and review again before publishing.");
        }

        SharedPlantSnapshotData plantData = await snapshots.LoadSharedPlantDataAsync(cancellationToken);
        ScheduleSnapshot scenarioSnapshot = ScheduleSnapshotLoader.BuildFromPreloaded(plantData, allOrders, startedLots, scenarioPlacements);
        IReadOnlyList<PlacementConflict> scenarioConflicts = PlacementRules.FindConflicts(scenarioSnapshot);
        Dictionary<int, Placement> liveByLot = livePlacements.ToDictionary(p => p.LotId);
        Dictionary<int, Placement> scenarioByLot = scenarioPlacements.ToDictionary(p => p.LotId);
        int startedMismatchCount = CountStartedLotMismatches(liveByLot, scenarioByLot, startedLots);
        HashSet<int> activeLotIds =
        [
            .. allOrders
                .Where(order => order.Order.CancelledAt is null)
                .SelectMany(order => order.Operations)
                .SelectMany(op => op.Lots)
                .Select(lot => lot.Id),
        ];
        int invalidLotCount = scenarioPlacements.Count(p => !activeLotIds.Contains(p.LotId) && !startedLots.ContainsKey(p.LotId));

        if (scenarioConflicts.Count > 0 || startedMismatchCount > 0 || invalidLotCount > 0)
        {
            throw ApiProblemException.Rejected(
                StatusCodes.Status422UnprocessableEntity,
                ProblemCodes.PublishBlocked,
                "This scenario cannot be published while it has unresolved conflicts or alters started/cancelled lots.",
                new Dictionary<string, object>
                {
                    ["conflictCount"] = scenarioConflicts.Count,
                    ["startedLotMismatchCount"] = startedMismatchCount,
                    ["invalidLotCount"] = invalidLotCount,
                });
        }

        int addedCount = 0;
        int removedCount = 0;
        int movedCount = 0;
        List<Placement> resultingLivePlacements = [];

        foreach (Placement livePlacement in livePlacements)
        {
            if (startedLots.ContainsKey(livePlacement.LotId))
            {
                resultingLivePlacements.Add(livePlacement);
                continue;
            }

            if (scenarioByLot.TryGetValue(livePlacement.LotId, out Placement? scenarioPlacement))
            {
                if (!ScenarioDiffService.SameSlot(livePlacement, scenarioPlacement))
                {
                    livePlacement.ResourceId = scenarioPlacement.ResourceId;
                    livePlacement.PlannedStart = scenarioPlacement.PlannedStart;
                    livePlacement.PlannedEnd = scenarioPlacement.PlannedEnd;
                    movedCount++;
                }

                resultingLivePlacements.Add(livePlacement);
            }
            else
            {
                context.Placements.Remove(livePlacement);
                removedCount++;
            }
        }

        foreach (Placement scenarioPlacement in scenarioPlacements)
        {
            if (startedLots.ContainsKey(scenarioPlacement.LotId) || liveByLot.ContainsKey(scenarioPlacement.LotId))
            {
                continue;
            }

            Placement added = new()
            {
                VersionId = liveVersionId,
                LotId = scenarioPlacement.LotId,
                ResourceId = scenarioPlacement.ResourceId,
                PlannedStart = scenarioPlacement.PlannedStart,
                PlannedEnd = scenarioPlacement.PlannedEnd,
            };
            context.Placements.Add(added);
            resultingLivePlacements.Add(added);
            addedCount++;
        }

        await context.SaveChangesAsync(cancellationToken);

        string publishedName = scenarioVersion.Name;
        int publishedId = scenarioVersion.Id;
        if (request.DeleteScenarioAfterPublish)
        {
            context.ScheduleVersions.Remove(scenarioVersion);
            await context.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return new PublishScheduleVersionResponse
        {
            PublishedVersionId = publishedId,
            PublishedVersionName = publishedName,
            ScenarioDeleted = request.DeleteScenarioAfterPublish,
            AddedCount = addedCount,
            RemovedCount = removedCount,
            MovedCount = movedCount,
            NewLiveFingerprint = ScenarioFingerprint.Compute(resultingLivePlacements, startedLots),
        };
    }

    private static int CountStartedLotMismatches(
        Dictionary<int, Placement> liveByLot,
        Dictionary<int, Placement> scenarioByLot,
        IReadOnlyDictionary<int, StartedLotState> startedLots)
    {
        int count = 0;
        foreach (int lotId in startedLots.Keys)
        {
            liveByLot.TryGetValue(lotId, out Placement? live);
            scenarioByLot.TryGetValue(lotId, out Placement? scenario);
            if (!ScenarioDiffService.SameOptionalSlot(live, scenario))
            {
                count++;
            }
        }

        return count;
    }
}
