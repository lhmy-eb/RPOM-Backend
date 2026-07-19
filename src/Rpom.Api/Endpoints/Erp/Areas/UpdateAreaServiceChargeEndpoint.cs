using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Areas.UpdateAreaServiceCharge;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Areas;

internal sealed class UpdateAreaServiceChargeEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("api/areas/{id:int}/service-charge",
                async (int id, [FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    Result<UpdateAreaServiceCharge.Response> result =
                        await sender.Send(new UpdateAreaServiceCharge.Command(
                            id, request.ServiceChargePercent, request.ServiceChargeVatPercent), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.MasterDataManage)
            .WithTags("Areas")
            .WithName("UpdateAreaServiceCharge")
            .Produces<ApiResult<UpdateAreaServiceCharge.Response>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Set the service-charge percentages for an area.")
            .WithDescription("""
    Request: route id (int); JSON body { serviceChargePercent:decimal, serviceChargeVatPercent:decimal }.
    Both must be within 0..100. Only the two SC percentages change; existing open tickets keep their
    snapshot. Response: 200 OK — JSON UpdateAreaServiceCharge.Response.
""");
    }

    internal sealed record Request(
        decimal ServiceChargePercent,
        decimal ServiceChargeVatPercent);
}
