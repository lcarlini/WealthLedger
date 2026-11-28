namespace WealthLedger.Infrastructure.Services;

/// <summary>
/// The user lives in Brazil. "This month" and "today" must follow São Paulo time, not UTC:
/// with UTC, the month rolls over at 21:00 local time on its last day.
/// </summary>
public static class LocalClock
{
    private static readonly TimeZoneInfo Zone = ResolveZone();

    private static TimeZoneInfo ResolveZone()
    {
        foreach (var id in new[] { "America/Sao_Paulo", "E. South America Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
            }
            catch (InvalidTimeZoneException)
            {
            }
        }

        // Brazil has had no daylight saving time since 2019.
        return TimeZoneInfo.CreateCustomTimeZone("BRT", TimeSpan.FromHours(-3), "BRT", "BRT");
    }

    /// <summary>Current local date and time in São Paulo.</summary>
    public static DateTime Now(TimeProvider? time = null) =>
        TimeZoneInfo.ConvertTime((time ?? TimeProvider.System).GetUtcNow(), Zone).DateTime;

    public static DateTime Today(TimeProvider? time = null) => Now(time).Date;

    /// <summary>First day of the current local month.</summary>
    public static DateTime MonthStart(TimeProvider? time = null)
    {
        var now = Now(time);
        return new DateTime(now.Year, now.Month, 1);
    }
}
