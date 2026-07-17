using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.RegisterPrinters;

namespace Rpom.Api.Endpoints.System.Printing;

internal sealed class RegisterPrintersEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/print/printers/register",
                async ([FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    var infos = request.Printers.Select(p => new RegisterPrinters.PrinterInfo(p.PrinterName, p.IpAddress)).ToList();
                    var result = await sender.Send(new RegisterPrinters.Command(
                        request.CounterId, request.KitchenStationId, infos), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintServiceAccess)
            .WithTags("Printing")
            .WithName("RegisterPrinters")
            .Produces<ApiResult<RegisterPrinters.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Print Service registers the Windows printers it sees for its scope.");
    }

    internal sealed record Request(int? CounterId, int? KitchenStationId, IReadOnlyList<PrinterDto> Printers);
    internal sealed record PrinterDto(string PrinterName, string? IpAddress);
}
