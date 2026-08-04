using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Ai.Monitor.ListAiConversations;

namespace Rpom.Api.Endpoints.Erp.Ai;

internal sealed class ListAiConversationsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/ai/monitor/conversations",
                async (int? take, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new ListAiConversations.Query(take ?? 100), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.AiMonitor)
            .WithTags("AiMonitor")
            .WithName("ListAiConversations");
    }
}
