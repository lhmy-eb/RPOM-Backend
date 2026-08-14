using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace Rpom.Infrastructure.Database.Seeding.Presentation;

/// <summary>Runs the create-once production presentation baseline atomically in dependency order.</summary>
public sealed class PresentationBaselineSeeder(
    ApplicationDbContext db,
    PresentationValidationSeeder validation,
    PresentationRestaurantSeeder restaurant,
    PresentationMenuSeeder menu,
    PresentationPricingSeeder pricing,
    PresentationInventorySeeder inventory,
    ILogger<PresentationBaselineSeeder> logger)
{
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
