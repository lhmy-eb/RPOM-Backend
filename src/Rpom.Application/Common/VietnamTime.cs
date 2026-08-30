namespace Rpom.Application.Common;

/// <summary>
///     The restaurant's wall clock. Every timestamp in the system is stored UTC
///     (<c>IDateTimeProvider.UtcNow</c>), so any question phrased as a calendar DATE — which business
///     day a bill belongs to, what date goes on a tax document — has to be answered here rather than
///     by reading the UTC date off the instant. Vietnam is UTC+7, so between 00:00 and 07:00 local the
///     UTC date is still the previous day and the two answers differ.
/// </summary>
public static class VietnamTime
{
    /// <summary>IANA id — resolves on Linux containers and on macOS/Windows via ICU.</summary>
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    /// <summary>The local calendar date an instant falls on.</summary>
    public static DateOnly DateOf(DateTime utc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, Zone));
}
