using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Ai.Conversations.ListConversations;

namespace Rpom.Api.Endpoints.Erp.Ai;

internal sealed class ListConversationsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/ai/conversations",
                async (ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new ListConversations.Query(), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.AiAsk)
            .WithTags("Ai")
            .WithName("ListConversations");
    }
}
