using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.CashDocuments.GetCashDocument;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Cashier.CashDocuments;

internal sealed class GetCashDocumentEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cash-documents/{id:long}",
                async (long id, ISender sender, CancellationToken ct) =>
                {
                    Result<GetCashDocument.Response> result =
                        await sender.Send(new GetCashDocument.Query(id), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.CashDocumentView)
            .Produces<ApiResult<GetCashDocument.Response>>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithTags("CashDocuments")
            .WithName("GetCashDocument")
            .WithSummary("Get a single cash voucher (phiếu thu/chi) by id.")
            .WithDescription("Request: route id (long). Response: 200 OK — JSON GetCashDocument.Response.");
    }
}
