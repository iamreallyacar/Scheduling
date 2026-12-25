using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using TireScheduler.Api.Errors;
using TireScheduler.Api.Modules.MasterData;
using TireScheduler.Api.Modules.Orders;
using TireScheduler.Api.Modules.Scheduling;
using TireScheduler.Api.Queries.Dashboard;
using TireScheduler.Api.Queries.Machines;
using TireScheduler.Api.Queries.Orders;
using TireScheduler.Api.Queries.Schedule;
using TireScheduler.Engine;
using UnavailabilityKind = TireScheduler.Api.Modules.Scheduling.UnavailabilityKind;

namespace TireScheduler.Api.Demo;

internal static class DemoSchedulingHandler
{
    private const int SearchHorizonDays = 90;
    private const int DueSoonDays = 7;

    public static DateTimeOffset FloorToMinute(DateTimeOffset value)
    {
        long ticks = value.UtcTicks;
        return new DateTimeOffset(ticks - (ticks % TimeSpan.TicksPerMinute), TimeSpan.Zero);
    }

    public static DateTimeOffset CeilToMinute(DateTimeOffset value)
    {
        long ticks = value.UtcTicks;
        long rem = ticks % TimeSpan.TicksPerMinute;
        return new DateTimeOffset(rem == 0 ? ticks : ticks + (TimeSpan.TicksPerMinute - rem), TimeSpan.Zero);
    }

    public static DateTimeOffset EnsureWholeMinute(DateTimeOffset value, string timeName)
    {
        string? error = WholeMinuteTime.ErrorOf(value, timeName);
        if (error is not null)
        {
            throw ApiProblemException.ValidationFailed(new Dictionary<string, IReadOnlyList<string>>
            {
                [timeName] = [error],
            });
        }

        return value.ToUniversalTime();
    }

    public static IReadOnlyList<ScheduleVersionResponse> ListVersions(DemoState state)
    {
        return state.Versions
            .OrderByDescending(v => v.IsLive)
            .ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
            .Select(ToVersionResponse)
            .ToList();
    }

