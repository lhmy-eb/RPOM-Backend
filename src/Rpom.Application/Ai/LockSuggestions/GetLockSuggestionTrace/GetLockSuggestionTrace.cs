using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Ai;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.LockSuggestions.GetLockSuggestionTrace;

/// <summary>
///     Full AI call trace behind one lock-suggestion — the "here is what the AI saw, called, and
///     why it overrode the algorithm" evidence (spec §7). Most suggestions today never reach the
///     LLM (below the gain gate, or LLM unavailable) — <c>AiConversationId</c> is then null, which
///     is NOT an error: the header still returns, just with an empty message list.
/// </summary>
public static class GetLockSuggestionTrace
{
    public sealed record Query(long SuggestionId) : IQuery<Response>;

    public sealed record Response(
        long SuggestionId,
        string Status,
        string? LlmVerdict,
        decimal OrProjectedGain,
        decimal? LlmProjectedGain,
        bool IsBelowOrBaseline,
        string? AiModel,
        int? AiLatencyMs,
        int? AiTokenCount,
        IReadOnlyList<Message> Messages);

    public sealed record Message(
        int SequenceNumber,
        string Role,
        string Content,
        int? TokenCount,
        IReadOnlyList<ToolCall> ToolCalls);

    public sealed record ToolCall(
        string ToolName,
        string InputJson,
        string? OutputJson,
        string Status,
        string? ErrorMessage,
        int? LatencyMs);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query query, CancellationToken ct)
        {
            var suggestion = await db.LockSuggestions.AsNoTracking()
                .Where(s => s.Id == query.SuggestionId)
                .Select(s => new
                {
                    s.Id,
                    s.Status,
                    s.LlmVerdict,
                    s.OrProjectedGain,
                    s.LlmProjectedGain,
                    s.IsBelowOrBaseline,
                    s.AiModel,
                    s.AiLatencyMs,
                    s.AiTokenCount,
                    s.AiConversationId,
                })
                .FirstOrDefaultAsync(ct);

            if (suggestion is null) return Result.Failure<Response>(LockSuggestionErrors.NotFound);

            if (suggestion.AiConversationId is null)
            {
                return Result.Success(new Response(
                    suggestion.Id, suggestion.Status, suggestion.LlmVerdict,
                    suggestion.OrProjectedGain, suggestion.LlmProjectedGain, suggestion.IsBelowOrBaseline,
                    suggestion.AiModel, suggestion.AiLatencyMs, suggestion.AiTokenCount,
                    []));
            }

            var messages = await db.AiMessages.AsNoTracking()
                .Where(m => m.ConversationId == suggestion.AiConversationId)
                .OrderBy(m => m.SequenceNumber)
                .Select(m => new
                {
                    m.SequenceNumber,
                    m.Role,
                    m.Content,
                    m.TokenCount,
                    ToolCalls = m.ToolCalls.OrderBy(t => t.Id).Select(t => new
                    {
                        t.ToolName,
                        t.InputJson,
                        t.OutputJson,
                        t.Status,
                        t.ErrorMessage,
                        t.LatencyMs,
                    }).ToList(),
                })
                .ToListAsync(ct);

            var result = messages.Select(m => new Message(
                m.SequenceNumber, m.Role, m.Content, m.TokenCount,
                m.ToolCalls.Select(t => new ToolCall(
                    t.ToolName, t.InputJson, t.OutputJson, t.Status, t.ErrorMessage, t.LatencyMs)).ToList()
            )).ToList();

            return Result.Success(new Response(
                suggestion.Id, suggestion.Status, suggestion.LlmVerdict,
                suggestion.OrProjectedGain, suggestion.LlmProjectedGain, suggestion.IsBelowOrBaseline,
                suggestion.AiModel, suggestion.AiLatencyMs, suggestion.AiTokenCount,
                result));
        }
    }
}
