using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.GetKitchenStationPrinters;

namespace Rpom.Api.Endpoints.Kitchen.Printing;

internal sealed class GetKitchenStationPrintersEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/kitchen/printers",
                async ([FromQuery] int kitchenStationId, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(
                        new GetKitchenStationPrinters.Query(kitchenStationId), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintConfigManage)
            .WithTags("Printing")
            .WithName("GetKitchenStationPrinters")
            .Produces<ApiResult<GetKitchenStationPrinters.Response>>(StatusCodes.Status200OK)
            .WithSummary("List active registered printers for a kitchen station.");
    }
}
