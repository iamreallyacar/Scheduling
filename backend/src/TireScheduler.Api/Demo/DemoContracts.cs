namespace TireScheduler.Api.Demo;

public sealed record DemoClockResponse
{
    public required DateTimeOffset VirtualNow { get; init; }

    public required DemoClockSpeed Speed { get; init; }

    public required int SpeedMultiplier { get; init; }

    public required bool InteractionPaused { get; init; }

    public required bool IsRunning { get; init; }

    public required DateTimeOffset ServerTime { get; init; }
}

public sealed record UpdateDemoClockRequest
{
    public DemoClockSpeed? Speed { get; init; }

    public bool? InteractionPaused { get; init; }
}

public sealed record DemoStatusResponse
{
    public required bool Enabled { get; init; }

    public required bool Active { get; init; }

    public required int IdleTimeoutMinutes { get; init; }

    public required int MaxSessions { get; init; }

    public required DateTimeOffset? ExpiresAt { get; init; }

    public DemoClockResponse? Clock { get; init; }
}
