namespace Rpom.Domain.Scheduling;

/// <summary>
///     One materialized slot: on <see cref="WorkDate" />, shift <see cref="ShiftId" /> needs a person of
///     role <see cref="RoleId" />. <see cref="StaffAccountId" /> NULL = empty (understaffed).
/// </summary>
public class ScheduleAssignment
{
    public int Id { get; set; }
    public int ScheduleId { get; set; }
    public DateOnly WorkDate { get; set; }
    public int ShiftId { get; set; }
    public int RoleId { get; set; }

    /// <summary>NULL = unfilled slot (understaffed).</summary>
    public int? StaffAccountId { get; set; }

    /// <summary>Optimistic concurrency token (auto-incremented by ConcurrencyVersionInterceptor).</summary>
    public int Version { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
