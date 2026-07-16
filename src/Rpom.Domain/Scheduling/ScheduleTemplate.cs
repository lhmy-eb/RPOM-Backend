using Rpom.Domain.Common;

namespace Rpom.Domain.Scheduling;

/// <summary>
///     Reusable staffing frame. Lines declare required headcount per (weekday × shift × role).
///     A generated <c>Schedule</c> (Area G, P2) copies these requirements into concrete slots;
///     after generation the schedule is independent of the template.
/// </summary>
public class ScheduleTemplate : Entity
{
    public int Id { get; set; }
    public string Name { get; set; } = null!;
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public ICollection<ScheduleTemplateLine> Lines { get; set; } = new List<ScheduleTemplateLine>();
}
