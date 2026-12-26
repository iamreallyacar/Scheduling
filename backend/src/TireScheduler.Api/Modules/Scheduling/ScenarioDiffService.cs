using Microsoft.EntityFrameworkCore;
using TireScheduler.Api.Database;
using TireScheduler.Api.Errors;
using TireScheduler.Api.Modules.MasterData;
using TireScheduler.Api.Modules.Orders;
using TireScheduler.Engine;

namespace TireScheduler.Api.Modules.Scheduling;

// Computes a read-only scenario-vs-live diff without redundant snapshot reloads.
internal sealed class ScenarioDiffService(
    SchedulingDbContext context,
    ScheduleVersions versions,
    ScheduleSnapshotLoader snapshots,
    IOrderReader orders,
    ILotProgressStates lotProgress,
    RequestTimeProvider clock)
{
    public async Task<ScenarioDiffResponse> GetDiffAsync(string versionPath, CancellationToken cancellationToken)
    {
        ScheduleVersion scenarioVersion = await FindScenarioAsync(context, versions, versionPath, "The live schedule version cannot be compared against itself.", cancellationToken);
        int liveVersionId = await versions.LiveVersionIdAsync(cancellationToken);

        List<Placement> versionPlacements = await context.Placements
            .AsNoTracking()
            .Where(placement => placement.VersionId == liveVersionId || placement.VersionId == scenarioVersion.Id)
            .ToListAsync(cancellationToken);
        List<Placement> livePlacements = [.. versionPlacements.Where(placement => placement.VersionId == liveVersionId)];
        List<Placement> scenarioPlacements = [.. versionPlacements.Where(placement => placement.VersionId == scenarioVersion.Id)];

        IReadOnlyList<OrderDetails> allOrders = await orders.ListAllDetailsAsync(cancellationToken);
        int[] allLotIds = [.. allOrders.SelectMany(order => order.Operations).SelectMany(op => op.Lots).Select(lot => lot.Id)];
        IReadOnlyDictionary<int, StartedLotState> startedLots = await lotProgress.StartedLotsAsync(allLotIds, cancellationToken);
        IReadOnlyDictionary<int, DateTimeOffset> actualEnds = await lotProgress.ActualEndsAsync(allLotIds, cancellationToken);

        SharedPlantSnapshotData plantData = await snapshots.LoadSharedPlantDataAsync(cancellationToken);
        ScheduleSnapshot liveSnapshot = ScheduleSnapshotLoader.BuildFromPreloaded(plantData, allOrders, startedLots, livePlacements);
        ScheduleSnapshot scenarioSnapshot = ScheduleSnapshotLoader.BuildFromPreloaded(plantData, allOrders, startedLots, scenarioPlacements);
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

        Dictionary<int, NamedReference> resourcesById = plantData.Resources.ToDictionary(
            resource => resource.Id,
            resource => new NamedReference { Id = resource.Id, Name = resource.Name });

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

    internal static async Task<ScheduleVersion> FindScenarioAsync(
        SchedulingDbContext context,
        ScheduleVersions versions,
        string versionPath,
        string liveErrorDetail,
        CancellationToken cancellationToken)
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

    internal static bool SameSlot(Placement left, Placement right) =>
        left.ResourceId == right.ResourceId
        && left.PlannedStart == right.PlannedStart
        && left.PlannedEnd == right.PlannedEnd;

    internal static bool SameOptionalSlot(Placement? left, Placement? right) =>
        (left is null && right is null) || (left is not null && right is not null && SameSlot(left, right));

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
}
