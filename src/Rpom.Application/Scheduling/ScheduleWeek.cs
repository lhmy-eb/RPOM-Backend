namespace Rpom.Application.Scheduling;

/// <summary>Mon–Sun week helpers. ISO weekday 1=Mon … 7=Sun.</summary>
public static class ScheduleWeek
{
    /// <summary>The Monday on or before <paramref name="date" />.</summary>
    public static DateOnly MondayOf(DateOnly date)
    {
        int iso = (int)date.DayOfWeek; // Sunday=0..Saturday=6
        int daysSinceMonday = (iso + 6) % 7; // Mon->0, Sun->6
        return date.AddDays(-daysSinceMonday);
    }

    /// <summary>The Monday of the week after the week containing <paramref name="today" />.</summary>
    public static DateOnly NextMonday(DateOnly today) => MondayOf(today).AddDays(7);

    public static bool IsMonday(DateOnly date) => date.DayOfWeek == DayOfWeek.Monday;
}
