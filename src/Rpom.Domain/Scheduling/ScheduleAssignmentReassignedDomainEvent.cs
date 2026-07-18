using Rpom.Domain.Common;

namespace Rpom.Domain.Scheduling;

/// <summary>
///     Raised when a PUBLISHED schedule's assignment changes staff; carries who to notify (removed + added).
///     A class (not a record) because <see cref="DomainEvent" /> is an abstract class.
/// </summary>
public sealed class ScheduleAssignmentReassignedDomainEvent(
    int assignmentId, int? previousStaffAccountId, int? newStaffAccountId, DateOnly weekStartDate) : DomainEvent
{
    public int AssignmentId { get; init; } = assignmentId;
    public int? PreviousStaffAccountId { get; init; } = previousStaffAccountId;
    public int? NewStaffAccountId { get; init; } = newStaffAccountId;
    public DateOnly WeekStartDate { get; init; } = weekStartDate;
}
