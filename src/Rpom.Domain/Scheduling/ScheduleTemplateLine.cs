namespace Rpom.Domain.Scheduling;

/// <summary>
///     One requirement cell of a template: on <see cref="DayOfWeek" /> (1=Mon … 7=Sun),
///     shift <see cref="ShiftId" /> needs <see cref="RequiredCount" /> staff of role <see cref="RoleId" />.
/// </summary>
public class ScheduleTemplateLine
{
    public int Id { get; set; }
    public int ScheduleTemplateId { get; set; }

    /// <summary>ISO weekday: 1=Monday … 7=Sunday.</summary>
    public byte DayOfWeek { get; set; }

    public int ShiftId { get; set; }
    public int RoleId { get; set; }
    public int RequiredCount { get; set; }
}
