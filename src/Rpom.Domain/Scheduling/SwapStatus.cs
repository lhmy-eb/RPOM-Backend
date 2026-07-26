namespace Rpom.Domain.Scheduling;

/// <summary>ShiftSwapRequest.Status values.</summary>
public static class SwapStatus
{
    public const string Pending = "PENDING";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
    public const string Cancelled = "CANCELLED";
    public const string Expired = "EXPIRED";
}
