using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Ai.Monitor.GetAiConversationTrace;

namespace Rpom.Api.Endpoints.Erp.Ai;

internal sealed class GetAiConversationTraceEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/ai/monitor/conversations/{id:long}",
                async (long id, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetAiConversationTrace.Query(id), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.AiMonitor)
            .WithTags("AiMonitor")
            .WithName("GetAiConversationTrace");
    }
}
