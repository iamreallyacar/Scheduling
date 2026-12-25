namespace TireScheduler.Api.Demo;

public sealed record DemoStatusResponse
{
    public required bool Enabled { get; init; }

    public required bool Active { get; init; }

    public required int IdleTimeoutMinutes { get; init; }

    public required int MaxSessions { get; init; }

    public required DateTimeOffset? ExpiresAt { get; init; }
}
