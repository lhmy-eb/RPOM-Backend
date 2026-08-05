using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Ai.RestaurantContext.UpdateRestaurantContext;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Ai;

internal sealed class UpdateAiContextEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("api/erp/ai-context",
                async ([FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    Result<UpdateRestaurantContext.Response> result =
                        await sender.Send(new UpdateRestaurantContext.Command(request.Content), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.MasterDataManage)
            .WithTags("AiRestaurantContext")
            .WithName("UpdateAiContext")
            .WithSummary("Set the free-text operating context the lock-suggestion LLM reads.");
    }

    internal sealed record Request(string Content);
}
