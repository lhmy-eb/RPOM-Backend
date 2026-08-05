using Rpom.Domain.Common;

namespace Rpom.Domain.Scheduling;

/// <summary>
///     A staff request to swap their assignment with a same-role colleague's assignment.
///     Manager-approved (no peer-accept). Assignment versions are captured at creation so approval
///     fails if either was changed while the request sat pending.
/// </summary>
public class ShiftSwapRequest : Entity
{
    public int Id { get; set; }

    public int RequesterStaffAccountId { get; set; }
    public int RequesterAssignmentId { get; set; }
    public int RequesterAssignmentVersion { get; set; }

    public int TargetAssignmentId { get; set; }
    public int TargetStaffAccountId { get; set; }
    public int TargetAssignmentVersion { get; set; }

    /// <summary>MIN shift-start of the two assignments — drives lead-time, escalation, expiry.</summary>
    public DateTime EarliestShiftStartAt { get; set; }

    /// <summary>Requester's reason for wanting the swap (shown to the target and the reviewing manager).</summary>
    public string? Reason { get; set; }

    public string Status { get; set; } = SwapStatus.Pending;
    public int? ReviewedByStaffAccountId { get; set; }
    public string? ReviewNote { get; set; }
    public DateTime? ReviewedAt { get; set; }

    /// <summary>Set once the near-expiry escalation mail went out — guards against duplicates.</summary>
    public DateTime? EscalationEmailSentAt { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
