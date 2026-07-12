using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.EInvoicing.GetEInvoiceStatus;

namespace Rpom.Api.Endpoints.Cashier.EInvoicing;

internal sealed class GetEInvoiceStatusEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cashier/einvoice/{ticketId:long}",
            async (long ticketId, ISender sender, CancellationToken ct) =>
            {
                var result = await sender.Send(new GetEInvoiceStatus.Query(ticketId), ct);
                return result.MatchOk();
            })
            .RequireAuthorization(Permissions.EInvoiceView)
            .Produces<ApiResult<GetEInvoiceStatus.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithTags("EInvoice")
            .WithName("GetEInvoiceStatus")
            .WithSummary("Trạng thái HĐĐT của ticket (FE polling)");
    }
}
