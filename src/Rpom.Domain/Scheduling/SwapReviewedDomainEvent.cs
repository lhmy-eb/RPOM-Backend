using Rpom.Domain.Common;

namespace Rpom.Domain.Scheduling;

/// <summary>
///     Raised when a Manager approves or rejects a swap request — both staff get an email.
///     A class (not a record) because <see cref="DomainEvent" /> is an abstract class.
/// </summary>
public sealed class SwapReviewedDomainEvent(int swapRequestId, bool approved) : DomainEvent
{
    public int SwapRequestId { get; init; } = swapRequestId;
    public bool Approved { get; init; } = approved;
}
