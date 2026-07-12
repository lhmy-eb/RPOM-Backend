using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.EInvoicing.CancelEInvoice;

namespace Rpom.Api.Endpoints.Cashier.EInvoicing;

internal sealed class CancelEInvoiceEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/cashier/einvoice/{ticketId:long}/cancel",
            async (long ticketId, ISender sender, CancellationToken ct) =>
            {
                var result = await sender.Send(new CancelEInvoice.Command(ticketId), ct);
                return result.MatchOk();
            })
            .RequireAuthorization(Permissions.EInvoiceCancel)
            .Produces<ApiResult<CancelEInvoice.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithTags("EInvoice")
            .WithName("CancelEInvoice")
            .WithSummary("Hủy HĐĐT (PENDING: nội bộ; PUBLISHED: gọi HuyHoaDon)");
    }
}
