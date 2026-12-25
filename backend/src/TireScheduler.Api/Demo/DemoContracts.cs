using TireScheduler.Api.Modules.Scheduling;

namespace TireScheduler.Api.Demo;

public sealed record DemoClockResponse
{
    public required DateTimeOffset VirtualNow { get; init; }

    public required DemoClockSpeed Speed { get; init; }

    public required int SpeedMultiplier { get; init; }

    public required bool InteractionPaused { get; init; }

    public bool EventPaused { get; init; }

    public required bool IsRunning { get; init; }

    public required DateTimeOffset ServerTime { get; init; }
}

public sealed record UpdateDemoClockRequest
{
    public DemoClockSpeed? Speed { get; init; }

    public bool? InteractionPaused { get; init; }

    public bool? AutoPilot { get; init; }
}

public sealed record DemoFactoryEventResponse
{
    public required int Id { get; init; }

    public required DemoFactoryEventType Type { get; init; }

    public required DateTimeOffset Timestamp { get; init; }

    public required string Title { get; init; }

    public required string Message { get; init; }

    public int? OrderId { get; init; }

    public string? OrderNo { get; init; }

    public int? ResourceId { get; init; }

    public string? ResourceName { get; init; }

    public int? LotId { get; init; }

    public int ConflictCount { get; init; }
}

public sealed record DemoPendingRushOrderResponse
{
    public required int OrderId { get; init; }

    public required string OrderNo { get; init; }

    public required DateOnly DueDate { get; init; }

    public required IReadOnlyList<ProposalLotResponse> Lots { get; init; }
}

public sealed record DemoPendingConflictResponse
{
    public required int UnavailabilityId { get; init; }

    public required int ResourceId { get; init; }

    public required string ResourceName { get; init; }

    public required string Reason { get; init; }

    public required IReadOnlyList<int> LotIds { get; init; }

    public required bool AutoPilotResolving { get; init; }
}

public sealed record DemoEventsResponse
{
    public required bool AutoPilot { get; init; }

    public required IReadOnlyList<DemoFactoryEventResponse> Events { get; init; }

    public DemoPendingRushOrderResponse? PendingRushOrder { get; init; }

    public DemoPendingConflictResponse? PendingConflict { get; init; }
}

public sealed record DemoStatusResponse
{
    public required bool Enabled { get; init; }

    public required bool Active { get; init; }

    public required int IdleTimeoutMinutes { get; init; }

    public required int MaxSessions { get; init; }

    public required DateTimeOffset? ExpiresAt { get; init; }

    public DemoClockResponse? Clock { get; init; }

    public DemoEventsResponse? DemoEvents { get; init; }
}
