using Rpom.Domain.Common;

namespace Rpom.Domain.Scheduling;

/// <summary>
///     Raised when a staff creates a swap request — the Manager gets an email to review it.
///     A class (not a record) because <see cref="DomainEvent" /> is an abstract class.
/// </summary>
public sealed class SwapRequestCreatedDomainEvent(int swapRequestId) : DomainEvent
{
    public int SwapRequestId { get; init; } = swapRequestId;
}
