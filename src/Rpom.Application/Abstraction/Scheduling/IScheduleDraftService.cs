using Rpom.Domain.Scheduling;

namespace Rpom.Application.Abstraction.Scheduling;

/// <summary>
///     Shared draft builder used by both manual (<c>GenerateSchedule</c>) and automatic
///     (<c>AutoGenerateSchedule</c>) generation so the greedy fill lives in exactly one place.
/// </summary>
public interface IScheduleDraftService
{
    /// <summary>
    ///     Runs the greedy generator for a week+template and returns materialized (unsaved) assignments.
    ///     Returns null when the template is missing/inactive.
    /// </summary>
    Task<IReadOnlyList<ScheduleAssignment>?> BuildAssignmentsAsync(
        int templateId, DateOnly weekStartDate, DateTime now, CancellationToken ct);
}
