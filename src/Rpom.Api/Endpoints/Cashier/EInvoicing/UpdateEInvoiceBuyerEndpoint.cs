using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.EInvoicing.UpdateEInvoiceBuyer;

namespace Rpom.Api.Endpoints.Cashier.EInvoicing;

internal sealed class UpdateEInvoiceBuyerEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("api/cashier/einvoice/{ticketId:long}/buyer",
            async (long ticketId, [FromBody] Request request, ISender sender, CancellationToken ct) =>
            {
                var result = await sender.Send(
                    new UpdateEInvoiceBuyer.Command(
                        ticketId,
                        request.CustomerName,
                        request.TaxCode,
                        request.Address,
                        request.Email,
                        request.PhoneNumber,
                        request.Cccd),
                    ct);
                return result.MatchOk();
            })
            .RequireAuthorization(Permissions.EInvoiceUpdateBuyer)
            .Produces<ApiResult<UpdateEInvoiceBuyer.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithTags("EInvoice")
            .WithName("UpdateEInvoiceBuyer")
            .WithSummary("Cập nhật thông tin người mua trên HĐĐT (chỉ khi chưa phát hành)");
    }

    internal sealed record Request(
        string CustomerName,
        string? TaxCode,
        string? Address,
        string? Email,
        string? PhoneNumber,
        string? Cccd);
}
