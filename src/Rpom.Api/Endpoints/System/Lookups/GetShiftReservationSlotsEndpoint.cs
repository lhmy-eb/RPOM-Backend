using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Lookups.GetShiftReservationSlots;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.System.Lookups;

internal sealed class GetShiftReservationSlotsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/lookups/shifts/{shiftId:int}/reservation-slots",
                async (int shiftId, ISender sender, CancellationToken ct) =>
                {
                    Result<GetShiftReservationSlots.Response> result =
                        await sender.Send(new GetShiftReservationSlots.Query(shiftId), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization()
            .WithTags("Lookups")
            .WithName("GetShiftReservationSlots")
            .Produces<ApiResult<GetShiftReservationSlots.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Reservation time marks derived from a shift's Begin/End, stepped by "
                + "reservation.time_slot_gap_minutes. Marks run from BeginTime, kept while < EndTime "
                + "(last mark + gap always ≥ EndTime). Slots are \"HH:mm\" strings.");
    }
}
