using Rpom.Domain.Common;

namespace Rpom.Domain.Scheduling;

/// <summary>
///     A concrete Mon–Sun week's staffing plan. Identified by <see cref="WeekStartDate" /> (a Monday).
///     Generated from a template (greedy) then edited/published. One live (non-deleted) schedule per week.
/// </summary>
public class Schedule : Entity
{
    public int Id { get; set; }

    /// <summary>Always a Monday. The week identity; filtered-unique while not deleted.</summary>
    public DateOnly WeekStartDate { get; set; }

    /// <summary>DRAFT | PUBLISHED | DELETED — see <see cref="ScheduleStatus" />.</summary>
    public string Status { get; set; } = ScheduleStatus.Draft;

    /// <summary>Template this was generated from (nullable — schedule is independent after generation).</summary>
    public int? SourceTemplateId { get; set; }

    /// <summary>AUTO | MANUAL — see <see cref="ScheduleGenerationType" />.</summary>
    public string GenerationType { get; set; } = ScheduleGenerationType.Manual;

    public DateTime? PublishedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public ICollection<ScheduleAssignment> Assignments { get; set; } = new List<ScheduleAssignment>();
}
