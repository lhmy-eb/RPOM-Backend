using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.AnalysisPrompts.SavePrompt;

public static class SavePrompt
{
    public sealed record Command(string Scope, string? ReportType, string Content) : ICommand<Response>;

    public sealed record Response(
        long Id,
        string Content,
        int VersionNumber,
        long? RestoredFromId,
        string CreatedByFullName,
        DateTime CreatedAt);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.Scope)
                .Must(AiAnalysisPromptCatalog.IsValidScope)
                .WithMessage("Scope must be GLOBAL or REPORT.");
            RuleFor(x => x.Content).NotNull().MaximumLength(4000);

            When(x => x.Scope == AiAnalysisPromptCatalog.ReportScope, () =>
            {
                RuleFor(x => x.ReportType)
                    .NotEmpty()
                    .Must(AiAnalysisPromptCatalog.IsValidReportType)
                    .WithMessage("Report type is not supported for AI analysis prompts.");
            });
            When(x => x.Scope == AiAnalysisPromptCatalog.GlobalScope, () =>
                RuleFor(x => x.ReportType).Null());
        }
    }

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

            string scopeKey;
            try
            {
                scopeKey = AiAnalysisPromptCatalog.ScopeKey(request.Scope, request.ReportType);
            }
            catch (ArgumentException)
            {
                return Result.Failure<Response>(Error.BadRequest(
                    "AiAnalysisPrompt.InvalidScope",
                    "Phạm vi hoặc loại báo cáo không hợp lệ."));
            }

            string actorName = await db.StaffAccounts
                .Where(x => x.Id == currentStaff.StaffAccountId)
                .Select(x => x.FullName)
                .SingleAsync(ct);
            var row = await store.AppendAsync(
                scopeKey,
                request.Scope,
                request.ReportType,
                request.Content,
                currentStaff.StaffAccountId,
                null,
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
