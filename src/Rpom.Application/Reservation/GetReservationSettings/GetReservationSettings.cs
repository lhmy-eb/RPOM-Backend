using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Configuration;
using Rpom.Domain.Common;

namespace Rpom.Application.Reservation.GetReservationSettings;

/// <summary>
///     The booking rules the reservation screen needs to stop offering slots CreateReservation
///     will reject. Publishes the numbers only — CreateReservation remains the single place the
///     minimum advance is enforced.
///
///     Deliberately not GET /api/configs: that needs config:view (Manager/Owner) and returns every
///     row, including azure_openai.api_key and email.smtp_password.
/// </summary>
public static class GetReservationSettings
{
    public sealed record Query : IQuery<Response>;

    /// <param name="ServerNow">
    ///     UTC. A POS terminal with a drifting clock would otherwise gate against the wrong time —
    ///     the client subtracts its own clock from this once and applies the offset thereafter.
    /// </param>
    public sealed record Response(int MinAdvanceMinutes, int TimeSlotGapMinutes, DateTime ServerNow);

    internal sealed class Handler(IConfigValueService config, IDateTimeProvider clock)
        : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            // Fallbacks mirror CreateReservation.cs and GetShiftReservationSlots.cs exactly; a
            // different default here would make the UI disagree with the server.
            int minAdvance = await config.GetIntAsync(ConfigCodes.ReservationMinAdvanceMinutes, 120, ct);
            int gap = await config.GetIntAsync(ConfigCodes.ReservationTimeSlotGapMinutes, 30, ct);

            return Result.Success(new Response(minAdvance, gap, clock.UtcNow));
        }
    }
}
