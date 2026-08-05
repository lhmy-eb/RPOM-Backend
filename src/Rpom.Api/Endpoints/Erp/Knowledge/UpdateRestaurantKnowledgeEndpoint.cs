using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Ai.Knowledge.UpdateRestaurantKnowledge;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Knowledge;

internal sealed class UpdateRestaurantKnowledgeEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("api/ai/knowledge/{id:long}",
                async (long id, [FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    Result<UpdateRestaurantKnowledge.Response> result = await sender.Send(
                        new UpdateRestaurantKnowledge.Command(id, request.Title, request.Content, request.IsActive), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.AiKnowledgeManage)
            .WithTags("AiKnowledge")
            .WithName("UpdateRestaurantKnowledge")
            .Produces<ApiResult<UpdateRestaurantKnowledge.Response>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Update a restaurant knowledge article.")
            .WithDescription(
                "Request: route id (long); JSON body { title:string, content:string, isActive:bool }. Response: 200 OK — JSON UpdateRestaurantKnowledge.Response. Re-embeds into RagDocumentChunk on save.");
    }

    internal sealed record Request(string Title, string Content, bool IsActive);
}
