using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.CashDocuments.VoidCashDocument;

namespace Rpom.Api.Endpoints.Cashier.CashDocuments;

internal sealed class VoidCashDocumentEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/cash-documents/{id:long}/void",
            async (long id, [FromBody] Request? request, ISender sender, CancellationToken ct) =>
            {
                var result = await sender.Send(new VoidCashDocument.Command(id, request?.Reason), ct);
                return result.MatchOk();
            })
            .RequireAuthorization(Permissions.CashDocumentVoid)
            .Produces<ApiResult<VoidCashDocument.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithTags("CashDocuments")
            .WithName("VoidCashDocument")
            .WithSummary("Void a cash voucher (phiếu thu/chi).")
            .WithDescription("""
    Request: JSON body { reason?:string } (optional). Allowed only while the voucher is ACTIVE
    and its cash drawer session is still OPEN. Soft-cancels — sets Document.Status=VOIDED and
    keeps the Receive/Payment detail row. Response: 200 OK — JSON body with document id + status.
""");
    }

    internal sealed record Request(string? Reason);
}
