using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.CashDocuments.CreatePayment;

namespace Rpom.Api.Endpoints.Cashier.CashDocuments;

internal sealed class CreatePaymentEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/cash-documents/payment",
            async ([FromBody] Request request, ISender sender, CancellationToken ct) =>
            {
                var result = await sender.Send(
                    new CreatePayment.Command(
                        request.CounterId, request.DocumentTypeId, request.Amount,
                        request.PartyName, request.Description),
                    ct);
                return result.MatchCreated(r => $"/api/cash-documents/{r.DocumentId}");
            })
            .RequireAuthorization(Permissions.CashDocumentCreatePayment)
            .Produces<ApiResult<CreatePayment.Response>>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithTags("CashDocuments")
            .WithName("CreatePayment")
            .WithSummary("Create a cash payment voucher (phiếu chi).")
            .WithDescription("""
    Request: JSON body { counterId:int, documentTypeId:int, amount:decimal, partyName?:string,
    description?:string }. Requires an OPEN CashDrawerSession at the counter and a
    PAYMENT-direction DocumentType. Response: 201 Created — Location header; JSON body with new
    document id.
""");
    }

    internal sealed record Request(int CounterId, int DocumentTypeId, decimal Amount, string? PartyName, string? Description);
}
