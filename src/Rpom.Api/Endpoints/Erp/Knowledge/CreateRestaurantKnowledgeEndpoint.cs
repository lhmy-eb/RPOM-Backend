using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Ai.Knowledge.CreateRestaurantKnowledge;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Knowledge;

internal sealed class CreateRestaurantKnowledgeEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/ai/knowledge",
                async ([FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    Result<CreateRestaurantKnowledge.Response> result = await sender.Send(
                        new CreateRestaurantKnowledge.Command(request.Title, request.Content, request.IsActive), ct);
                    return result.MatchCreated(u => $"/api/ai/knowledge/{u.Id}");
                })
            .RequireAuthorization(Permissions.AiKnowledgeManage)
            .WithTags("AiKnowledge")
            .WithName("CreateRestaurantKnowledge")
            .Produces<ApiResult<CreateRestaurantKnowledge.Response>>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Create a restaurant knowledge article.")
            .WithDescription(
                "Request: JSON body { title:string, content:string, isActive:bool }. Response: 201 Created — Location header; JSON body with new article id. Auto-embeds into RagDocumentChunk on save.");
    }

    internal sealed record Request(string Title, string Content, bool IsActive);
}
