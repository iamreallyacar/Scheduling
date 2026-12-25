namespace TireScheduler.Api.Demo;

public sealed class DemoOptions
{
    public const string SectionName = "Demo";

    public const string CookieName = "tire-scheduler-demo";

    public bool Enabled { get; set; }

    public int IdleTimeoutMinutes { get; set; } = 20;

    public int MaxSessions { get; set; } = 50;

    public string TimeZone { get; set; } = "UTC";
}
