using System.Globalization;
using System.Text.RegularExpressions;

namespace LumaBeauty.Api.Areas.Admin.Infrastructure;

/// <summary>
/// How the pages show money and moments. Amounts are Egyptian pounds; moments are stored in UTC and shown in the
/// store's time zone (so "today" on a page means the shop's today).
/// </summary>
public static partial class AdminFormat
{
    /// <summary>The time zone of the shop: where "today" and "this month" are decided.</summary>
    public static readonly TimeZoneInfo StoreTimeZone = FindStoreTimeZone();

    public static string Money(decimal amount) =>
        amount.ToString("N2", CultureInfo.InvariantCulture) + " EGP";

    public static string Date(DateTime utc) =>
        ToStoreTime(utc).ToString("dd MMM yyyy", CultureInfo.InvariantCulture);

    public static string Time(DateTime utc) =>
        ToStoreTime(utc).ToString("dd MMM yyyy HH:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// True for an address that is safe to put after <c>mailto:</c>: one mailbox, no spaces, no <c>?bcc=...&amp;body=...</c>
    /// tail. Guest checkout stores whatever e-mail text it was given, and an administrator clicking a link should not be
    /// handed a message somebody else composed.
    /// </summary>
    public static bool IsPlainEmail(string? value) => value is { Length: <= 254 } && PlainEmail().IsMatch(value);

    [GeneratedRegex(@"^[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(\.[A-Za-z0-9\-]+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex PlainEmail();

    public static DateTime ToStoreTime(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), StoreTimeZone);

    /// <summary>The store's calendar date of a UTC moment.</summary>
    public static DateOnly ToStoreDate(DateTime utc) => DateOnly.FromDateTime(ToStoreTime(utc));

    /// <summary>
    /// The first moment, in UTC, of a calendar day in the store's time zone. Egypt's clocks jump from 00:00 straight to
    /// 01:00 when summer time starts, so on that day local midnight does not exist; the day then begins at the jump,
    /// which is midnight on the standard-time clock.
    /// </summary>
    public static DateTime StartOfStoreDayUtc(DateOnly date)
    {
        var midnight = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);

        return StoreTimeZone.IsInvalidTime(midnight)
            ? DateTime.SpecifyKind(midnight - StoreTimeZone.GetUtcOffset(midnight), DateTimeKind.Utc)
            : TimeZoneInfo.ConvertTimeToUtc(midnight, StoreTimeZone);
    }

    /// <summary>
    /// The last moment, in UTC, of a calendar day in the store's time zone: a coupon "valid through 31 December" runs
    /// until midnight in the shop, not in London.
    /// </summary>
    public static DateTime EndOfStoreDayUtc(DateOnly date) =>
        TimeZoneInfo.ConvertTimeToUtc(
            date.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified).AddTicks(-1), StoreTimeZone);

    private static TimeZoneInfo FindStoreTimeZone()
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
