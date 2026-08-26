namespace Rpom.Application.Abstraction.Ai;

/// <summary>
///     Runs one assistant turn: takes the user's message (and optional existing conversation),
///     drives the Azure tool-calling loop, and returns the grounded narrative plus any
///     visualizations the model asked to render via presentReport.
/// </summary>
public interface IAgentService
{
    Task<AgentTurnResult> RunAsync(
        int ownerStaffId,
        IReadOnlySet<string> effectivePermissions,
        long? conversationId,
        string userMessage,
        CancellationToken ct);
}

public sealed record AgentTurnResult(
    long ConversationId,
    string Narrative,
    IReadOnlyList<AiVisualization> Visualizations);
