using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Reservation.GetReservationSettings;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Cashier.Reservations;

internal sealed class GetReservationSettingsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cashier/reservation-settings",
                async (ISender sender, CancellationToken ct) =>
                {
                    Result<GetReservationSettings.Response> result =
                        await sender.Send(new GetReservationSettings.Query(), ct);
                    return result.MatchOk();
                })
            // Cashier already carries reservation:view, so no account needs a new grant.
            .RequireAuthorization(Permissions.ReservationView)
            .WithTags("Reservations")
            .WithName("GetReservationSettings")
            .Produces<ApiResult<GetReservationSettings.Response>>(StatusCodes.Status200OK)
            .WithSummary("Booking rules the reservation screen needs. Scoped so cashiers never read the full config table.");
    }
}
