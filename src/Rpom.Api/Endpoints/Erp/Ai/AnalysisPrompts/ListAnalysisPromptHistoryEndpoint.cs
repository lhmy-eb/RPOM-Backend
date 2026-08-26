using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Ai.AnalysisPrompts.ListHistory;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Ai.AnalysisPrompts;

internal sealed class ListAnalysisPromptHistoryEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/erp/ai-analysis-prompts/history",
                async (string scope, string? reportType, ISender sender, CancellationToken ct) =>
                {
                    Result<IReadOnlyList<ListHistory.Response>> result = await sender.Send(
                        new ListHistory.Query(scope, reportType), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization()
            .WithTags("AiAnalysisPrompts")
            .WithName("ListAnalysisPromptHistory")
            .WithSummary("List versions for one editable AI analysis prompt.");
    }
}
