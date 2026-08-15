using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Reservation.GetAllReservations;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Cashier.Reservations;

internal sealed class GetAllReservationsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/reservations/all",
                async (int? counterId, DateOnly date, string? status, ISender sender, CancellationToken ct) =>
                {
                    Result<GetAllReservations.Response> result =
                        await sender.Send(new GetAllReservations.Query(counterId, date, status), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ReservationView)
            .WithTags("Reservations")
            .WithName("GetAllReservations")
            .WithSummary("Day-filtered reservation list across counters — counterId optional, date required.");
    }
}
