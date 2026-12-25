namespace TireScheduler.Api.Errors;

// Request times are whole minutes within the supported plant schedule years (2000..2999).
// Every register that takes a time checks it here, so the rule and its message are written once.
internal static class WholeMinuteTime
{
    public const int EarliestYear = 2000;
    public const int LatestYear = 2999;

    private static readonly DateOnly EarliestDate = new(EarliestYear, 1, 1);
    private static readonly DateOnly LatestDate = new(LatestYear, 12, 31);

    // The field error for a time outside supported years or not a whole minute, or null when valid.
    public static string? ErrorOf(DateTimeOffset time, string timeName)
    {
        if (RangeErrorOf(time, timeName) is { } rangeError)
        {
            return rangeError;
        }

        return time.Ticks % TimeSpan.TicksPerMinute == 0 ? null : $"The {timeName} must be a whole minute.";
    }

    // Supported-year check for search bounds (e.g. notBefore) where sub-minute precision is allowed.
    public static string? RangeErrorOf(DateTimeOffset time, string timeName)
    {
        int year = time.ToUniversalTime().Year;
        return year is >= EarliestYear and <= LatestYear
            ? null
            : $"The {timeName} must be in the years {EarliestYear} to {LatestYear}.";
    }

    public static string? DateErrorOf(DateOnly date, string dateName) =>
        date >= EarliestDate && date <= LatestDate
            ? null
            : $"The {dateName} must be in the years {EarliestYear} to {LatestYear}.";
}
