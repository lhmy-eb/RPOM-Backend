namespace Rpom.Domain.Ai;

/// <summary>
///     LockSuggestion.Status lifecycle.
///     PENDING (OR computed, awaiting LLM) → READY (LLM verdict attached, awaiting staff review)
///     → APPROVED | REJECTED (staff decision) | EXPIRED (HorizonUntil passed unreviewed)
///     | SUPERSEDED (a newer suggestion replaced this one before review).
/// </summary>
public static class LockSuggestionStatus
{
    public const string Pending = "PENDING";
    public const string Ready = "READY";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
    public const string Expired = "EXPIRED";
    public const string Superseded = "SUPERSEDED";
}
