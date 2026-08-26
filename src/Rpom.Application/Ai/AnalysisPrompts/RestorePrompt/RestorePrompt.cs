using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Ai;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.AnalysisPrompts.RestorePrompt;

public static class RestorePrompt
{
    public sealed record Command(long Id) : ICommand<Response>;

    public sealed record Response(
        long Id,
        string Content,
        int VersionNumber,
        long? RestoredFromId,
        string CreatedByFullName,
        DateTime CreatedAt);

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IAiAnalysisPromptStore store) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            Result access = await AiAnalysisPromptAccess.EnsureAsync(db, currentStaff, ct);
            if (access.IsFailure)
            {
                return Result.Failure<Response>(access.Error);
            }

            AiAnalysisPromptVersion? source = await db.AiAnalysisPromptVersions
                .SingleOrDefaultAsync(x => x.Id == request.Id, ct);
            if (source is null)
            {
                return Result.Failure<Response>(Error.NotFound(
                    "AiAnalysisPrompt.NotFound",
                    "Không tìm thấy phiên bản prompt phân tích AI."));
            }

            string actorName = await db.StaffAccounts
                .Where(x => x.Id == currentStaff.StaffAccountId)
                .Select(x => x.FullName)
                .SingleAsync(ct);
            var row = await store.AppendAsync(
                source.ScopeKey,
                source.Scope,
                source.ReportType,
                source.Content,
                currentStaff.StaffAccountId,
                source.Id,
                ct);

            return Result.Success(new Response(
                row.Id,
                row.Content,
                row.VersionNumber,
                row.RestoredFromId,
                actorName,
                row.CreatedAt.ToUniversalTime()));
        }
    }
}
