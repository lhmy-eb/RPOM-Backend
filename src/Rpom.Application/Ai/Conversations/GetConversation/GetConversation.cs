using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Ai;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.Conversations.GetConversation;

public static class GetConversation
{
    public sealed record Query(long ConversationId) : IQuery<Response>;

    public sealed record Response(long ConversationId, string? Title, IReadOnlyList<Turn> Turns);

    public sealed record Turn(string Role, string Content, IReadOnlyList<AiVisualization>? Visualizations);

    internal sealed class Handler(IDbContext db, ICurrentStaff currentStaff) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query q, CancellationToken ct)
        {
            int me = currentStaff.StaffAccountId;
            var convo = await db.AiConversations
                .FirstOrDefaultAsync(c => c.Id == q.ConversationId && c.OwnerStaffId == me, ct);
            if (convo is null)
                return Result.Failure<Response>(Error.NotFound("AiConversation.NotFound", "Không tìm thấy cuộc trò chuyện."));

            var msgs = await db.AiMessages
                .Where(m => m.ConversationId == q.ConversationId
                    && (m.Role == AiMessageRole.User || m.Role == AiMessageRole.Assistant))
                .OrderBy(m => m.SequenceNumber)
                .Select(m => new { m.Role, m.Content, m.VisualizationsJson })
                .ToListAsync(ct);

            var turns = msgs.Select(m => new Turn(
                m.Role,
                m.Content,
                m.VisualizationsJson is null
                    ? null
                    : JsonSerializer.Deserialize<List<AiVisualization>>(m.VisualizationsJson))).ToList();

            return Result.Success(new Response(convo.Id, convo.Title, turns));
        }
    }
}
