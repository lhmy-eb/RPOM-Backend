using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Ai.Knowledge.GetRestaurantKnowledge;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Knowledge;

internal sealed class GetRestaurantKnowledgeEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/ai/knowledge/{id:long}",
                async (long id, ISender sender, CancellationToken ct) =>
                {
                    Result<GetRestaurantKnowledge.Response> result =
                        await sender.Send(new GetRestaurantKnowledge.Query(id), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.AiKnowledgeManage)
            .WithTags("AiKnowledge")
            .WithName("GetRestaurantKnowledge")
            .Produces<ApiResult<GetRestaurantKnowledge.Response>>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Get a restaurant knowledge article by id.")
            .WithDescription("Request: route id (long). Response: 200 OK — JSON GetRestaurantKnowledge.Response.");
    }
}
