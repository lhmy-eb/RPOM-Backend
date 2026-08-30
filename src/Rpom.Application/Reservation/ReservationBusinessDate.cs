using Rpom.Application.Common;

namespace Rpom.Application.Reservation;

/// <summary>
///     Kept as the reservation-facing name for the shared conversion. The rule it encodes — a booking
///     date is a Vietnamese calendar day, not a UTC one — is the same rule the rest of the system
///     follows, so the arithmetic lives in <see cref="VietnamTime"/> and there is one place to be
///     right or wrong about it.
/// </summary>
public static class ReservationBusinessDate
{
    public static (DateTime StartUtc, DateTime EndUtc) UtcRange(DateOnly date) => VietnamTime.UtcRange(date);
}
