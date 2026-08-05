using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Ai.Knowledge.DeleteRestaurantKnowledge;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Knowledge;

internal sealed class DeleteRestaurantKnowledgeEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapDelete("api/ai/knowledge/{id:long}",
                async (long id, ISender sender, CancellationToken ct) =>
                {
                    Result result = await sender.Send(new DeleteRestaurantKnowledge.Command(id), ct);
                    return result.MatchNoContent();
                })
            .RequireAuthorization(Permissions.AiKnowledgeManage)
            .WithTags("AiKnowledge")
            .WithName("DeleteRestaurantKnowledge")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Delete a restaurant knowledge article.")
            .WithDescription("Request: route id (long). Response: 204 No Content. Also removes its indexed RagDocumentChunk rows.");
    }
}
