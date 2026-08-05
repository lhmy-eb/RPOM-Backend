using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Ai;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.Monitor.GetAiUsageStats;

/// <summary>
///     Admin usage/health summary over a trailing window — for the "AI monitor" ERP screen
///     (Permissions.AiMonitor, Owner/Manager only). Windowed rows are small at restaurant scale,
///     so percentile math runs in memory after pulling LatencyMs values.
/// </summary>
public static class GetAiUsageStats
{
    public sealed record Query(int Days = 7) : IQuery<Response>;

    public sealed record Response(
        int ConversationCount,
        int MessageCount,
        int ToolCallCount,
        int ToolErrorCount,
        double ToolErrorRate,
        double AvgToolLatencyMs,
        int? P95ToolLatencyMs,
        long TotalTokens,
        IReadOnlyList<ToolUsage> TopTools);

    public sealed record ToolUsage(string ToolName, int Count, int ErrorCount, double AvgLatencyMs);

    internal sealed class Handler(IDbContext db, IDateTimeProvider clock) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query q, CancellationToken ct)
        {
            DateTime since = clock.UtcNow.AddDays(-q.Days);

            int conversationCount = await db.AiConversations
                .Where(c => c.CreatedAt >= since)
                .CountAsync(ct);

            int messageCount = await db.AiMessages
                .Where(m => m.CreatedAt >= since)
                .CountAsync(ct);

            long totalTokens = await db.AiMessages
                .Where(m => m.CreatedAt >= since && m.TokenCount != null)
                .SumAsync(m => (long)m.TokenCount!.Value, ct);

            var toolLogs = await db.AiToolCallLogs
                .Where(tc => tc.CreatedAt >= since)
                .Select(tc => new { tc.ToolName, tc.Status, tc.LatencyMs })
                .ToListAsync(ct);

            int toolCallCount = toolLogs.Count;
            int toolErrorCount = toolLogs.Count(tc => tc.Status != AiToolCallStatus.Success);
            double toolErrorRate = toolCallCount == 0 ? 0 : (double)toolErrorCount / toolCallCount;

            var latencies = toolLogs
                .Where(tc => tc.LatencyMs.HasValue)
                .Select(tc => tc.LatencyMs!.Value)
                .OrderBy(v => v)
                .ToList();

            double avgToolLatencyMs = latencies.Count == 0 ? 0 : latencies.Average();
            int? p95ToolLatencyMs = latencies.Count == 0
                ? null
                : latencies[Math.Min(latencies.Count - 1, (int)Math.Ceiling(0.95 * latencies.Count) - 1)];

            var topTools = toolLogs
                .GroupBy(tc => tc.ToolName)
                .Select(g => new ToolUsage(
                    g.Key,
                    g.Count(),
                    g.Count(tc => tc.Status != AiToolCallStatus.Success),
                    g.Where(tc => tc.LatencyMs.HasValue).Select(tc => (double)tc.LatencyMs!.Value).DefaultIfEmpty(0).Average()))
                .OrderByDescending(t => t.Count)
                .Take(8)
                .ToList();

            return Result.Success(new Response(
                conversationCount,
                messageCount,
                toolCallCount,
                toolErrorCount,
                toolErrorRate,
                avgToolLatencyMs,
                p95ToolLatencyMs,
                totalTokens,
                topTools));
        }
    }
}