    public static ScheduleVersionResponse CreateVersion(DemoState state, CreateScheduleVersionRequest request)
    {
        string name = request.Name.Trim();
        if (string.IsNullOrEmpty(name))
        {
            throw ApiProblemException.ValidationFailed(new Dictionary<string, IReadOnlyList<string>>
            {
                ["name"] = ["The name is required."],
            });
        }

        if (name.Length > 100)
        {
            throw ApiProblemException.ValidationFailed(new Dictionary<string, IReadOnlyList<string>>
            {
                ["name"] = ["The name must be 100 characters or fewer."],
            });
        }

        if (state.Versions.Any(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw ApiProblemException.Rejected(StatusCodes.Status409Conflict, ProblemCodes.ConflictDuplicate, $"A schedule version named '{name}' already exists.");
        }

        int sourceId = ResolveVersionId(state, request.SourceVersionId);
        DemoScheduleVersion version = new()
        {
            Id = state.NextVersionId++,
            Name = name,
            IsLive = false,
        };
        state.Versions.Add(version);

        foreach (DemoPlacement p in state.Placements.Where(p => p.VersionId == sourceId).ToList())
        {
            state.Placements.Add(new DemoPlacement
            {
                Id = state.NextPlacementId++,
                VersionId = version.Id,
                LotId = p.LotId,
                ResourceId = p.ResourceId,
                PlannedStart = p.PlannedStart,
                PlannedEnd = p.PlannedEnd,
            });
        }

        return ToVersionResponse(version);
    }

    public static ScheduleVersionResponse RenameVersion(DemoState state, string rawVersionId, RenameScheduleVersionRequest request) =>
        RenameVersion(state, ResolveVersionId(state, rawVersionId), request);

    public static ScheduleVersionResponse RenameVersion(DemoState state, int versionId, RenameScheduleVersionRequest request)
    {
        DemoScheduleVersion version = FindVersion(state, versionId);
        if (version.IsLive)
        {
            throw ApiProblemException.Rejected(StatusCodes.Status409Conflict, ProblemCodes.LiveVersionProtected, "The live schedule version cannot be renamed.");
        }

        string name = request.Name.Trim();
        if (string.IsNullOrEmpty(name))
        {
            throw ApiProblemException.ValidationFailed(new Dictionary<string, IReadOnlyList<string>>
            {
                ["name"] = ["The name is required."],
            });
        }

        if (name.Length > 100)
        {
            throw ApiProblemException.ValidationFailed(new Dictionary<string, IReadOnlyList<string>>
            {
                ["name"] = ["The name must be 100 characters or fewer."],
            });
        }

        if (state.Versions.Any(v => v.Id != version.Id && string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw ApiProblemException.Rejected(StatusCodes.Status409Conflict, ProblemCodes.ConflictDuplicate, $"A schedule version named '{name}' already exists.");
        }

        version.Name = name;
        return ToVersionResponse(version);
    }

    public static void DeleteVersion(DemoState state, string rawVersionId) =>
        DeleteVersion(state, ResolveVersionId(state, rawVersionId));

    public static void DeleteVersion(DemoState state, int versionId)
    {
        DemoScheduleVersion version = FindVersion(state, versionId);
        if (version.IsLive)
        {
            throw ApiProblemException.Rejected(StatusCodes.Status409Conflict, ProblemCodes.LiveVersionProtected, "The live schedule version cannot be deleted.");
        }

        state.Placements.RemoveAll(p => p.VersionId == version.Id);
        state.Versions.Remove(version);
    }

    public static ScenarioDiffResponse GetDiff(DemoState state, string rawVersionId, DateTimeOffset now) =>
        GetDiff(state, ResolveVersionId(state, rawVersionId), now);

    public static ScenarioDiffResponse GetDiff(DemoState state, int versionId, DateTimeOffset now)
    {
        DemoScheduleVersion scenario = FindVersion(state, versionId);
        if (scenario.IsLive)
        {
            throw ApiProblemException.Rejected(StatusCodes.Status422UnprocessableEntity, ProblemCodes.LiveVersionProtected, "Cannot diff the live version against itself.");
        }

        return BuildDiff(state, scenario, now);
    }

    public static PublishScheduleVersionResponse Publish(DemoState state, string rawVersionId, PublishScheduleVersionRequest request, DateTimeOffset now) =>
        Publish(state, ResolveVersionId(state, rawVersionId), request, now);

    public static PublishScheduleVersionResponse Publish(DemoState state, int versionId, PublishScheduleVersionRequest request, DateTimeOffset now)
    {
        DemoScheduleVersion scenario = FindVersion(state, versionId);
        if (scenario.IsLive)
        {
            throw ApiProblemException.Rejected(StatusCodes.Status422UnprocessableEntity, ProblemCodes.LiveVersionProtected, "The live version is already live.");
        }

        ScenarioDiffResponse diff = BuildDiff(state, scenario, now);
        if (!string.Equals(diff.LiveFingerprint, request.LiveFingerprint, StringComparison.Ordinal))
        {
            throw ApiProblemException.Rejected(StatusCodes.Status409Conflict, ProblemCodes.PublishStale, "The live schedule changed since the diff was reviewed. Refresh the diff and try again.");
        }

        if (diff.Blockers.Count > 0)
        {
            throw ApiProblemException.Rejected(StatusCodes.Status422UnprocessableEntity, ProblemCodes.PublishBlocked, "Resolve all conflicts and started-lot mismatches before publishing.");
        }

        HashSet<int> startedLotIds = state.LotProgress.Keys.ToHashSet();
        Dictionary<int, DemoPlacement> scenarioUnstarted = state.Placements
            .Where(p => p.VersionId == scenario.Id && !startedLotIds.Contains(p.LotId))
            .ToDictionary(p => p.LotId);

        state.Placements.RemoveAll(p => p.VersionId == DemoState.LiveVersionId && !startedLotIds.Contains(p.LotId));
        foreach (DemoPlacement sp in scenarioUnstarted.Values)
        {
            state.Placements.Add(new DemoPlacement
            {
                Id = state.NextPlacementId++,
                VersionId = DemoState.LiveVersionId,
                LotId = sp.LotId,
                ResourceId = sp.ResourceId,
                PlannedStart = sp.PlannedStart,
                PlannedEnd = sp.PlannedEnd,
            });
        }

        bool deleted = false;
        if (request.DeleteScenarioAfterPublish)
        {
            state.Placements.RemoveAll(p => p.VersionId == scenario.Id);
            state.Versions.Remove(scenario);
            deleted = true;
        }

        return new PublishScheduleVersionResponse
        {
            PublishedVersionId = scenario.Id,
            PublishedVersionName = scenario.Name,
            ScenarioDeleted = deleted,
            AddedCount = diff.Deltas.Count(d => d.Kind == PlacementDeltaKind.Added),
            RemovedCount = diff.Deltas.Count(d => d.Kind == PlacementDeltaKind.Removed),
            MovedCount = diff.Deltas.Count(d => d.Kind == PlacementDeltaKind.Moved),
            NewLiveFingerprint = ComputeLiveFingerprint(state),
        };
    }

    public static LotPlacementResponse PlaceLot(DemoState state, string rawVersionId, int lotId, LotPlacementRequest request)
    {
        int versionId = ResolveVersionId(state, rawVersionId);
        DemoLot lot = FindActiveLot(state, lotId);
        if (request.ResourceId is not { } resourceId || request.PlannedStart is not { } start)
        {
            throw ApiProblemException.ValidationFailed(new Dictionary<string, IReadOnlyList<string>>
            {
                ["plannedStart"] = ["Resource and start time are required."],
            });
        }

        DateTimeOffset plannedStart = EnsureWholeMinute(start, "plannedStart");
        ScheduleSnapshot snapshot = state.BuildSnapshot(versionId);
        PlacementCheck check = PlacementRules.Validate(snapshot, new PlacementRequest(lot.Id, resourceId, plannedStart));
        if (!check.IsAccepted)
        {
            throw RuleViolationProblems.Rejection(check.Violations);
        }

        DateTimeOffset plannedEnd = check.PlannedEnd ?? throw new InvalidOperationException("Accepted placement check had no planned end.");
        DemoPlacement? existing = state.Placements.FirstOrDefault(p => p.VersionId == versionId && p.LotId == lot.Id);
        if (existing is not null)
        {
            existing.ResourceId = resourceId;
            existing.PlannedStart = plannedStart;
            existing.PlannedEnd = plannedEnd;
        }
        else
        {
            existing = new DemoPlacement
            {
                Id = state.NextPlacementId++,
                VersionId = versionId,
                LotId = lot.Id,
                ResourceId = resourceId,
                PlannedStart = plannedStart,
                PlannedEnd = plannedEnd,
            };
            state.Placements.Add(existing);
        }

        if (versionId == DemoState.LiveVersionId)
        {
            state.EventDirector.ReconcileConflicts(state);
        }

        return new LotPlacementResponse
        {
            LotId = existing.LotId,
            ResourceId = existing.ResourceId,
            PlannedStart = existing.PlannedStart,
            PlannedEnd = existing.PlannedEnd,
        };
    }

    public static void RemovePlacement(DemoState state, string rawVersionId, int lotId)
    {
        int versionId = ResolveVersionId(state, rawVersionId);
        DemoLot lot = FindActiveLot(state, lotId);
        DemoPlacement existing = state.Placements.FirstOrDefault(p => p.VersionId == versionId && p.LotId == lot.Id)
            ?? throw ApiProblemException.NotFound("The lot is not placed in this schedule version.");

        ScheduleSnapshot snapshot = state.BuildSnapshot(versionId);
        IReadOnlyList<RuleViolation> violations = PlacementRules.ValidateRemoval(snapshot, lot.Id);
        if (violations.Count > 0)
        {
            throw RuleViolationProblems.Rejection(violations);
        }

        state.Placements.Remove(existing);
        if (versionId == DemoState.LiveVersionId)
        {
            state.EventDirector.ReconcileConflicts(state);
        }
    }

    public static PlacementPreviewResponse PreviewPlacement(DemoState state, string rawVersionId, int lotId, LotPlacementRequest request)
    {
        int versionId = ResolveVersionId(state, rawVersionId);
        DemoLot lot = FindActiveLot(state, lotId);
        if (request.ResourceId is not { } resourceId || request.PlannedStart is not { } start)
        {
            throw ApiProblemException.ValidationFailed(new Dictionary<string, IReadOnlyList<string>>
            {
                ["plannedStart"] = ["Resource and start time are required."],
            });
        }

        DateTimeOffset plannedStart = EnsureWholeMinute(start, "plannedStart");
        ScheduleSnapshot snapshot = state.BuildSnapshot(versionId);
        PlacementCheck check = PlacementRules.Validate(snapshot, new PlacementRequest(lot.Id, resourceId, plannedStart));
        return new PlacementPreviewResponse
        {
            LotId = lot.Id,
            ResourceId = resourceId,
            PlannedStart = plannedStart,
            PlannedEnd = check.PlannedEnd,
            IsValid = check.IsAccepted,
            Violations = check.Violations.Select(RuleViolationProblems.ToResponse).ToList(),
        };
    }

    public static EarliestSlotResponse FindEarliestSlot(
        DemoState state,
        string rawVersionId,
        int lotId,
        int? resourceId,
        DateTimeOffset? notBefore,
        DateTimeOffset now)
    {
        int versionId = ResolveVersionId(state, rawVersionId);
        DemoLot lot = FindActiveLot(state, lotId);
        DateTimeOffset start = notBefore is { } nb
            ? EnsureWholeMinute(nb, "notBefore")
            : CeilToMinute(now);

        ScheduleSnapshot snapshot = state.BuildSnapshot(versionId);
        IReadOnlyList<int>? resourceIds = resourceId is { } rid ? [rid] : null;
        EarliestSlotResult result = EarliestSlot.Find(snapshot, new EarliestSlotRequest(lot.Id, resourceIds, start, TimeSpan.FromDays(SearchHorizonDays)));
        if (result.Violations.Count > 0)
        {
            throw RuleViolationProblems.Rejection(result.Violations);
        }

        if (result.Slot is not { } found)
        {
            throw ApiProblemException.Rejected(StatusCodes.Status422UnprocessableEntity, ProblemCodes.SlotNone, "No feasible slot was found within the search horizon.");
        }

        DemoResource resource = state.Resources.First(r => r.Id == found.ResourceId);
        return new EarliestSlotResponse
        {
            LotId = lot.Id,
            Resource = new NamedReference { Id = resource.Id, Name = resource.Name },
            PlannedStart = found.PlannedStart,
            PlannedEnd = found.PlannedEnd,
        };
    }

    public static OrderProposalResponse ProposeAsap(
        DemoState state,
        string rawVersionId,
        int orderId,
        DateTimeOffset? notBefore,
        DateTimeOffset now)
    {
        int versionId = ResolveVersionId(state, rawVersionId);
        DemoOrder order = state.Orders.FirstOrDefault(o => o.Id == orderId && o.DeletedAt is null)
            ?? throw ApiProblemException.NotFound("The order was not found.");

        if (order.CancelledAt is not null)
        {
            throw ApiProblemException.Rejected(StatusCodes.Status409Conflict, ProblemCodes.OrderCancelled, "A cancelled order cannot be scheduled.");
        }

        DateTimeOffset start = notBefore is { } nb
            ? EnsureWholeMinute(nb, "notBefore")
            : CeilToMinute(now);

        List<DemoOperation> ops = state.Operations.Where(o => o.OrderId == order.Id).OrderBy(o => o.SequenceNo).ToList();
        Dictionary<int, DemoOperation> opById = ops.ToDictionary(o => o.Id);
        List<DemoLot> orderLots = state.Lots
            .Where(l => opById.ContainsKey(l.OperationId))
            .OrderBy(l => opById[l.OperationId].SequenceNo)
            .ThenBy(l => l.LotNo)
            .ToList();
        List<int> lotIds = orderLots.Select(l => l.Id).ToList();

        ScheduleSnapshot snapshot = state.BuildSnapshot(versionId);
        OrderProposal proposal = ScheduleOrderAsap.Propose(snapshot, new OrderProposalRequest(lotIds, start, TimeSpan.FromDays(SearchHorizonDays)));
        if (proposal.Violations.Count > 0)
        {
            throw RuleViolationProblems.Rejection(proposal.Violations);
        }

        if (proposal.LotWithoutSlot is not null)
        {
            throw ApiProblemException.Rejected(StatusCodes.Status422UnprocessableEntity, ProblemCodes.SlotNone, "No feasible ASAP schedule was found within the search horizon.");
        }

        Dictionary<int, ProposedPlacement> proposedByLot = proposal.Placements.ToDictionary(p => p.LotId);
        Dictionary<int, DemoPlacement> existingByLot = state.Placements.Where(p => p.VersionId == versionId).ToDictionary(p => p.LotId);
        Dictionary<int, DemoResource> resById = state.Resources.ToDictionary(r => r.Id);
        Dictionary<int, DemoResourceType> typeById = state.ResourceTypes.ToDictionary(t => t.Id);

        List<ProposalLotResponse> proposalLots = [];
        foreach (DemoLot lot in orderLots)
        {
            DemoOperation op = opById[lot.OperationId];
            DemoResourceType rt = typeById[op.ResourceTypeId];
            if (proposedByLot.TryGetValue(lot.Id, out ProposedPlacement? prop))
            {
                DemoResource res = resById[prop.ResourceId];
                proposalLots.Add(new ProposalLotResponse
                {
                    LotId = lot.Id,
                    LotNo = lot.LotNo,
                    SequenceNo = op.SequenceNo,
                    ResourceType = new NamedReference { Id = rt.Id, Name = rt.Name },
                    Resource = new NamedReference { Id = res.Id, Name = res.Name },
                    PlannedStart = prop.PlannedStart,
                    PlannedEnd = prop.PlannedEnd,
                    IsProposed = true,
                });
            }
            else if (existingByLot.TryGetValue(lot.Id, out DemoPlacement? existing))
            {
                DemoResource res = resById[existing.ResourceId];
                proposalLots.Add(new ProposalLotResponse
                {
                    LotId = lot.Id,
                    LotNo = lot.LotNo,
                    SequenceNo = op.SequenceNo,
                    ResourceType = new NamedReference { Id = rt.Id, Name = rt.Name },
                    Resource = new NamedReference { Id = res.Id, Name = res.Name },
                    PlannedStart = existing.PlannedStart,
                    PlannedEnd = existing.PlannedEnd,
                    IsProposed = false,
                });
            }
        }

        DateTimeOffset finishesAt = proposalLots.Count > 0 ? proposalLots.Max(l => l.PlannedEnd) : start;
        bool wouldBeLate = OrderLateness.IsLate(new LatenessFacts(
            order.DueDate,
            state.Calendar.TimeZone,
            now,
            IsCancelled: false,
            proposalLots.Select(l => l.PlannedEnd).ToList(),
            CompletedAt: null));

        return new OrderProposalResponse
        {
            OrderId = order.Id,
            NotBefore = start,
            Lots = proposalLots,
            FinishesAt = finishesAt,
            WouldBeLate = wouldBeLate,
        };
    }

    public static IReadOnlyList<LotPlacementResponse> CommitAsap(
        DemoState state,
        string rawVersionId,
        int orderId,
        OrderProposalCommitRequest request)
    {
        int versionId = ResolveVersionId(state, rawVersionId);
        DemoOrder order = state.Orders.FirstOrDefault(o => o.Id == orderId && o.DeletedAt is null)
            ?? throw ApiProblemException.NotFound("The order was not found.");

        if (order.CancelledAt is not null)
        {
            throw ApiProblemException.Rejected(StatusCodes.Status409Conflict, ProblemCodes.OrderCancelled, "A cancelled order cannot be scheduled.");
        }

        if (request.NotBefore is not { } notBefore || request.Placements is null || request.Placements.Count == 0)
        {
            throw ApiProblemException.ValidationFailed(new Dictionary<string, IReadOnlyList<string>>
            {
                ["placements"] = ["At least one proposed placement is required."],
            });
        }

        DateTimeOffset start = EnsureWholeMinute(notBefore, "notBefore");
        List<DemoOperation> ops = state.Operations.Where(o => o.OrderId == order.Id).OrderBy(o => o.SequenceNo).ToList();
        Dictionary<int, DemoOperation> opById = ops.ToDictionary(o => o.Id);
        List<int> orderLotIds = state.Lots
            .Where(l => opById.ContainsKey(l.OperationId))
            .OrderBy(l => opById[l.OperationId].SequenceNo)
            .ThenBy(l => l.LotNo)
            .Select(l => l.Id)
            .ToList();
        HashSet<int> orderLotIdSet = [.. orderLotIds];

        List<(int LotId, int ResourceId, DateTimeOffset PlannedStart)> sent = [];
        HashSet<int> seenLotIds = [];
        for (int i = 0; i < request.Placements.Count; i++)
        {
            ProposedPlacementRequest item = request.Placements[i];
            if (item.LotId is not { } lotId || item.ResourceId is not { } resourceId || item.PlannedStart is not { } itemStart)
            {
                throw ApiProblemException.ValidationFailed(new Dictionary<string, IReadOnlyList<string>>
                {
                    ["placements"] = ["Each placement requires lotId, resourceId, and plannedStart."],
                });
            }

            if (!orderLotIdSet.Contains(lotId))
            {
                throw ApiProblemException.ValidationFailed($"placements[{i}].lotId", "This lot is not a lot of this order.");
            }

            if (!seenLotIds.Add(lotId))
            {
                throw ApiProblemException.ValidationFailed($"placements[{i}].lotId", "This lot is given more than once.");
            }

            DateTimeOffset plannedStart = EnsureWholeMinute(itemStart, $"placements[{i}].plannedStart");
            sent.Add((lotId, resourceId, plannedStart));
        }

        ScheduleSnapshot snapshot = state.BuildSnapshot(versionId);
        OrderProposal proposal = ScheduleOrderAsap.Propose(snapshot, new OrderProposalRequest(orderLotIds, start, TimeSpan.FromDays(SearchHorizonDays)));
        if (proposal.Violations.Count > 0)
        {
            throw RuleViolationProblems.Rejection(proposal.Violations);
        }

        HashSet<(int LotId, int ResourceId, DateTimeOffset PlannedStart)> proposed =
            [.. proposal.Placements.Select(p => (p.LotId, p.ResourceId, p.PlannedStart))];
        if (proposal.LotWithoutSlot is not null || proposed.Count != sent.Count || !proposed.SetEquals(sent))
        {
            throw ApiProblemException.Rejected(
                StatusCodes.Status409Conflict,
                ProblemCodes.ProposalStale,
                "The schedule or the order changed since this proposal was made, so nothing was saved. Ask for a proposal again.");
        }

        List<DemoPlacement> added = [];
        foreach (ProposedPlacement placement in proposal.Placements)
        {
            DemoPlacement created = new()
            {
                Id = state.NextPlacementId++,
                VersionId = versionId,
                LotId = placement.LotId,
                ResourceId = placement.ResourceId,
                PlannedStart = placement.PlannedStart,
                PlannedEnd = placement.PlannedEnd,
            };
            state.Placements.Add(created);
            added.Add(created);
        }

        return added.Select(p => new LotPlacementResponse
        {
            LotId = p.LotId,
            ResourceId = p.ResourceId,
            PlannedStart = p.PlannedStart,
            PlannedEnd = p.PlannedEnd,
        }).ToList();
    }

    public static IReadOnlyList<UnscheduledLotResponse> ListUnscheduledLots(DemoState state, string rawVersionId)
    {
        int versionId = ResolveVersionId(state, rawVersionId);
        HashSet<int> placedLotIds = state.Placements.Where(p => p.VersionId == versionId).Select(p => p.LotId).ToHashSet();
        Dictionary<int, DemoOrder> orderById = state.Orders.Where(o => o.DeletedAt is null && o.CancelledAt is null).ToDictionary(o => o.Id);
        Dictionary<int, DemoOperation> opById = state.Operations.Where(o => orderById.ContainsKey(o.OrderId)).ToDictionary(o => o.Id);
        Dictionary<int, DemoResourceType> typeById = state.ResourceTypes.ToDictionary(t => t.Id);

        List<UnscheduledLotResponse> result = [];
        foreach (DemoLot lot in state.Lots)
        {
            if (placedLotIds.Contains(lot.Id) || state.LotProgress.ContainsKey(lot.Id))
            {
                continue;
            }

            if (!opById.TryGetValue(lot.OperationId, out DemoOperation? op))
            {
                continue;
            }

            DemoOrder order = orderById[op.OrderId];
            DemoResourceType rt = typeById[op.ResourceTypeId];
            List<LotPredecessorResponse> preds = state.OperationDependencies
                .Where(d => d.SuccessorOperationId == op.Id && opById.ContainsKey(d.PredecessorOperationId))
                .Select(d =>
                {
                    DemoOperation predOp = opById[d.PredecessorOperationId];
                    DemoResourceType predRt = typeById[predOp.ResourceTypeId];
                    return new LotPredecessorResponse
                    {
                        SequenceNo = predOp.SequenceNo,
                        ResourceType = new NamedReference { Id = predRt.Id, Name = predRt.Name },
                        MinLagMinutes = d.MinLagMinutes,
                    };
                })
                .OrderBy(p => p.SequenceNo)
                .ToList();

            result.Add(new UnscheduledLotResponse
            {
                Id = lot.Id,
                LotNo = lot.LotNo,
                Quantity = lot.Quantity,
                DurationMinutes = lot.DurationMinutes,
                OrderId = order.Id,
                OrderNo = order.OrderNo,
                DueDate = order.DueDate,
                SequenceNo = op.SequenceNo,
                ResourceType = new NamedReference { Id = rt.Id, Name = rt.Name },
                Predecessors = preds,
            });
        }

        return result
            .OrderBy(u => u.DueDate)
            .ThenBy(u => u.OrderNo, StringComparer.OrdinalIgnoreCase)
            .ThenBy(u => u.SequenceNo)
            .ThenBy(u => u.LotNo)
            .ToList();
    }

    public static IReadOnlyList<ConflictedPlacementResponse> ListConflicts(DemoState state, string rawVersionId)
    {
        int versionId = ResolveVersionId(state, rawVersionId);
        ScheduleSnapshot snapshot = state.BuildSnapshot(versionId);
        Dictionary<int, List<RuleViolation>> violationsByPlacement = PlacementRules.FindConflicts(snapshot)
            .ToDictionary(c => c.PlacementId, c => c.Violations.ToList());

        Dictionary<int, DemoLot> lotById = state.Lots.ToDictionary(l => l.Id);
        Dictionary<int, DemoOperation> opById = state.Operations.ToDictionary(o => o.Id);
        Dictionary<int, DemoOrder> orderById = state.Orders.Where(o => o.DeletedAt is null).ToDictionary(o => o.Id);
        Dictionary<int, DemoResource> resById = state.Resources.ToDictionary(r => r.Id);
        Dictionary<int, DemoResourceType> typeById = state.ResourceTypes.ToDictionary(t => t.Id);

        List<ConflictedPlacementResponse> result = [];
        foreach (DemoPlacement p in state.Placements.Where(p => p.VersionId == versionId).OrderBy(p => p.PlannedStart))
        {
            if (!violationsByPlacement.TryGetValue(p.Id, out List<RuleViolation>? violations) || violations.Count == 0)
            {
                continue;
            }

            DemoLot lot = lotById[p.LotId];
            DemoOperation op = opById[lot.OperationId];
            if (!orderById.TryGetValue(op.OrderId, out DemoOrder? order))
            {
                continue;
            }

            DemoResource res = resById[p.ResourceId];
            DemoResourceType rt = typeById[op.ResourceTypeId];
            LotStatus status = ComputeLotStatus(state, order, lot.Id, isPlaced: true);
            bool canChange = order.CancelledAt is null && !state.LotProgress.ContainsKey(lot.Id);
            bool canRecord = order.CancelledAt is null && versionId == DemoState.LiveVersionId;

            result.Add(new ConflictedPlacementResponse
            {
                PlacementId = p.Id,
                PlannedStart = p.PlannedStart,
                PlannedEnd = p.PlannedEnd,
                Resource = new NamedReference { Id = res.Id, Name = res.Name },
                LotId = lot.Id,
                LotNo = lot.LotNo,
                Quantity = lot.Quantity,
                DurationMinutes = lot.DurationMinutes,
                Status = status,
                Actions = new LotActionsResponse { CanChangePlacement = canChange, CanRecordProgress = canRecord },
                OrderId = order.Id,
                OrderNo = order.OrderNo,
                SequenceNo = op.SequenceNo,
                ResourceType = new NamedReference { Id = rt.Id, Name = rt.Name },
                Violations = violations.Select(RuleViolationProblems.ToResponse).ToList(),
            });
        }

        return result;
    }

    public static TimelineResponse GetTimeline(DemoState state, string rawVersionId, DateOnly? from, int? days, DateTimeOffset now)
    {
        DateOnly startDate = from ?? PlantTime.DateOf(now, state.Calendar.TimeZone);
        int spanDays = Math.Clamp(days ?? 14, 1, 31);
        return GetTimelineRange(state, rawVersionId, startDate, startDate.AddDays(spanDays - 1), now);
    }

    public static TimelineResponse GetTimelineByRange(DemoState state, string rawVersionId, DateOnly? from, DateOnly? to, DateTimeOffset now)
    {
        TimelineRange range = TimelineRange.Check(from, to);
        return GetTimelineRange(state, rawVersionId, range.From, range.To, now);
    }

    private static TimelineResponse GetTimelineRange(DemoState state, string rawVersionId, DateOnly startDate, DateOnly endDate, DateTimeOffset now)
    {
        int versionId = ResolveVersionId(state, rawVersionId);
        DateTimeOffset startUtc = PlantTime.StartOfDay(startDate, state.Calendar.TimeZone);
        DateTimeOffset endUtc = PlantTime.EndOfDay(endDate, state.Calendar.TimeZone);

        SnapshotCalendar calendar = state.SnapshotCalendar;
        IReadOnlySet<DateOnly> holidays = state.HolidayDates;
        List<TimePeriodResponse> workingPeriods = WorkingPeriods.Between(calendar, holidays, state.Calendar.TimeZone, startUtc, endUtc)
            .Select(p => new TimePeriodResponse { Start = p.Start, End = p.End })
            .ToList();

        Dictionary<int, DemoLot> lotById = state.Lots.ToDictionary(l => l.Id);
        Dictionary<int, DemoOperation> opById = state.Operations.ToDictionary(o => o.Id);
        Dictionary<int, DemoOrder> orderById = state.Orders.Where(o => o.DeletedAt is null).ToDictionary(o => o.Id);
        Dictionary<int, DemoProduct> prodById = state.Products.ToDictionary(p => p.Id);
        Dictionary<int, DemoResourceType> typeById = state.ResourceTypes.ToDictionary(t => t.Id);
        Dictionary<int, bool> orderLateById = orderById.Values.ToDictionary(o => o.Id, o => ComputeOrderLate(state, o, versionId, now));
        Dictionary<int, DemoPlacement> placementByLot = state.Placements.Where(p => p.VersionId == versionId).ToDictionary(p => p.LotId);

        List<TimelineResourceTypeResponse> grouped = state.ResourceTypes
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .Select(rt =>
            {
                List<TimelineResourceResponse> resources = state.Resources
                    .Where(r => r.ResourceTypeId == rt.Id)
                    .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(r =>
                    {
                        List<UnavailabilityResponse> unavails = state.Unavailabilities
                            .Where(u => u.ResourceId == r.Id && u.Start < endUtc && (u.End is null || u.End > startUtc))
                            .OrderBy(u => u.Start)
                            .Select(u => new UnavailabilityResponse
                            {
                                Id = u.Id,
                                ResourceId = u.ResourceId,
                                Kind = u.Kind,
                                Start = u.Start,
                                End = u.End,
                                Reason = u.Reason,
                            })
                            .ToList();

                        List<TimelinePlacementResponse> placements = state.Placements
                            .Where(p => p.VersionId == versionId && p.ResourceId == r.Id && p.PlannedStart < endUtc && p.PlannedEnd > startUtc)
                            .OrderBy(p => p.PlannedStart)
                            .Select(p =>
                            {
                                DemoLot lot = lotById[p.LotId];
                                DemoOperation op = opById[lot.OperationId];
                                DemoOrder order = orderById[op.OrderId];
                                DemoProduct prod = prodById[order.ProductId];
                                LotStatus status = ComputeLotStatus(state, order, lot.Id, isPlaced: true);
                                bool canChange = order.CancelledAt is null && !state.LotProgress.ContainsKey(lot.Id);
                                bool canRecord = order.CancelledAt is null && versionId == DemoState.LiveVersionId;
                                DateTimeOffset? earliest = ComputeEarliestAllowedStart(state, op, placementByLot);

                                return new TimelinePlacementResponse
                                {
                                    PlacementId = p.Id,
                                    PlannedStart = p.PlannedStart,
                                    PlannedEnd = p.PlannedEnd,
                                    LotId = lot.Id,
                                    LotNo = lot.LotNo,
                                    Quantity = lot.Quantity,
                                    DurationMinutes = lot.DurationMinutes,
                                    Status = status,
                                    Actions = new LotActionsResponse { CanChangePlacement = canChange, CanRecordProgress = canRecord },
                                    OrderId = order.Id,
                                    OrderNo = order.OrderNo,
                                    Product = new ProductReference { Id = prod.Id, Code = prod.Code, Name = prod.Name },
                                    OrderIsLate = orderLateById[order.Id],
                                    SequenceNo = op.SequenceNo,
                                    ResourceType = new NamedReference { Id = rt.Id, Name = rt.Name },
                                    EarliestAllowedStart = earliest,
                                };
                            })
                            .ToList();

                        return new TimelineResourceResponse
                        {
                            Id = r.Id,
                            Name = r.Name,
                            IsActive = r.IsActive,
                            Status = ComputeResourceStatus(state, r.Id, now),
                            WorkingPeriods = workingPeriods,
                            Unavailabilities = unavails,
                            Placements = placements,
                        };
                    })
                    .ToList();

                return new TimelineResourceTypeResponse
                {
                    Id = rt.Id,
                    Name = rt.Name,
                    Resources = resources,
                };
            })
            .ToList();

        return new TimelineResponse
        {
            Start = startUtc,
            End = endUtc,
            ResourceTypes = grouped,
        };
    }

    public static DashboardResponse GetDashboard(DemoState state, string rawVersionId, DateTimeOffset now)
    {
        int versionId = ResolveVersionId(state, rawVersionId);
        DateOnly today = PlantTime.DateOf(now, state.Calendar.TimeZone);
        DateOnly dueSoonUntil = today.AddDays(DueSoonDays);

        List<DemoOrder> activeOrders = state.Orders.Where(o => o.DeletedAt is null).ToList();
        Dictionary<int, DemoProduct> prodById = state.Products.ToDictionary(p => p.Id);
        Dictionary<int, DemoResourceType> typeById = state.ResourceTypes.ToDictionary(t => t.Id);

        List<OrderSummaryResponse> overdue = [];
        List<OrderSummaryResponse> dueSoon = [];
        foreach (DemoOrder order in activeOrders)
        {
            OrderStatus status = ComputeOrderStatus(state, order, versionId);
            bool isLate = ComputeOrderLate(state, order, versionId, now);
            if (status is OrderStatus.Completed or OrderStatus.Cancelled)
            {
                continue;
            }

            DemoProduct prod = prodById[order.ProductId];
            OrderSummaryResponse summary = new()
            {
                Id = order.Id,
                OrderNo = order.OrderNo,
                CustomerName = order.CustomerName,
                Product = new ProductReference { Id = prod.Id, Code = prod.Code, Name = prod.Name },
                Quantity = order.Quantity,
                DueDate = order.DueDate,
                Priority = order.Priority,
                CreatedAt = order.CreatedAt,
                CancelledAt = order.CancelledAt,
                Status = status,
                IsLate = isLate,
            };

            if (isLate)
            {
                overdue.Add(summary);
            }
            else if (order.DueDate >= today && order.DueDate <= dueSoonUntil)
            {
                dueSoon.Add(summary);
            }
        }

        List<ResourceViewResponse> downMachines = state.Resources
            .Select(r =>
            {
                DemoResourceType rt = typeById[r.ResourceTypeId];
                return new ResourceViewResponse
                {
                    Id = r.Id,
                    Name = r.Name,
                    ResourceType = new NamedReference { Id = rt.Id, Name = rt.Name },
                    Calendar = new NamedReference { Id = state.Calendar.Id, Name = state.Calendar.Name },
                    IsActive = r.IsActive,
                    Status = ComputeResourceStatus(state, r.Id, now),
                };
            })
            .Where(r => r.Status == ResourceStatus.Down)
            .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new DashboardResponse
        {
            DueSoonUntil = dueSoonUntil,
            OverdueOrders = overdue.OrderBy(o => o.DueDate).ThenBy(o => o.OrderNo, StringComparer.OrdinalIgnoreCase).ToList(),
            DueSoonOrders = dueSoon.OrderBy(o => o.DueDate).ThenBy(o => o.OrderNo, StringComparer.OrdinalIgnoreCase).ToList(),
            UnscheduledLotCount = ListUnscheduledLots(state, rawVersionId).Count,
            ConflictedPlacementCount = ListConflicts(state, rawVersionId).Count,
            DownMachines = downMachines,
        };
    }

    public static int ResolveVersionId(DemoState state, string? rawVersionId)
    {
        if (string.IsNullOrWhiteSpace(rawVersionId) || string.Equals(rawVersionId, "live", StringComparison.OrdinalIgnoreCase))
        {
            return DemoState.LiveVersionId;
        }

        if (!int.TryParse(rawVersionId, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id))
        {
            throw ApiProblemException.NotFound("The schedule version was not found.");
        }

        if (!state.Versions.Any(v => v.Id == id))
        {
            throw ApiProblemException.NotFound("The schedule version was not found.");
        }

        return id;
    }

    public static ResourceStatus ComputeResourceStatus(DemoState state, int resourceId, DateTimeOffset now)
    {
        bool hasBreakdown = state.Unavailabilities.Any(u => u.ResourceId == resourceId && u.Kind == UnavailabilityKind.Breakdown && u.Start <= now && (u.End is null || u.End > now));
        if (hasBreakdown)
        {
            return ResourceStatus.Down;
        }

        bool hasMaintenance = state.Unavailabilities.Any(u => u.ResourceId == resourceId && u.Kind == UnavailabilityKind.Planned && u.Start <= now && (u.End is null || u.End > now));
        if (hasMaintenance)
        {
            return ResourceStatus.Maintenance;
        }

        HashSet<int> runningLotIds = state.LotProgress.Values
            .Where(lp => lp.ActualEnd is null)
            .Select(lp => lp.LotId)
            .ToHashSet();

        bool isRunning = state.Placements.Any(p => p.VersionId == DemoState.LiveVersionId && p.ResourceId == resourceId && runningLotIds.Contains(p.LotId));
        return isRunning ? ResourceStatus.Running : ResourceStatus.Idle;
    }

    public static LotStatus ComputeLotStatus(DemoState state, DemoOrder order, int lotId, bool isPlaced)
    {
        if (state.LotProgress.TryGetValue(lotId, out DemoLotProgress? prog))
        {
            return prog.ActualEnd is not null ? LotStatus.Completed : LotStatus.InProgress;
        }

        if (order.CancelledAt is not null)
        {
            return LotStatus.Cancelled;
        }

        return isPlaced ? LotStatus.Scheduled : LotStatus.Unscheduled;
    }

    public static OrderStatus ComputeOrderStatus(DemoState state, DemoOrder order, int versionId)
    {
        if (order.CancelledAt is not null)
        {
            return OrderStatus.Cancelled;
        }

        HashSet<int> opIds = state.Operations.Where(o => o.OrderId == order.Id).Select(o => o.Id).ToHashSet();
        List<int> lotIds = state.Lots.Where(l => opIds.Contains(l.OperationId)).Select(l => l.Id).ToList();
        if (lotIds.Count == 0)
        {
            return OrderStatus.Pending;
        }

        if (lotIds.All(id => state.LotProgress.TryGetValue(id, out DemoLotProgress? p) && p.ActualEnd is not null))
        {
            return OrderStatus.Completed;
        }

        if (lotIds.Any(id => state.LotProgress.ContainsKey(id)))
        {
            return OrderStatus.InProgress;
        }

        HashSet<int> placed = state.Placements.Where(p => p.VersionId == versionId).Select(p => p.LotId).ToHashSet();
        return lotIds.Any(placed.Contains) ? OrderStatus.Scheduled : OrderStatus.Pending;
    }

    public static bool ComputeOrderLate(DemoState state, DemoOrder order, int versionId, DateTimeOffset now)
    {
        if (order.CancelledAt is not null)
        {
            return false;
        }

        HashSet<int> opIds = state.Operations.Where(o => o.OrderId == order.Id).Select(o => o.Id).ToHashSet();
        List<int> lotIds = state.Lots.Where(l => opIds.Contains(l.OperationId)).Select(l => l.Id).ToList();
        DateTimeOffset?[] actualEnds = lotIds
            .Select(id => state.LotProgress.TryGetValue(id, out DemoLotProgress? p) ? p.ActualEnd : null)
            .ToArray();
        DateTimeOffset? completedAt = OrderLateness.CompletionTime(actualEnds);
        List<DateTimeOffset> plannedEnds = state.Placements
            .Where(p => p.VersionId == versionId && lotIds.Contains(p.LotId))
            .Select(p => p.PlannedEnd)
            .ToList();

        return OrderLateness.IsLate(new LatenessFacts(
            order.DueDate,
            state.Calendar.TimeZone,
            now,
            IsCancelled: false,
            plannedEnds,
            completedAt));
    }

    private static DateTimeOffset? ComputeEarliestAllowedStart(DemoState state, DemoOperation op, Dictionary<int, DemoPlacement> placementByLot)
    {
        DateTimeOffset? earliest = null;
        foreach (DemoOperationDependency dep in state.OperationDependencies.Where(d => d.SuccessorOperationId == op.Id))
        {
            foreach (DemoLot predLot in state.Lots.Where(l => l.OperationId == dep.PredecessorOperationId))
            {
                if (placementByLot.TryGetValue(predLot.Id, out DemoPlacement? predPlacement))
                {
                    DateTimeOffset candidate = predPlacement.PlannedEnd.AddMinutes(dep.MinLagMinutes);
                    if (earliest is null || candidate > earliest)
                    {
                        earliest = candidate;
                    }
                }
            }
        }

        return earliest;
    }

    private static ScenarioDiffResponse BuildDiff(DemoState state, DemoScheduleVersion scenario, DateTimeOffset now)
    {
        Dictionary<int, DemoPlacement> liveMap = state.Placements.Where(p => p.VersionId == DemoState.LiveVersionId).ToDictionary(p => p.LotId);
        Dictionary<int, DemoPlacement> scenarioMap = state.Placements.Where(p => p.VersionId == scenario.Id).ToDictionary(p => p.LotId);
        Dictionary<int, DemoLot> lotById = state.Lots.ToDictionary(l => l.Id);
        Dictionary<int, DemoOperation> opById = state.Operations.ToDictionary(o => o.Id);
        Dictionary<int, DemoOrder> orderById = state.Orders.Where(o => o.DeletedAt is null).ToDictionary(o => o.Id);
        Dictionary<int, DemoResource> resById = state.Resources.ToDictionary(r => r.Id);
        Dictionary<int, DemoResourceType> typeById = state.ResourceTypes.ToDictionary(t => t.Id);

        List<PlacementDeltaResponse> deltas = [];
        HashSet<int> allLotIds = liveMap.Keys.Union(scenarioMap.Keys).ToHashSet();
        foreach (int lotId in allLotIds)
        {
            if (!lotById.TryGetValue(lotId, out DemoLot? lot) || !opById.TryGetValue(lot.OperationId, out DemoOperation? op) || !orderById.TryGetValue(op.OrderId, out DemoOrder? order))
            {
                continue;
            }

            liveMap.TryGetValue(lotId, out DemoPlacement? lp);
            scenarioMap.TryGetValue(lotId, out DemoPlacement? sp);
            PlacementDeltaKind? kind = (lp, sp) switch
            {
                (null, not null) => PlacementDeltaKind.Added,
                (not null, null) => PlacementDeltaKind.Removed,
                (not null, not null) when lp.ResourceId != sp.ResourceId || lp.PlannedStart != sp.PlannedStart || lp.PlannedEnd != sp.PlannedEnd => PlacementDeltaKind.Moved,
                _ => null,
            };

            if (kind is null)
            {
                continue;
            }

            DemoResourceType rt = typeById[op.ResourceTypeId];
            deltas.Add(new PlacementDeltaResponse
            {
                Kind = kind.Value,
                LotId = lot.Id,
                LotNo = lot.LotNo,
                OrderId = order.Id,
                OrderNo = order.OrderNo,
                SequenceNo = op.SequenceNo,
                ResourceType = new NamedReference { Id = rt.Id, Name = rt.Name },
                LivePlacement = lp is null ? null : new PlacementDeltaSideResponse
                {
                    Resource = new NamedReference { Id = lp.ResourceId, Name = resById[lp.ResourceId].Name },
                    PlannedStart = lp.PlannedStart,
                    PlannedEnd = lp.PlannedEnd,
                },
                ScenarioPlacement = sp is null ? null : new PlacementDeltaSideResponse
                {
                    Resource = new NamedReference { Id = sp.ResourceId, Name = resById[sp.ResourceId].Name },
                    PlannedStart = sp.PlannedStart,
                    PlannedEnd = sp.PlannedEnd,
                },
            });
        }

        List<PublishBlockerResponse> blockers = [];
        foreach (int startedLotId in state.LotProgress.Keys)
        {
            liveMap.TryGetValue(startedLotId, out DemoPlacement? lp);
            scenarioMap.TryGetValue(startedLotId, out DemoPlacement? sp);
            if (lp is null && sp is null)
            {
                continue;
            }

            bool mismatch = lp is null || sp is null || lp.ResourceId != sp.ResourceId || lp.PlannedStart != sp.PlannedStart || lp.PlannedEnd != sp.PlannedEnd;
            if (!mismatch)
            {
                continue;
            }

            DemoLot lot = lotById[startedLotId];
            DemoOperation op = opById[lot.OperationId];
            DemoOrder order = orderById[op.OrderId];
            blockers.Add(new PublishBlockerResponse
            {
                Kind = PublishBlockerKind.StartedLotMismatch,
                LotId = lot.Id,
                LotNo = lot.LotNo,
                OrderId = order.Id,
                OrderNo = order.OrderNo,
                SequenceNo = op.SequenceNo,
                Resource = lp is null ? null : new NamedReference { Id = lp.ResourceId, Name = resById[lp.ResourceId].Name },
                Rule = "R8",
                Code = RuleCodes.Started,
                Detail = "This lot has started in live and cannot be altered by publishing.",
            });
        }

        string scenarioKey = scenario.Id.ToString(CultureInfo.InvariantCulture);
        IReadOnlyList<ConflictedPlacementResponse> scenarioConflicts = ListConflicts(state, scenarioKey);
        foreach (ConflictedPlacementResponse conflict in scenarioConflicts)
        {
            foreach (RuleViolationResponse violation in conflict.Violations)
            {
                blockers.Add(new PublishBlockerResponse
                {
                    Kind = PublishBlockerKind.Conflict,
                    LotId = conflict.LotId,
                    LotNo = conflict.LotNo,
                    OrderId = conflict.OrderId,
                    OrderNo = conflict.OrderNo,
                    SequenceNo = conflict.SequenceNo,
                    Resource = conflict.Resource,
                    Rule = violation.Rule,
                    Code = violation.Code,
                    Detail = violation.Detail,
                });
            }
        }

        int liveUnscheduled = ListUnscheduledLots(state, "live").Count;
        int scenarioUnscheduled = ListUnscheduledLots(state, scenarioKey).Count;
        int liveLate = state.Orders.Count(o => o.DeletedAt is null && ComputeOrderLate(state, o, DemoState.LiveVersionId, now));
        int scenarioLate = state.Orders.Count(o => o.DeletedAt is null && ComputeOrderLate(state, o, scenario.Id, now));
        int liveConflictCount = ListConflicts(state, "live").Count;

        return new ScenarioDiffResponse
        {
            VersionId = scenario.Id,
            VersionName = scenario.Name,
            LiveFingerprint = ComputeLiveFingerprint(state),
            Kpis = new ScenarioDiffKpisResponse
            {
                LiveScheduledLots = liveMap.Count,
                ScenarioScheduledLots = scenarioMap.Count,
                ScheduledLotsDelta = scenarioMap.Count - liveMap.Count,
                LiveUnscheduledLots = liveUnscheduled,
                ScenarioUnscheduledLots = scenarioUnscheduled,
                UnscheduledLotsDelta = scenarioUnscheduled - liveUnscheduled,
                LiveLateOrders = liveLate,
                ScenarioLateOrders = scenarioLate,
                LateOrdersDelta = scenarioLate - liveLate,
                LiveConflicts = liveConflictCount,
                ScenarioConflicts = scenarioConflicts.Count,
                ConflictsDelta = scenarioConflicts.Count - liveConflictCount,
            },
            Deltas = deltas.OrderBy(d => d.OrderNo, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.SequenceNo).ThenBy(d => d.LotNo).ToList(),
            Blockers = blockers,
            CanPublish = blockers.Count == 0,
        };
    }

    private static string ComputeLiveFingerprint(DemoState state)
    {
        StringBuilder sb = new();
        foreach (DemoPlacement p in state.Placements.Where(p => p.VersionId == DemoState.LiveVersionId).OrderBy(p => p.LotId))
        {
            sb.Append(p.LotId).Append(':').Append(p.ResourceId).Append(':').Append(p.PlannedStart.UtcTicks).Append(':').Append(p.PlannedEnd.UtcTicks).Append('|');
        }

        sb.Append("#progress:");
        foreach (KeyValuePair<int, DemoLotProgress> entry in state.LotProgress.OrderBy(e => e.Key))
        {
            string progState = entry.Value.ActualEnd is not null ? "Completed" : "InProgress";
            sb.Append(entry.Key).Append(':').Append(progState).Append('|');
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexStringLower(hash)[..16];
    }

    private static DemoScheduleVersion FindVersion(DemoState state, int versionId) =>
        state.Versions.FirstOrDefault(v => v.Id == versionId)
        ?? throw ApiProblemException.NotFound("The schedule version was not found.");

    private static DemoLot FindActiveLot(DemoState state, int lotId)
    {
        DemoLot lot = state.Lots.FirstOrDefault(l => l.Id == lotId)
            ?? throw ApiProblemException.NotFound("The lot was not found.");
        DemoOperation? op = state.Operations.FirstOrDefault(o => o.Id == lot.OperationId);
        if (op is null || !state.Orders.Any(o => o.Id == op.OrderId && o.DeletedAt is null))
        {
            throw ApiProblemException.NotFound("The lot was not found.");
        }

        return lot;
    }

    private static ScheduleVersionResponse ToVersionResponse(DemoScheduleVersion version) => new()
    {
        Id = version.Id,
        Name = version.Name,
        IsLive = version.IsLive,
        Actions = new ScheduleVersionActionsResponse
        {
            CanRename = !version.IsLive,
            CanDelete = !version.IsLive,
        },
    };
}
