using Rpom.Domain.Common;

namespace Rpom.Domain.Scheduling;

/// <summary>
///     Raised when a Schedule transitions DRAFT → PUBLISHED. P3's email handler consumes this.
///     A class (not a record) because <see cref="DomainEvent" /> is an abstract class — records may
///     only inherit from another record.
/// </summary>
public sealed class SchedulePublishedDomainEvent(int scheduleId) : DomainEvent
{
    public int ScheduleId { get; init; } = scheduleId;
}
