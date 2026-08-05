using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Ai.Knowledge.ListRestaurantKnowledge;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Knowledge;

internal sealed class ListRestaurantKnowledgeEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/ai/knowledge",
                async (ISender sender, CancellationToken ct) =>
                {
                    Result<IReadOnlyList<ListRestaurantKnowledge.Response>> result =
                        await sender.Send(new ListRestaurantKnowledge.Query(), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.AiKnowledgeManage)
            .WithTags("AiKnowledge")
            .WithName("ListRestaurantKnowledge")
            .Produces<ApiResult<IReadOnlyList<ListRestaurantKnowledge.Response>>>()
            .WithSummary("List restaurant knowledge articles.")
            .WithDescription("Response: 200 OK — JSON array of ListRestaurantKnowledge.Response, ordered by UpdatedAt desc.");
    }
}
