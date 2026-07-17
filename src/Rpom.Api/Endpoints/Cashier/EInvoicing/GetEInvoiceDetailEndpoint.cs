using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.EInvoicing.GetEInvoiceDetail;

namespace Rpom.Api.Endpoints.Cashier.EInvoicing;

internal sealed class GetEInvoiceDetailEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cashier/einvoice/{ticketId:long}/detail",
                async (long ticketId, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetEInvoiceDetail.Query(ticketId), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.EInvoiceView)
            .WithTags("EInvoice")
            .WithName("GetEInvoiceDetail")
            .Produces<ApiResult<GetEInvoiceDetail.Response>>()
            .WithSummary("Chi tiết hóa đơn (header + dòng hàng) cho modal");
    }
}
