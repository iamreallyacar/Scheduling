namespace TireScheduler.Api.Database;

// Wraps the host TimeProvider so demo requests can substitute the sandbox's virtual clock
// via AsyncLocal without interfering with tests that replace TimeProvider directly.
public sealed class RequestTimeProvider(TimeProvider baseClock) : TimeProvider
{
    private static readonly AsyncLocal<DateTimeOffset?> VirtualOverride = new();

    public override DateTimeOffset GetUtcNow() => VirtualOverride.Value ?? baseClock.GetUtcNow();

    public override TimeZoneInfo LocalTimeZone => baseClock.LocalTimeZone;

    public static IDisposable BeginOverride(DateTimeOffset virtualUtcNow)
    {
        DateTimeOffset? previous = VirtualOverride.Value;
        VirtualOverride.Value = virtualUtcNow.ToUniversalTime();
        return new OverrideScope(previous);
    }

    private sealed class OverrideScope(DateTimeOffset? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            VirtualOverride.Value = previous;
        }
    }
}
