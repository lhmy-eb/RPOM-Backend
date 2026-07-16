using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.CashDocuments.ListCashDocuments;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Cashier.CashDocuments;

internal sealed class ListCashDocumentsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cash-documents",
                async (
                    long? cashDrawerSessionId,
                    int? counterId,
                    string? direction,
                    DateOnly? fromDate,
                    DateOnly? toDate,
                    string? status,
                    ISender sender,
                    CancellationToken ct) =>
                {
                    Result<IReadOnlyList<ListCashDocuments.Response>> result = await sender.Send(
                        new ListCashDocuments.Query(cashDrawerSessionId, counterId, direction, fromDate, toDate, status),
                        ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.CashDocumentView)
            .Produces<ApiResult<IReadOnlyList<ListCashDocuments.Response>>>()
            .WithTags("CashDocuments")
            .WithName("ListCashDocuments")
            .WithSummary("List cash vouchers (phiếu thu/chi) with optional filters.")
            .WithDescription("""
    Request: query cashDrawerSessionId?, counterId?, direction? (RECEIVE|PAYMENT), fromDate?,
    toDate?, status? (ACTIVE|VOIDED). Response: 200 OK — JSON array of ListCashDocuments.Response,
    newest first.
""");
    }
}
