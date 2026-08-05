using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Ai.LockSuggestions.GetLockSuggestionTrace;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Ai;

internal sealed class GetLockSuggestionTraceEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/erp/ai-lock-suggestions/{id:long}/trace",
                async (long id, ISender sender, CancellationToken ct) =>
                {
                    Result<GetLockSuggestionTrace.Response> result =
                        await sender.Send(new GetLockSuggestionTrace.Query(id), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.AiLockSuggestionManage)
            .WithTags("LockSuggestions")
            .WithName("GetLockSuggestionTrace")
            .WithSummary("Full AI call trace (conversation, messages, tool calls) behind a lock-suggestion.");
    }
}
