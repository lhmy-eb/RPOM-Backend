using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.EInvoicing.LookupBuyerByTaxCode;

namespace Rpom.Api.Endpoints.Cashier.EInvoicing;

internal sealed class LookupBuyerByTaxCodeEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cashier/einvoice/lookup",
            async (string taxCode, ISender sender, CancellationToken ct) =>
            {
                var result = await sender.Send(new LookupBuyerByTaxCode.Query(taxCode), ct);
                return result.MatchOk();
            })
            .RequireAuthorization(Permissions.EInvoiceUpdateBuyer)
            .Produces<ApiResult<LookupBuyerByTaxCode.Response>>(StatusCodes.Status200OK)
            .WithTags("EInvoice")
            .WithName("LookupBuyerByTaxCode")
            .WithSummary("Tra cứu thông tin công ty theo MST (qua QuickMasterAPI)");
    }
}
