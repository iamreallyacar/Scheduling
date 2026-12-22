using System.ComponentModel.DataAnnotations;
using TireScheduler.Api.Modules.MasterData;

namespace TireScheduler.Api.Modules.Scheduling;

// Places or moves a lot. The server computes the end.
public sealed record LotPlacementRequest
{
    [Required]
    public int? ResourceId { get; init; }

    [Required]
    public DateTimeOffset? PlannedStart { get; init; }
}

// Times in UTC.
public sealed record LotPlacementResponse
{
    public required int LotId { get; init; }

    public required int ResourceId { get; init; }

    public required DateTimeOffset PlannedStart { get; init; }

    public required DateTimeOffset PlannedEnd { get; init; }

    internal static LotPlacementResponse From(Placement placement) => new()
    {
        LotId = placement.LotId,
        ResourceId = placement.ResourceId,
        PlannedStart = placement.PlannedStart,
        PlannedEnd = placement.PlannedEnd,
    };
}

// A read-only placement check: nothing is saved. Times in UTC.
public sealed record PlacementPreviewResponse
{
    public required int LotId { get; init; }

    public required int ResourceId { get; init; }

    public required DateTimeOffset PlannedStart { get; init; }

    public required DateTimeOffset? PlannedEnd { get; init; }

    public required bool IsValid { get; init; }

    public required IReadOnlyList<RuleViolationResponse> Violations { get; init; }
}

// A suggestion: nothing is saved. Times in UTC.
public sealed record EarliestSlotResponse
{
    public required int LotId { get; init; }

    public required NamedReference Resource { get; init; }

    public required DateTimeOffset PlannedStart { get; init; }

    public required DateTimeOffset PlannedEnd { get; init; }
}

// One broken rule with its text.
public sealed record RuleViolationResponse
{
    public required string Rule { get; init; }

    public required string Code { get; init; }

    public required ConflictResponse Conflict { get; init; }

    public required string Detail { get; init; }

    public required DateTimeOffset? EarliestAllowedStart { get; init; }
}

// The item a rule conflicts with: `placement`, `unavailability`, `lot` or `resource`.
public sealed record ConflictResponse
{
    public required string Type { get; init; }

    public required int Id { get; init; }
}
