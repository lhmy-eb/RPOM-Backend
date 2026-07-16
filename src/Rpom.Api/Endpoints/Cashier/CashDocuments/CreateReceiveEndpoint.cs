using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.CashDocuments.CreateReceive;

namespace Rpom.Api.Endpoints.Cashier.CashDocuments;

internal sealed class CreateReceiveEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/cash-documents/receive",
            async ([FromBody] Request request, ISender sender, CancellationToken ct) =>
            {
                var result = await sender.Send(
                    new CreateReceive.Command(
                        request.CounterId, request.DocumentTypeId, request.Amount,
                        request.PartyName, request.Description),
                    ct);
                return result.MatchCreated(r => $"/api/cash-documents/{r.DocumentId}");
            })
            .RequireAuthorization(Permissions.CashDocumentCreateReceive)
            .Produces<ApiResult<CreateReceive.Response>>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithTags("CashDocuments")
            .WithName("CreateReceive")
            .WithSummary("Create a cash receive voucher (phiếu thu).")
            .WithDescription("""
    Request: JSON body { counterId:int, documentTypeId:int, amount:decimal, partyName?:string,
    description?:string }. Requires an OPEN CashDrawerSession at the counter and a
    RECEIVE-direction DocumentType. Response: 201 Created — Location header; JSON body with new
    document id.
""");
    }

    internal sealed record Request(int CounterId, int DocumentTypeId, decimal Amount, string? PartyName, string? Description);
}
