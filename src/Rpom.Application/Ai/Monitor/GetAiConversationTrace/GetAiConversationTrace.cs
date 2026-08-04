using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.Monitor.GetAiConversationTrace;

/// <summary>
///     Admin full-trace view of a single conversation (all roles — USER/ASSISTANT/TOOL_CALL/SYSTEM
///     — plus per-tool-call latency/status/error) for the "AI monitor" ERP screen
///     (Permissions.AiMonitor, Owner/Manager only). No owner filter — admin can inspect any user's chat.
/// </summary>
public static class GetAiConversationTrace
{
    public sealed record Query(long ConversationId) : IQuery<Response>;

    public sealed record Response(
        long Id,
        string? Title,
        string? OwnerName,
        string Status,
        DateTime StartedAt,
        DateTime? EndedAt,
        IReadOnlyList<MessageTrace> Messages);

    public sealed record MessageTrace(
        long Id,
        string Role,
        string Content,
        int SequenceNumber,
        int? TokenCount,
        bool HasVisualization,
        DateTime CreatedAt,
        IReadOnlyList<ToolCallTrace> ToolCalls);

    public sealed record ToolCallTrace(
        long Id,
        string ToolName,
        string InputJson,
        string? OutputJson,
        string Status,
        string? ErrorMessage,
        int? LatencyMs,
        DateTime CreatedAt);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query q, CancellationToken ct)
        {
            var convo = await db.AiConversations
                .Include(c => c.OwnerStaff)
                .FirstOrDefaultAsync(c => c.Id == q.ConversationId, ct);

            if (convo is null)
            {
                return Result.Failure<Response>(
                    Error.NotFound("AiConversation.NotFound", "Không tìm thấy cuộc trò chuyện."));
            }

            var messages = await db.AiMessages
                .Where(m => m.ConversationId == q.ConversationId)
                .Include(m => m.ToolCalls)
                .OrderBy(m => m.SequenceNumber)
                .ToListAsync(ct);

            var messageTraces = messages
                .Select(m => new MessageTrace(
                    m.Id,
                    m.Role,
                    m.Content,
                    m.SequenceNumber,
                    m.TokenCount,
                    m.VisualizationsJson != null,
                    m.CreatedAt,
                    m.ToolCalls
                        .OrderBy(tc => tc.Id)
                        .Select(tc => new ToolCallTrace(
                            tc.Id,
                            tc.ToolName,
                            tc.InputJson,
                            tc.OutputJson,
                            tc.Status,
                            tc.ErrorMessage,
                            tc.LatencyMs,
                            tc.CreatedAt))
                        .ToList()))
                .ToList();

            return Result.Success(new Response(
                convo.Id,
                convo.Title,
                convo.OwnerStaff?.FullName,
                convo.Status,
                convo.StartedAt,
                convo.EndedAt,
                messageTraces));
        }
    }
}
