using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Ai.Conversations.GetConversation;

namespace Rpom.Api.Endpoints.Erp.Ai;

internal sealed class GetConversationEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/ai/conversations/{id:long}",
                async (long id, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetConversation.Query(id), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.AiAsk)
            .WithTags("Ai")
            .WithName("GetConversation");
    }
}
