using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Kitchen.GetKitchenOrderHistory;

namespace Rpom.Api.Endpoints.Kitchen;

internal sealed class GetKitchenOrderHistoryEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/kitchen/orders/history",
                async ([FromQuery] DateOnly? date, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetKitchenOrderHistory.Query(date), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.KdsView)
            .Produces<ApiResult<GetKitchenOrderHistory.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithTags("Kitchen")
            .WithName("GetKitchenOrderHistory")
            .WithSummary("Kitchen order history for a day (finished DONE/CANCELLED items) — the complement of the live KDS feed.");
    }
}
