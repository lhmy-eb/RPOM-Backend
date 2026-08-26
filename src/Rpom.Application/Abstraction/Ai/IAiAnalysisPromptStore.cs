using Rpom.Domain.Ai;

namespace Rpom.Application.Abstraction.Ai;

public interface IAiAnalysisPromptStore
{
    Task<AiAnalysisPromptVersion> AppendAsync(
        string scopeKey,
        string scope,
        string? reportType,
        string content,
        int actorId,
        long? restoredFromId,
        CancellationToken ct);
}
