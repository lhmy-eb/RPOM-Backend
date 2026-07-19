using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Restaurant;

namespace Rpom.Application.Areas.UpdateAreaServiceCharge;

/// <summary>
///     Owner sets the service-charge rate for an area (FR-OWN-02) — the two percentages snapshotted
///     onto every ticket opened in the area. Only these two fields change here; the area's identity
///     (name, counter, ...) is managed by UpdateArea. Existing open tickets keep their snapshot.
/// </summary>
public static class UpdateAreaServiceCharge
{
    public sealed record Command(
        int AreaId,
        decimal ServiceChargePercent,
        decimal ServiceChargeVatPercent) : ICommand<Response>;

    public sealed record Response(
        int AreaId,
        decimal ServiceChargePercent,
        decimal ServiceChargeVatPercent,
        DateTime UpdatedAt);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.AreaId).GreaterThan(0);
            RuleFor(x => x.ServiceChargePercent).InclusiveBetween(0m, 100m);
            RuleFor(x => x.ServiceChargeVatPercent).InclusiveBetween(0m, 100m);
        }
    }

    internal sealed class Handler(
        IDbContext dbContext,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        IVersionService versionService) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            Area? entity = await dbContext.Areas.FirstOrDefaultAsync(x => x.Id == request.AreaId, ct);
            if (entity is null)
            {
                return Result.Failure<Response>(AreaErrors.NotFound);
            }

            int staffId = currentStaff.StaffAccountId;
            DateTime now = clock.UtcNow;
            string summary = BuildSummary(entity, request);

            entity.ServiceChargePercent = request.ServiceChargePercent;
            entity.ServiceChargeVatPercent = request.ServiceChargeVatPercent;
            entity.UpdatedAt = now;

            StaffAccount staff = await dbContext.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);
            dbContext.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Area),
                EntityId = entity.Id,
                Action = "UPDATE_SERVICE_CHARGE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = summary
            });

            await dbContext.SaveChangesAsync(ct);
            // SC feeds GetFloorPlan / GetMenu output — bump FloorPlan to match UpdateArea's precedent.
            await versionService.BumpAsync(VersionScopes.FloorPlan, $"Area.ServiceCharge(id={entity.Id})", ct);

            return Result.Success(new Response(
                entity.Id, entity.ServiceChargePercent, entity.ServiceChargeVatPercent, entity.UpdatedAt));
        }

        private static string BuildSummary(Area before, Command after)
        {
            var diffs = new List<string>();
            if (before.ServiceChargePercent != after.ServiceChargePercent)
            {
                diffs.Add($"serviceChargePercent: {before.ServiceChargePercent} → {after.ServiceChargePercent}");
            }

            if (before.ServiceChargeVatPercent != after.ServiceChargeVatPercent)
            {
                diffs.Add($"serviceChargeVatPercent: {before.ServiceChargeVatPercent} → {after.ServiceChargeVatPercent}");
            }

            return diffs.Count == 0 ? "Service charge updated (no changes)" : string.Join("; ", diffs);
        }
    }
}
