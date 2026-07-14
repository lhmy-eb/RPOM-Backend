using MediatR;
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
                    return result.IsSuccess
                        ? Microsoft.AspNetCore.Http.Results.File(result.Value, "application/pdf", $"hoadon-{ticketId}.pdf")
                        : Microsoft.AspNetCore.Http.Results.Problem(
                            title: result.Error.Code,
                            detail: result.Error.Description,
                            statusCode: StatusCodes.Status409Conflict);
                })
            .RequireAuthorization(Permissions.EInvoiceView)
            .WithTags("EInvoice")
            .WithName("GetEInvoicePdf")
            .Produces(StatusCodes.Status200OK, contentType: "application/pdf")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Tải PDF hóa đơn từ MInvoice (chỉ khi đã phát hành)");
    }
}
