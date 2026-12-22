using System.ComponentModel.DataAnnotations;
using TireScheduler.Api.Modules.MasterData;

namespace TireScheduler.Api.Modules.Scheduling;

public enum PlacementDeltaKind
{
    Added,
    Removed,
    Moved,
}

public enum PublishBlockerKind
{
    Conflict,
    StartedLotMismatch,
}

public sealed record ScenarioDiffKpisResponse
{
    public required int LiveScheduledLots { get; init; }

    public required int ScenarioScheduledLots { get; init; }

    public required int ScheduledLotsDelta { get; init; }

    public required int LiveUnscheduledLots { get; init; }

    public required int ScenarioUnscheduledLots { get; init; }

    public required int UnscheduledLotsDelta { get; init; }

    public required int LiveLateOrders { get; init; }

    public required int ScenarioLateOrders { get; init; }

    public required int LateOrdersDelta { get; init; }

    public required int LiveConflicts { get; init; }

    public required int ScenarioConflicts { get; init; }

    public required int ConflictsDelta { get; init; }
}

public sealed record PlacementDeltaSideResponse
{
    public required NamedReference Resource { get; init; }

    public required DateTimeOffset PlannedStart { get; init; }

    public required DateTimeOffset PlannedEnd { get; init; }
}

public sealed record PlacementDeltaResponse
{
    public required PlacementDeltaKind Kind { get; init; }

    public required int LotId { get; init; }

    public required int LotNo { get; init; }

    public required int OrderId { get; init; }

    public required string OrderNo { get; init; }

    public required int SequenceNo { get; init; }

    public required NamedReference ResourceType { get; init; }

    public PlacementDeltaSideResponse? LivePlacement { get; init; }

    public PlacementDeltaSideResponse? ScenarioPlacement { get; init; }
}

public sealed record PublishBlockerResponse
{
    public required PublishBlockerKind Kind { get; init; }

    public required int LotId { get; init; }

    public required int LotNo { get; init; }

    public required int OrderId { get; init; }

    public required string OrderNo { get; init; }

    public required int SequenceNo { get; init; }

    public NamedReference? Resource { get; init; }

    public required string Rule { get; init; }

    public required string Code { get; init; }

    public required string Detail { get; init; }
}

public sealed record ScenarioDiffResponse
{
    public required int VersionId { get; init; }

    public required string VersionName { get; init; }

    public required string LiveFingerprint { get; init; }

    public required ScenarioDiffKpisResponse Kpis { get; init; }

    public required IReadOnlyList<PlacementDeltaResponse> Deltas { get; init; }

    public required IReadOnlyList<PublishBlockerResponse> Blockers { get; init; }

    public required bool CanPublish { get; init; }
}

public sealed record PublishScheduleVersionRequest
{
    [Required(AllowEmptyStrings = false)]
    [StringLength(128)]
    public required string LiveFingerprint { get; init; }

    public bool DeleteScenarioAfterPublish { get; init; }
}

public sealed record PublishScheduleVersionResponse
{
    public required int PublishedVersionId { get; init; }

    public required string PublishedVersionName { get; init; }

    public required bool ScenarioDeleted { get; init; }

    public required int AddedCount { get; init; }

    public required int RemovedCount { get; init; }

    public required int MovedCount { get; init; }

    public required string NewLiveFingerprint { get; init; }
}
