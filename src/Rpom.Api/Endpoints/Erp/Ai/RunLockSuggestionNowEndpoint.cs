using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Ai.LockSuggestions.RunLockSuggestionPipeline;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Ai;

internal sealed class RunLockSuggestionNowEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/erp/ai-lock-suggestions/run-now", async (ISender sender, CancellationToken ct) =>
            {
                Result<RunLockSuggestionPipeline.Response> result =
                    await sender.Send(new RunLockSuggestionPipeline.Command(Force: true), ct);
                return result.MatchOk();
            })
            .RequireAuthorization(Permissions.AiLockSuggestionManage)
            .WithTags("LockSuggestions")
            .WithName("RunLockSuggestionNow")
            .WithSummary("Run the AI lock-suggestion pipeline immediately (demo/ops).");
    }
}
