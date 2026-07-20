namespace Rpom.Domain.Scheduling;

/// <summary>Schedule.Status values. DELETED = scrapped draft, kept for history.</summary>
public static class ScheduleStatus
{
    public const string Draft = "DRAFT";
    public const string Published = "PUBLISHED";
    public const string Deleted = "DELETED";
}
