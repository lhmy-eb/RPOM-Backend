using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Configuration;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.ScheduleTemplates.DeleteScheduleTemplate;

public static class DeleteScheduleTemplate
{
    public sealed record Command(int Id) : ICommand;

    internal sealed class Handler(
        IDbContext dbContext,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        IVersionService versionService,
        IConfigValueService config) : ICommandHandler<Command>
    {
        public async Task<Result> Handle(Command request, CancellationToken ct)
        {
            ScheduleTemplate? entity = await dbContext.ScheduleTemplates
                .FirstOrDefaultAsync(x => x.Id == request.Id, ct);
            if (entity is null)
            {
                return Result.Failure(ScheduleTemplateErrors.NotFound);
            }

            // Cannot delete the template currently wired to auto-generation (spec §6).
            string? autoId = await config.GetAsync(ConfigCodes.ScheduleAutoGenerateTemplateId, ct);
            if (int.TryParse(autoId, out int autoTemplateId) && autoTemplateId == entity.Id)
            {
                return Result.Failure(ScheduleTemplateErrors.IsAutoTemplate);
            }

            int staffId = currentStaff.StaffAccountId;
            DateTime now = clock.UtcNow;

            entity.IsActive = false;
            entity.UpdatedAt = now;

            StaffAccount staff = await dbContext.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);
            dbContext.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(ScheduleTemplate),
                EntityId = entity.Id,
                Action = "DELETE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Schedule template deactivated: {entity.Name}"
            });
            await dbContext.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Schedule, $"ScheduleTemplate.Delete(id={entity.Id})", ct);

            return Result.Success();
        }
    }
}
