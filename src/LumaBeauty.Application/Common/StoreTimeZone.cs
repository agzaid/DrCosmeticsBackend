namespace LumaBeauty.Application.Common;

/// <summary>
/// The time zone of the shop: where "today" and "this month" are decided, and the clock a daily schedule is read on.
/// Egypt moves its clocks in summer, so a shop day is sometimes 23 or 25 hours long.
/// </summary>
public static class StoreTimeZone
{
    public static TimeZoneInfo Zone { get; } = Find();

    private static TimeZoneInfo Find()
    {
        // The IANA name works on Linux and, with ICU, on current Windows; the Windows name covers older hosts.
        foreach (var id in new[] { "Africa/Cairo", "Egypt Standard Time" })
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

        return TimeZoneInfo.Utc;
    }
}
