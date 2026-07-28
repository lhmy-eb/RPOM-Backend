using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Areas.GetAreaServiceCharges;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Areas;

internal sealed class GetAreaServiceChargesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/areas/service-charges",
                async (ISender sender, CancellationToken ct) =>
                {
                    Result<IReadOnlyList<GetAreaServiceCharges.Response>> result =
                        await sender.Send(new GetAreaServiceCharges.Query(), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.MasterDataView)
            .WithTags("Areas")
            .WithName("GetAreaServiceCharges")
            .Produces<ApiResult<IReadOnlyList<GetAreaServiceCharges.Response>>>()
            .WithSummary("List every area with its service-charge percentages, for the SC-per-area window.")
            .WithDescription("""
    Response: 200 OK — JSON array of { areaId, areaName, counterId, counterName, displayOrder,
    isActive, serviceChargePercent, serviceChargeVatPercent }, ordered by counter then displayOrder.
    The client groups by counter.
""");
    }
}
