using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Lookups.GetAreas;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.System.Lookups;

internal sealed class GetAreasEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/lookups/areas", async (ISender sender, CancellationToken ct) =>
            {
                Result<IReadOnlyList<GetAreas.AreaItem>> result = await sender.Send(new GetAreas.Query(), ct);
                return result.MatchOk();
            })
            .RequireAuthorization()
            .WithTags("Lookups")
            .WithName("GetAreas")
            .Produces<ApiResult<IReadOnlyList<GetAreas.AreaItem>>>()
            .WithSummary("List areas for selection lists.")
            .WithDescription("Request: none. Response: 200 OK — JSON array of GetAreas.AreaItem.");
    }
}
