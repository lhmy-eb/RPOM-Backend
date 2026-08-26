using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Ai.AnalysisPrompts.GetSettings;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Ai.AnalysisPrompts;

internal sealed class GetAnalysisPromptSettingsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/erp/ai-analysis-prompts", async (ISender sender, CancellationToken ct) =>
            {
                Result<GetSettings.Response> result = await sender.Send(new GetSettings.Query(), ct);
                return result.MatchOk();
            })
            .RequireAuthorization()
            .WithTags("AiAnalysisPrompts")
            .WithName("GetAnalysisPromptSettings")
            .WithSummary("Get editable AI analysis prompts and report prompt settings.");
    }
}
