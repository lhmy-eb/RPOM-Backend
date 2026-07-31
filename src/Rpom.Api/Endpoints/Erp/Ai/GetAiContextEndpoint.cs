using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Ai.RestaurantContext.GetRestaurantContext;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Ai;

internal sealed class GetAiContextEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/erp/ai-context", async (ISender sender, CancellationToken ct) =>
            {
                Result<GetRestaurantContext.Response> result =
                    await sender.Send(new GetRestaurantContext.Query(), ct);
                return result.MatchOk();
            })
            .RequireAuthorization(Permissions.MasterDataView)
            .WithTags("AiRestaurantContext")
            .WithName("GetAiContext")
            .WithSummary("Get the free-text operating context the lock-suggestion LLM reads.");
    }
}
