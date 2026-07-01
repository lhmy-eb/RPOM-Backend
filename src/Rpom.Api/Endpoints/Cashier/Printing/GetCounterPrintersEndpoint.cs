using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.GetCounterPrinters;

namespace Rpom.Api.Endpoints.Cashier.Printing;

internal sealed class GetCounterPrintersEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cashier/printers",
                async ([FromQuery] int counterId, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetCounterPrinters.Query(counterId), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintConfigManage)
            .WithTags("Printing")
            .WithName("GetCounterPrinters")
            .Produces<ApiResult<GetCounterPrinters.Response>>(StatusCodes.Status200OK)
            .WithSummary("List active registered printers for a counter.");
    }
}
