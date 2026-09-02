using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Configuration;
using Rpom.Domain.Configuration;

namespace Rpom.Infrastructure.Database.Seeding.Presentation;

/// <summary>Runs the create-once production presentation baseline atomically in dependency order.</summary>
public sealed class PresentationBaselineSeeder(
    ApplicationDbContext db,
    PresentationValidationSeeder validation,
    PresentationRestaurantSeeder restaurant,
    PresentationMenuSeeder menu,
    PresentationPricingSeeder pricing,
    PresentationInventorySeeder inventory,
    IDateTimeProvider dateTimeProvider,
    ILogger<PresentationBaselineSeeder> logger)
{
    /// <summary>
    ///     Serializes concurrent baseline runs. Several API instances can start against the same
    ///     database at once; without this lock each would read an empty stock ledger and post its own
    ///     opening movement, doubling the tồn đầu kỳ.
    /// </summary>
    private const long AdvisoryLockKey = 2026081501L;

    public async Task SeedAsync(CancellationToken ct = default)
    {
        logger.LogInformation("Starting presentation baseline seed.");
        await validation.ValidatePreflightAsync(ct);

        IExecutionStrategy strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);
            try
            {
                // Released automatically when the transaction ends, so a rerun never sees a stale lock.
                await db.Database.ExecuteSqlAsync(
                    $"SELECT pg_advisory_xact_lock({AdvisoryLockKey})", ct);

                ConfigValue ticketMode = await db.ConfigValues.SingleAsync(
                    x => x.Code == ConfigCodes.TicketAllowMultipleOpenTicketsPerTable, ct);
                ticketMode.Value = "false";
                ticketMode.UpdatedAt = dateTimeProvider.UtcNow;
                ticketMode.UpdatedByStaffAccountId = null;
                await db.SaveChangesAsync(ct);

                await restaurant.SeedAsync(ct);
                await menu.SeedAsync(ct);
                await pricing.SeedAsync(ct);
                await inventory.SeedAsync(ct);
                await validation.ValidatePostflightAsync(ct);
                await transaction.CommitAsync(ct);
            }
            catch
            {
                await transaction.RollbackAsync(ct);
                throw;
            }
        });

        logger.LogInformation("Presentation baseline seed completed.");
    }
}
