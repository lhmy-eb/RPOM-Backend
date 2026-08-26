using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Ai.AnalysisPrompts.SavePrompt;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.Erp.Ai.AnalysisPrompts;

internal sealed class SaveAnalysisPromptEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("api/erp/ai-analysis-prompts",
                async ([FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    Result<SavePrompt.Response> result = await sender.Send(
                        new SavePrompt.Command(request.Scope, request.ReportType, request.Content), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization()
            .WithTags("AiAnalysisPrompts")
            .WithName("SaveAnalysisPrompt")
            .WithSummary("Save a new version of an editable AI analysis prompt.");
    }

    internal sealed record Request(string Scope, string? ReportType, string Content);
}
