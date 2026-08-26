using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Ai.AnalysisPrompts.RestorePrompt;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Ai.AnalysisPrompts;

internal sealed class RestoreAnalysisPromptEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/erp/ai-analysis-prompts/{id:long}/restore",
                async (long id, ISender sender, CancellationToken ct) =>
                {
                    Result<RestorePrompt.Response> result = await sender.Send(
                        new RestorePrompt.Command(id), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization()
            .WithTags("AiAnalysisPrompts")
            .WithName("RestoreAnalysisPrompt")
            .WithSummary("Restore an earlier AI analysis prompt version as the active version.");
    }
}
