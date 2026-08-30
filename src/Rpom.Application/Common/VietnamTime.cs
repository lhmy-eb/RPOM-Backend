namespace Rpom.Application.Common;

/// <summary>
///     The restaurant's wall clock, and the ONLY place UTC is converted to it.
///
///     <para>
///     The system holds two kinds of time and they are not interchangeable. Instants are UTC
///     (<c>IDateTimeProvider.UtcNow</c>, every <c>timestamp with time zone</c> column). Business
///     values are local: a <c>date</c> column is a Vietnamese calendar date, a <c>time</c> column is
///     a Vietnamese time of day — that is what someone means when they type "ca sáng 07:00–15:00" or
///     "khuyến mãi thứ Hai". Vietnam is UTC+7, so between 00:00 and 07:00 local the two disagree
///     about what day it is, and a time of day read straight off a UTC instant is 7 hours out all day
///     long.
///     </para>
///
///     <para>
///     So: never call <c>.Date</c>, <c>.DayOfWeek</c>, <c>DateOnly.FromDateTime</c> or
///     <c>TimeOnly.FromDateTime</c> on a UTC value. Come through here.
///     </para>
/// </summary>
public static class VietnamTime
{
    /// <summary>IANA id — resolves on Linux containers and on macOS/Windows via ICU.</summary>
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    /// <summary>The instant as a local wall-clock reading. Kind is Unspecified — it is not an instant.</summary>
    public static DateTime Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, Zone);

    /// <summary>The local calendar date an instant falls on.</summary>
    public static DateOnly DateOf(DateTime utc) => DateOnly.FromDateTime(Local(utc));

    /// <summary>The local time of day an instant falls on.</summary>
    public static TimeOnly TimeOf(DateTime utc) => TimeOnly.FromDateTime(Local(utc));

    /// <summary>Local day of week, as ISO 1=Monday … 7=Sunday — the shape day masks are stored in.</summary>
    public static int IsoDayOfWeek(DateTime utc) => ((int)Local(utc).DayOfWeek + 6) % 7 + 1;

    /// <summary>The instant a local date-and-time refers to.</summary>
    public static DateTime ToUtc(DateOnly date, TimeOnly time) =>
        TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(time, DateTimeKind.Unspecified), Zone);

    /// <summary>The instant a local date starts.</summary>
    public static DateTime StartOfDayUtc(DateOnly date) => ToUtc(date, TimeOnly.MinValue);

    /// <summary>Half-open [start, end) instants covering one local calendar day.</summary>
    public static (DateTime StartUtc, DateTime EndUtc) UtcRange(DateOnly date) =>
        (StartOfDayUtc(date), StartOfDayUtc(date.AddDays(1)));
}
