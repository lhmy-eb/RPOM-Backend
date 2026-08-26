using Rpom.Domain.Common;

namespace Rpom.Application.Abstraction.Ai;

/// <summary>
///     Runs one assistant turn. Manual chat drives the Azure tool-calling loop; report analysis
///     uses its supplied snapshot without tools. Returns the grounded narrative plus any manual
///     chat visualizations requested through presentReport.
/// </summary>
public interface IAgentService
{
    Task<AgentTurnResult> RunAsync(
        int ownerStaffId,
        IReadOnlySet<string> effectivePermissions,
        long? conversationId,
        string userMessage,
        ReportAnalysisContext? reportContext,
        CancellationToken ct);
}

public sealed record AgentTurnResult(
    long ConversationId,
    string Narrative,
    IReadOnlyList<AiVisualization> Visualizations);

public sealed class AgentRequestException(Error error) : Exception(error.Description)
{
    public Error Error { get; } = error;
}
