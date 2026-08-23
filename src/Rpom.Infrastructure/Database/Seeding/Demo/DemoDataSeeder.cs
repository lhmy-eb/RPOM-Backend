using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Configuration;
using Rpom.Domain.Configuration;

namespace Rpom.Infrastructure.Database.Seeding.Demo;

/// <summary>
///     Orchestrates all demo seeders in dependency order.
///     Called only when Seed:Demo=true.
///     Order matters: Restaurant → Menu → Pricing → Staff → Operations → Inventory.
/// </summary>
public sealed class DemoDataSeeder(
    IServiceScopeFactory serviceScopeFactory,
    ILogger<DemoDataSeeder> logger)
{
    public async Task SeedAsync(CancellationToken ct = default)
    {
        logger.LogInformation("Seeding demo data (Seed:Demo=true)…");

        await using AsyncServiceScope scope = serviceScopeFactory.CreateAsyncScope();

        // The bundled demo represents a full-service restaurant. Essential seeding keeps the
        // defensive QUICK_SERVICE default for normal installations; demo seeding intentionally
        // selects RESTAURANT every time so a reset always returns to the documented demo profile.
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        ConfigValue ticketTableMode = await db.ConfigValues.SingleAsync(
            row => row.Code == ConfigCodes.TicketAllowMultipleOpenTicketsPerTable,
            ct);
        ticketTableMode.Value = "false";
        ticketTableMode.UpdatedAt = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>().UtcNow;
        ticketTableMode.UpdatedByStaffAccountId = null;
        await db.SaveChangesAsync(ct);

        // 1. Restaurant layout (Counters, Areas, Tables, Shifts, UoMs, CancellationReasons)
        var restaurantSeeder = scope.ServiceProvider.GetRequiredService<DemoRestaurantSeeder>();
        await restaurantSeeder.SeedAsync(ct);

        // 2. Menu (Categories, Items, ItemCategories, UoM conversions, Choice*, SetMenu*, AreaMenuCategories)
        var menuSeeder = scope.ServiceProvider.GetRequiredService<DemoMenuSeeder>();
        await menuSeeder.SeedAsync(ct);

        // 3. Pricing (PriceTables, Variants, Entries, DiscountPolicies)
        var pricingSeeder = scope.ServiceProvider.GetRequiredService<DemoPricingSeeder>();
        await pricingSeeder.SeedAsync(ct);

        // 4. Staff roster (demo accounts with roles + permissions)
        var staffSeeder = scope.ServiceProvider.GetRequiredService<DemoStaffSeeder>();
        await staffSeeder.SeedAsync(ct);

        // 5. Operational history (7 days of tickets, invoices, drawers, audit logs)
        var operationsSeeder = scope.ServiceProvider.GetRequiredService<DemoOperationsSeeder>();
        await operationsSeeder.SeedAsync(ct);

        // 6. Inventory: BOM + stock history consistent with the tickets above.
        var inventorySeeder = scope.ServiceProvider.GetRequiredService<DemoInventorySeeder>();
        await inventorySeeder.SeedAsync(ct);

        logger.LogInformation("Demo data seeding complete.");
    }
}
