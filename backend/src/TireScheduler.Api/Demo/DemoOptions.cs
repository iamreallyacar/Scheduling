using Microsoft.Extensions.Options;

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

internal sealed class DemoOptionsValidator : IValidateOptions<DemoOptions>
{
    public ValidateOptionsResult Validate(string? name, DemoOptions options)
    {
        List<string> failures = [];
        if (options.IdleTimeoutMinutes < 1)
        {
            failures.Add("Demo:IdleTimeoutMinutes must be at least 1.");
        }

        if (options.MaxSessions < 1)
        {
            failures.Add("Demo:MaxSessions must be at least 1.");
        }

        if (string.IsNullOrWhiteSpace(options.TimeZone))
        {
            failures.Add("Demo:TimeZone must be a valid IANA time zone.");
        }
        else
        {
            try
            {
                _ = TimeZoneInfo.FindSystemTimeZoneById(options.TimeZone);
            }
            catch (TimeZoneNotFoundException)
            {
                failures.Add($"Demo:TimeZone '{options.TimeZone}' is not a valid time zone.");
            }
            catch (InvalidTimeZoneException)
            {
                failures.Add($"Demo:TimeZone '{options.TimeZone}' is not a valid time zone.");
            }
        }

        return failures.Count > 0 ? ValidateOptionsResult.Fail(failures) : ValidateOptionsResult.Success;
    }
}
