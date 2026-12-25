using Microsoft.EntityFrameworkCore;
using TireScheduler.Api.Database;
using TireScheduler.Api.Errors;
using TireScheduler.Api.Modules.MasterData;
using TireScheduler.Api.Modules.Orders;
using TireScheduler.Engine;

namespace TireScheduler.Api.Modules.Scheduling;

// Computes a scenario-vs-live diff and atomically publishes a scenario to live under row locks.
internal sealed class ScenarioDiffPublishService(
    SchedulingDbContext context,
    ScheduleVersions versions,
    ScheduleSnapshotLoader snapshots,
    IOrderReader orders,
    IOrderLocks orderLocks,
    IMasterDataReader masterData,
    IMasterDataLocks masterDataLocks,
    ILotProgressStates lotProgress,
    RequestTransaction requestTransaction,
    TimeProvider clock)
{
    public async Task<ScenarioDiffResponse> GetDiffAsync(string versionPath, CancellationToken cancellationToken)
    {
        ScheduleVersion scenarioVersion = await FindScenarioAsync(versionPath, "The live schedule version cannot be compared against itself.", cancellationToken);
        int liveVersionId = await versions.LiveVersionIdAsync(cancellationToken);

        List<Placement> livePlacements = await context.Placements
            .AsNoTracking()
            .Where(placement => placement.VersionId == liveVersionId)
            .ToListAsync(cancellationToken);
        List<Placement> scenarioPlacements = await context.Placements
            .AsNoTracking()
            .Where(placement => placement.VersionId == scenarioVersion.Id)
            .ToListAsync(cancellationToken);

        IReadOnlyList<OrderDetails> allOrders = await orders.ListAllDetailsAsync(cancellationToken);
        int[] allLotIds = [.. allOrders.SelectMany(order => order.Operations).SelectMany(op => op.Lots).Select(lot => lot.Id)];
        IReadOnlyDictionary<int, StartedLotState> startedLots = await lotProgress.StartedLotsAsync(allLotIds, cancellationToken);
        IReadOnlyDictionary<int, DateTimeOffset> actualEnds = await lotProgress.ActualEndsAsync(allLotIds, cancellationToken);

        ScheduleSnapshot liveSnapshot = await snapshots.ForVersionAsync(liveVersionId, cancellationToken);
        ScheduleSnapshot scenarioSnapshot = await snapshots.ForVersionAsync(scenarioVersion.Id, cancellationToken);
        IReadOnlyList<PlacementConflict> liveConflicts = PlacementRules.FindConflicts(liveSnapshot);
        IReadOnlyList<PlacementConflict> scenarioConflicts = PlacementRules.FindConflicts(scenarioSnapshot);

        Dictionary<int, Placement> liveByLot = livePlacements.ToDictionary(p => p.LotId);
        Dictionary<int, Placement> scenarioByLot = scenarioPlacements.ToDictionary(p => p.LotId);
        Dictionary<int, (OrderSummary Order, OperationDetails Operation, LotDetails Lot)> lotLookup = [];
        foreach (OrderDetails order in allOrders)
        {
            foreach (OperationDetails operation in order.Operations)
            {
                foreach (LotDetails lot in operation.Lots)
                {
                    lotLookup[lot.Id] = (order.Order, operation, lot);
                }
            }
        }

        int[] resourceIds = [.. livePlacements.Select(p => p.ResourceId).Concat(scenarioPlacements.Select(p => p.ResourceId)).Distinct()];
        IReadOnlyDictionary<int, NamedReference> resourcesById = await masterData.GetResourceNamesAsync(resourceIds, cancellationToken);

        List<PlacementDeltaResponse> deltas = BuildDeltas(liveByLot, scenarioByLot, lotLookup, resourcesById);
        HashSet<int> activeLotIds =
        [
            .. allOrders
                .Where(order => order.Order.CancelledAt is null)
                .SelectMany(order => order.Operations)
                .SelectMany(op => op.Lots)
                .Select(lot => lot.Id),
        ];
        List<PublishBlockerResponse> blockers = BuildBlockers(scenarioConflicts, liveByLot, scenarioByLot, startedLots, activeLotIds, lotLookup, resourcesById);

        int liveScheduled = livePlacements.Count;
        int scenarioScheduled = scenarioPlacements.Count;
        int liveUnscheduled = CountUnscheduledLots(allOrders, liveByLot, startedLots);
        int scenarioUnscheduled = CountUnscheduledLots(allOrders, scenarioByLot, startedLots);
        DateTimeOffset now = clock.GetUtcNow();
        int liveLateOrders = CountLateOrders(allOrders, liveByLot, actualEnds, liveSnapshot.PlantTimeZoneId, now);
        int scenarioLateOrders = CountLateOrders(allOrders, scenarioByLot, actualEnds, scenarioSnapshot.PlantTimeZoneId, now);

        return new ScenarioDiffResponse
        {
            VersionId = scenarioVersion.Id,
            VersionName = scenarioVersion.Name,
            LiveFingerprint = ScenarioFingerprint.Compute(livePlacements, startedLots),
            Kpis = new ScenarioDiffKpisResponse
            {
                LiveScheduledLots = liveScheduled,
                ScenarioScheduledLots = scenarioScheduled,
                ScheduledLotsDelta = scenarioScheduled - liveScheduled,
                LiveUnscheduledLots = liveUnscheduled,
                ScenarioUnscheduledLots = scenarioUnscheduled,
                UnscheduledLotsDelta = scenarioUnscheduled - liveUnscheduled,
                LiveLateOrders = liveLateOrders,
                ScenarioLateOrders = scenarioLateOrders,
                LateOrdersDelta = scenarioLateOrders - liveLateOrders,
                LiveConflicts = liveConflicts.Count,
                ScenarioConflicts = scenarioConflicts.Count,
                ConflictsDelta = scenarioConflicts.Count - liveConflicts.Count,
            },
            Deltas = deltas,
            Blockers = blockers,
            CanPublish = blockers.Count == 0,
        };
    }

    public async Task<PublishScheduleVersionResponse> PublishAsync(string versionPath, PublishScheduleVersionRequest request, CancellationToken cancellationToken)
    {
        ScheduleVersion scenarioBeforeLock = await FindScenarioAsync(versionPath, "The live schedule version cannot be published to itself.", cancellationToken);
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

        ScheduleSnapshot scenarioSnapshot = await snapshots.ForVersionAsync(scenarioVersion.Id, cancellationToken);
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
                if (!SameSlot(livePlacement, scenarioPlacement))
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

    private async Task<ScheduleVersion> FindScenarioAsync(string versionPath, string liveErrorDetail, CancellationToken cancellationToken)
    {
        int versionId = await versions.ResolveAsync(versionPath, cancellationToken);
        ScheduleVersion version = await context.ScheduleVersions
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == versionId, cancellationToken)
            ?? throw ApiProblemException.NotFound("This schedule version");
        if (version.IsLive)
        {
            throw ApiProblemException.Rejected(
                StatusCodes.Status409Conflict,
                ProblemCodes.LiveVersionProtected,
                liveErrorDetail);
        }

        return version;
    }

    private static List<PlacementDeltaResponse> BuildDeltas(
        Dictionary<int, Placement> liveByLot,
        Dictionary<int, Placement> scenarioByLot,
        Dictionary<int, (OrderSummary Order, OperationDetails Operation, LotDetails Lot)> lotLookup,
        IReadOnlyDictionary<int, NamedReference> resourcesById)
    {
        List<PlacementDeltaResponse> deltas = [];
        foreach (int lotId in liveByLot.Keys.Union(scenarioByLot.Keys))
        {
            if (!lotLookup.TryGetValue(lotId, out (OrderSummary Order, OperationDetails Operation, LotDetails Lot) info))
            {
                continue;
            }

            liveByLot.TryGetValue(lotId, out Placement? live);
            scenarioByLot.TryGetValue(lotId, out Placement? scenario);

            PlacementDeltaKind? kind = (live, scenario) switch
            {
                (null, not null) => PlacementDeltaKind.Added,
                (not null, null) => PlacementDeltaKind.Removed,
                (not null, not null) when !SameSlot(live, scenario) => PlacementDeltaKind.Moved,
                _ => null,
            };
            if (kind is null)
            {
                continue;
            }

            deltas.Add(new PlacementDeltaResponse
            {
                Kind = kind.Value,
                LotId = info.Lot.Id,
                LotNo = info.Lot.LotNo,
                OrderId = info.Order.Id,
                OrderNo = info.Order.OrderNo,
                SequenceNo = info.Operation.SequenceNo,
                ResourceType = info.Operation.ResourceType,
                LivePlacement = live is null ? null : ToSide(live, resourcesById),
                ScenarioPlacement = scenario is null ? null : ToSide(scenario, resourcesById),
            });
        }

        return [.. deltas.OrderBy(d => d.OrderNo, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.SequenceNo).ThenBy(d => d.LotNo)];
    }

    private static List<PublishBlockerResponse> BuildBlockers(
        IReadOnlyList<PlacementConflict> scenarioConflicts,
        Dictionary<int, Placement> liveByLot,
        Dictionary<int, Placement> scenarioByLot,
        IReadOnlyDictionary<int, StartedLotState> startedLots,
        HashSet<int> activeLotIds,
        Dictionary<int, (OrderSummary Order, OperationDetails Operation, LotDetails Lot)> lotLookup,
        IReadOnlyDictionary<int, NamedReference> resourcesById)
    {
        List<PublishBlockerResponse> blockers = [];
        foreach (PlacementConflict conflict in scenarioConflicts)
        {
            if (!lotLookup.TryGetValue(conflict.LotId, out (OrderSummary Order, OperationDetails Operation, LotDetails Lot) info))
            {
                continue;
            }

            NamedReference? resource = scenarioByLot.TryGetValue(conflict.LotId, out Placement? conflictedPlacement)
                ? resourcesById.GetValueOrDefault(conflictedPlacement.ResourceId)
                : null;
            foreach (RuleViolation violation in conflict.Violations)
            {
                RuleViolationResponse response = RuleViolationProblems.ToResponse(violation);
                blockers.Add(new PublishBlockerResponse
                {
                    Kind = PublishBlockerKind.Conflict,
                    LotId = info.Lot.Id,
                    LotNo = info.Lot.LotNo,
                    OrderId = info.Order.Id,
                    OrderNo = info.Order.OrderNo,
                    SequenceNo = info.Operation.SequenceNo,
                    Resource = resource,
                    Rule = response.Rule,
                    Code = response.Code,
                    Detail = response.Detail,
                });
            }
        }

        foreach (int lotId in startedLots.Keys.Order())
        {
            liveByLot.TryGetValue(lotId, out Placement? live);
            scenarioByLot.TryGetValue(lotId, out Placement? scenario);
            if (SameOptionalSlot(live, scenario))
            {
                continue;
            }

            if (!lotLookup.TryGetValue(lotId, out (OrderSummary Order, OperationDetails Operation, LotDetails Lot) info))
            {
                continue;
            }

            Placement? referencePlacement = live ?? scenario;
            blockers.Add(new PublishBlockerResponse
            {
                Kind = PublishBlockerKind.StartedLotMismatch,
                LotId = info.Lot.Id,
                LotNo = info.Lot.LotNo,
                OrderId = info.Order.Id,
                OrderNo = info.Order.OrderNo,
                SequenceNo = info.Operation.SequenceNo,
                Resource = referencePlacement is null ? null : resourcesById.GetValueOrDefault(referencePlacement.ResourceId),
                Rule = "R8",
                Code = RuleCodes.Started,
                Detail = "This lot has started in live and its placement cannot be altered by publishing.",
            });
        }

        foreach (Placement placement in scenarioByLot.Values.Where(p => !activeLotIds.Contains(p.LotId) && !startedLots.ContainsKey(p.LotId)).OrderBy(p => p.LotId))
        {
            bool hasInfo = lotLookup.TryGetValue(placement.LotId, out (OrderSummary Order, OperationDetails Operation, LotDetails Lot) info);
            blockers.Add(new PublishBlockerResponse
            {
                Kind = PublishBlockerKind.Conflict,
                LotId = placement.LotId,
                LotNo = hasInfo ? info.Lot.LotNo : 0,
                OrderId = hasInfo ? info.Order.Id : 0,
                OrderNo = hasInfo ? info.Order.OrderNo : string.Empty,
                SequenceNo = hasInfo ? info.Operation.SequenceNo : 0,
                Resource = resourcesById.GetValueOrDefault(placement.ResourceId),
                Rule = "R8",
                Code = RuleCodes.Cancelled,
                Detail = "This lot belongs to a cancelled or deleted order and cannot be published.",
            });
        }

        return blockers;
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
            if (!SameOptionalSlot(live, scenario))
            {
                count++;
            }
        }

        return count;
    }

    private static int CountUnscheduledLots(
        IReadOnlyList<OrderDetails> allOrders,
        Dictionary<int, Placement> placementsByLot,
        IReadOnlyDictionary<int, StartedLotState> startedLots)
    {
        int count = 0;
        foreach (OrderDetails order in allOrders)
        {
            if (order.Order.CancelledAt is not null)
            {
                continue;
            }

            foreach (OperationDetails operation in order.Operations)
            {
                foreach (LotDetails lot in operation.Lots)
                {
                    if (!startedLots.ContainsKey(lot.Id) && !placementsByLot.ContainsKey(lot.Id))
                    {
                        count++;
                    }
                }
            }
        }

        return count;
    }

    private static int CountLateOrders(
        IReadOnlyList<OrderDetails> allOrders,
        Dictionary<int, Placement> placementsByLot,
        IReadOnlyDictionary<int, DateTimeOffset> actualEnds,
        string plantTimeZoneId,
        DateTimeOffset now)
    {
        int count = 0;
        foreach (OrderDetails order in allOrders)
        {
            if (order.Order.CancelledAt is not null)
            {
                continue;
            }

            List<LotDetails> lots = [.. order.Operations.SelectMany(op => op.Lots)];
            DateTimeOffset[] plannedEnds = [.. lots.Where(lot => placementsByLot.ContainsKey(lot.Id)).Select(lot => placementsByLot[lot.Id].PlannedEnd)];
            DateTimeOffset? completedAt = OrderLateness.CompletionTime(
                [.. lots.Select(lot => actualEnds.TryGetValue(lot.Id, out DateTimeOffset actualEnd) ? actualEnd : (DateTimeOffset?)null)]);

            if (OrderLateness.IsLate(new LatenessFacts(
                order.Order.DueDate,
                plantTimeZoneId,
                now,
                IsCancelled: false,
                PlannedEnds: plannedEnds,
                CompletedAt: completedAt)))
            {
                count++;
            }
        }

        return count;
    }

    private static PlacementDeltaSideResponse ToSide(Placement placement, IReadOnlyDictionary<int, NamedReference> resourcesById) => new()
    {
        Resource = resourcesById[placement.ResourceId],
        PlannedStart = placement.PlannedStart,
        PlannedEnd = placement.PlannedEnd,
    };

    private static bool SameSlot(Placement left, Placement right) =>
        left.ResourceId == right.ResourceId
        && left.PlannedStart == right.PlannedStart
        && left.PlannedEnd == right.PlannedEnd;

    private static bool SameOptionalSlot(Placement? left, Placement? right) =>
        (left is null && right is null) || (left is not null && right is not null && SameSlot(left, right));
}
