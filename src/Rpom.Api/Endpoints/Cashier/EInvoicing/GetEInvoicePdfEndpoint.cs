using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.EInvoicing.GetEInvoicePdf;

namespace Rpom.Api.Endpoints.Cashier.EInvoicing;

internal sealed class GetEInvoicePdfEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cashier/einvoice/{ticketId:long}/pdf",
                async (long ticketId, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetEInvoicePdf.Query(ticketId), ct);
                    // Map by ErrorType instead of hardcoding one status: EInvoice.NotFound is
                    // Error.NotFound (404) while EInvoice.NotPublished is Error.Conflict (409).
                    return result.IsSuccess
                        ? Microsoft.AspNetCore.Http.Results.File(result.Value, "application/pdf", $"hoadon-{ticketId}.pdf")
                        : CustomResults.Problem(result);
                })
            .RequireAuthorization(Permissions.EInvoiceView)
            .WithTags("EInvoice")
            .WithName("GetEInvoicePdf")
            .Produces(StatusCodes.Status200OK, contentType: "application/pdf")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Tải PDF hóa đơn từ MInvoice (chỉ khi đã phát hành)");
    }
}
