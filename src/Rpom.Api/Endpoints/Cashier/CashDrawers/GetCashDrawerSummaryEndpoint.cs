using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.CashDrawers.GetCashDrawerSummary;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Cashier.CashDrawers;

internal sealed class GetCashDrawerSummaryEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cash-drawers/{id:long}/summary",
                async (long id, ISender sender, CancellationToken ct) =>
                {
                    Result<GetCashDrawerSummary.Response> result =
                        await sender.Send(new GetCashDrawerSummary.Query(id), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.CashDrawerViewSummary)
            .WithTags("CashDrawers")
            .WithName("GetCashDrawerSummary")
            .Produces<ApiResult<GetCashDrawerSummary.Response>>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Get financial summary for a cash drawer session.")
            .WithDescription("""
    Request: route id (long). Response: 200 OK — JSON GetCashDrawerSummary.Response
    with bills, revenue breakdown, cash flow, and expected closing cash.
""");
    }
}
