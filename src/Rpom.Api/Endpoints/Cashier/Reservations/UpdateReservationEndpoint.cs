using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Reservation.UpdateReservation;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Cashier.Reservations;

internal sealed class UpdateReservationEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("api/reservations/{reservationId:long}",
                async (long reservationId, [FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    Result<UpdateReservation.Response> result = await sender.Send(new UpdateReservation.Command(
                        reservationId, request.Version, request.TargetTime, request.CustomerName,
                        request.CustomerPhone, request.GuestCount, request.Note, request.TableIds), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ReservationUpdate)
            .WithTags("Reservations")
            .WithName("UpdateReservation")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Edit a still-PENDING BOOKED reservation (customer info, time, tables; counter may change).");
    }

    internal sealed record Request(
        int Version, DateTime TargetTime, string CustomerName, string CustomerPhone,
        short GuestCount, string? Note, IReadOnlyList<int> TableIds);
}
