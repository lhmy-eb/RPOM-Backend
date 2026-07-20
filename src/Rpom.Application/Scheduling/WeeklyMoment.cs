using System.Globalization;

namespace Rpom.Application.Scheduling;

/// <summary>A recurring weekly moment expressed as "DOW HH:mm" (e.g. "MON 00:00", "SAT 18:00").</summary>
public sealed record WeeklyMoment(DayOfWeek DayOfWeek, TimeOnly TimeOfDay)
{
    private static readonly Dictionary<string, DayOfWeek> Days = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MON"] = DayOfWeek.Monday, ["TUE"] = DayOfWeek.Tuesday, ["WED"] = DayOfWeek.Wednesday,
        ["THU"] = DayOfWeek.Thursday, ["FRI"] = DayOfWeek.Friday, ["SAT"] = DayOfWeek.Saturday,
        ["SUN"] = DayOfWeek.Sunday
    };

    public static WeeklyMoment Parse(string value)
    {
        string[] parts = (value ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2
            || !Days.TryGetValue(parts[0], out DayOfWeek dow)
            || !TimeOnly.TryParse(parts[1], CultureInfo.InvariantCulture, out TimeOnly time))
        {
            throw new FormatException($"Invalid weekly moment: '{value}'. Expected 'DOW HH:mm'.");
        }

        return new WeeklyMoment(dow, time);
    }

    /// <summary>The concrete DateTime of this moment within the Mon–Sun week starting <paramref name="monday" />.</summary>
    public DateTime MomentInWeekOf(DateOnly monday)
    {
        int offset = ((int)DayOfWeek + 6) % 7; // Mon->0 … Sun->6
        DateOnly date = monday.AddDays(offset);
        return date.ToDateTime(TimeOfDay);
    }
}
