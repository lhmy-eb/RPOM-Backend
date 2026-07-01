using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.SavePrintConfig;

namespace Rpom.Api.Endpoints.Cashier.Printing;

internal sealed class SavePrintConfigEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("api/cashier/print-config",
                async ([FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new SavePrintConfig.Command(
                        request.CounterId, request.KitchenStationId, request.PrintType, request.PrinterName), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintConfigManage)
            .WithTags("Printing")
            .WithName("SavePrintConfig")
            .Produces<ApiResult<SavePrintConfig.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Save the printer mapping for a (scope, print type).");
    }

    internal sealed record Request(int? CounterId, int? KitchenStationId, string PrintType, string PrinterName);
}
