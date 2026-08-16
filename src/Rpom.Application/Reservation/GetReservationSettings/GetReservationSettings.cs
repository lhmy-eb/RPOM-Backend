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
    public sealed record Response(int MinAdvanceMinutes, DateTime ServerNow);

    internal sealed class Handler(IConfigValueService config, IDateTimeProvider clock)
        : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            // The fallback mirrors CreateReservation.cs exactly; a different default here would
            // make the UI disagree with the server. The slot gap is not published: marks arrive
            // ready-made from GetReservationSlotsForDate, so the client never steps time itself.
            int minAdvance = await config.GetIntAsync(ConfigCodes.ReservationMinAdvanceMinutes, 120, ct);

            return Result.Success(new Response(minAdvance, clock.UtcNow));
        }
    }
}
