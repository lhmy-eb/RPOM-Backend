using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.Chat;

public static class SendChatMessage
{
    public sealed record Command(
        long? ConversationId,
        string Message,
        ReportAnalysisContext? ReportContext) : ICommand<Response>, INonTransactionalCommand;

    public sealed record Response(
        long ConversationId, string Narrative, IReadOnlyList<AiVisualization> Visualizations);

    internal sealed class Handler(IAgentService agent, ICurrentStaff currentStaff) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command c, CancellationToken ct)
        {
            IReadOnlySet<string> effectivePermissions = currentStaff.GetPermissions().ToHashSet(StringComparer.Ordinal);
            try
            {
                AgentTurnResult r = await agent.RunAsync(
                    currentStaff.StaffAccountId,
                    effectivePermissions,
                    c.ConversationId,
                    c.Message,
                    c.ReportContext,
                    ct);
                return Result.Success(new Response(r.ConversationId, r.Narrative, r.Visualizations));
            }
            catch (AgentRequestException exception)
            {
                return Result.Failure<Response>(exception.Error);
            }
        }
    }
}
