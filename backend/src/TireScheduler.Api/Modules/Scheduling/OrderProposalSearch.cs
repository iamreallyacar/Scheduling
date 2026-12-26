using Microsoft.Extensions.Options;
using TireScheduler.Api.Database;
using TireScheduler.Api.Errors;
using TireScheduler.Api.Modules.MasterData;
using TireScheduler.Api.Modules.Orders;
using TireScheduler.Engine;

namespace TireScheduler.Api.Modules.Scheduling;

// The as-soon-as-possible proposal of a whole order. It writes nothing, so it
// takes no locks; the commit makes the proposal again under its locks (PlacementRegister).
internal sealed class OrderProposalSearch(
    ScheduleVersions versions,
    ScheduleSnapshotLoader snapshots,
    IOrderReader orders,
    ILotProgressStates lotProgress,
    IOptions<SchedulingOptions> options,
    RequestTimeProvider clock)
{
    public async Task<OrderProposalResponse> ProposeAsync(string versionPath, int orderId, DateTimeOffset? notBefore, CancellationToken cancellationToken)
    {
        int versionId = await versions.ResolveAsync(versionPath, cancellationToken);
        OrderDetails details = await orders.GetAsync(orderId, cancellationToken);
        OrderSchedulingFacts order = await orders.FindSchedulingFactsAsync(orderId, cancellationToken) ?? throw ApiProblemException.NotFound("This order");
        DateTimeOffset rawStart = (notBefore ?? clock.GetUtcNow()).ToUniversalTime();
        if (WholeMinuteTime.RangeErrorOf(rawStart, "notBefore") is { } rangeError)
        {
            throw ApiProblemException.ValidationFailed("notBefore", rangeError);
        }

        DateTimeOffset searchStart = CeilToMinute(rawStart);
        ScheduleSnapshot snapshot = await snapshots.ForOrderAsync(versionId, order, cancellationToken);
        OrderProposal proposal = Propose(snapshot, order, searchStart);
        if (proposal.Violations.Count > 0)
        {
            throw RuleViolationProblems.Rejection(proposal.Violations);
        }

        if (proposal.LotWithoutSlot is { } lotWithoutSlot)
        {
            throw NoSlot(details, lotWithoutSlot);
        }

        IReadOnlyList<ProposalLotResponse> lots = LotsOf(details, snapshot, proposal);
        IReadOnlyDictionary<int, DateTimeOffset> actualEnds = await lotProgress.ActualEndsAsync([.. order.Lots.Select(lot => lot.Id)], cancellationToken);
        return new OrderProposalResponse
        {
            OrderId = orderId,
            NotBefore = searchStart,
            Lots = lots,
            // Every order has a lot, because an order needs a product with a routing stage.
            FinishesAt = lots.Max(lot => lot.PlannedEnd),
            // The engine's late flag rule, which Queries uses for stored placements.
            WouldBeLate = OrderLateness.IsLate(new LatenessFacts(
                details.Order.DueDate,
                snapshot.PlantTimeZoneId,
                clock.GetUtcNow(),
                IsCancelled: details.Order.CancelledAt is not null,
                PlannedEnds: [.. lots.Select(lot => lot.PlannedEnd)],
                CompletedAt: OrderLateness.CompletionTime([.. order.Lots.Select(lot => actualEnds.TryGetValue(lot.Id, out DateTimeOffset actualEnd) ? actualEnd : (DateTimeOffset?)null)]))),
        };
    }

    // Also the commit's check: the engine is deterministic, so the same snapshot and start give the
    // same proposal. Every lot of the order is passed; the placed ones stay.
    public OrderProposal Propose(ScheduleSnapshot snapshot, OrderSchedulingFacts order, DateTimeOffset notBefore) =>
        ScheduleOrderAsap.Propose(snapshot, new OrderProposalRequest(
            [.. order.Lots.Select(lot => lot.Id)],
            notBefore,
            TimeSpan.FromDays(options.Value.SearchHorizonDays)));

    // The order was read twice, so its lots may have been generated again in between; then the
    // planner asks again.
    private static IReadOnlyList<ProposalLotResponse> LotsOf(OrderDetails details, ScheduleSnapshot snapshot, OrderProposal proposal)
    {
        Dictionary<int, ProposedPlacement> proposedByLot = proposal.Placements.ToDictionary(placement => placement.LotId);
        Dictionary<int, SnapshotPlacement> placedByLot = snapshot.Placements.ToDictionary(placement => placement.LotId);
        Dictionary<int, SnapshotResource> resourcesById = snapshot.Resources.ToDictionary(resource => resource.Id);
        return
        [
            .. details.Operations.OrderBy(operation => operation.SequenceNo).SelectMany(operation => operation.Lots.OrderBy(lot => lot.LotNo).Select(lot =>
            {
                (int resourceId, DateTimeOffset plannedStart, DateTimeOffset plannedEnd, bool isProposed) =
                    proposedByLot.TryGetValue(lot.Id, out ProposedPlacement? proposed) ? (proposed.ResourceId, proposed.PlannedStart, proposed.PlannedEnd, true)
                    : placedByLot.TryGetValue(lot.Id, out SnapshotPlacement? placed) ? (placed.ResourceId, placed.PlannedStart, placed.PlannedEnd, false)
                    : throw Stale();
                return new ProposalLotResponse
                {
                    LotId = lot.Id,
                    LotNo = lot.LotNo,
                    SequenceNo = operation.SequenceNo,
                    ResourceType = operation.ResourceType,
                    Resource = new NamedReference { Id = resourceId, Name = resourcesById[resourceId].Name },
                    PlannedStart = plannedStart,
                    PlannedEnd = plannedEnd,
                    IsProposed = isProposed,
                };
            })),
        ];
    }

    // Also the commit's answer when its body is no longer what the engine proposes.
    public static ApiProblemException Stale() => ApiProblemException.Rejected(
        StatusCodes.Status409Conflict,
        ProblemCodes.ProposalStale,
        "The schedule or the order changed since this proposal was made, so nothing was saved. Ask for a proposal again.");

    private ApiProblemException NoSlot(OrderDetails details, int lotId)
    {
        OperationDetails? operation = details.Operations.SingleOrDefault(candidate => candidate.Lots.Any(lot => lot.Id == lotId));
        LotDetails? lot = operation?.Lots.SingleOrDefault(candidate => candidate.Id == lotId);
        if (operation is null || lot is null)
        {
            return Stale();
        }

        return ApiProblemException.Rejected(
            StatusCodes.Status422UnprocessableEntity,
            ProblemCodes.SlotNone,
            $"Lot {lot.LotNo} of stage {operation.SequenceNo} ({operation.ResourceType.Name}) has no free slot within {options.Value.SearchHorizonDays} days after the search start, so nothing is proposed. Check breakdowns and inactive machines.",
            new Dictionary<string, object> { ["lotId"] = lotId });
    }

    private static DateTimeOffset CeilToMinute(DateTimeOffset time)
    {
        long remainder = time.Ticks % TimeSpan.TicksPerMinute;
        return remainder == 0 ? time : new DateTimeOffset(time.Ticks + (TimeSpan.TicksPerMinute - remainder), TimeSpan.Zero);
    }
}
