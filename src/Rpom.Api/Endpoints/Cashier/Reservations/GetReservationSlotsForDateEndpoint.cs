using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Reservation.GetReservationSlotsForDate;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Cashier.Reservations;

internal sealed class GetReservationSlotsForDateEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cashier/reservation-slots",
                async (DateOnly date, ISender sender, CancellationToken ct) =>
                {
                    Result<GetReservationSlotsForDate.Response> result =
                        await sender.Send(new GetReservationSlotsForDate.Query(date), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ReservationView)
            .WithTags("Reservations")
            .WithName("GetReservationSlotsForDate")
            .Produces<ApiResult<GetReservationSlotsForDate.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Bookable marks for one date, pooled from every active shift.")
            .WithDescription("""
    Request: query date=yyyy-MM-dd.
    Response: 200 OK — { date, slots: ["HH:mm", …] } sorted ascending, no duplicates.
    An overnight shift contributes its tail to the following date, so the caller never has to work
    out which calendar day a mark belongs to.
""");
    }
}
