using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Rpom.Application.Abstraction.Authentication;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Inventory;
using Rpom.Infrastructure.Authentication;
using Rpom.Infrastructure.Database;
using Rpom.Infrastructure.Database.Seeding;
using Rpom.Infrastructure.Database.Seeding.Demo;
using Rpom.Infrastructure.Database.Seeding.Essential;
using Rpom.Infrastructure.Database.Seeding.Presentation;
using Rpom.Infrastructure.Inventory;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Seeding;

/// <summary>
///     Spins up a real Postgres, migrates it, and runs the seeders through a minimal service
///     provider — the same way <c>Program.cs</c> does. Seeders resolve their DbContext from an
///     <see cref="IServiceScopeFactory" />, so a container is required; constructing them by hand
///     is not possible.
/// </summary>
public class SeedTestHost : IAsyncDisposable
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();

    private ServiceProvider _provider = null!;

    /// <summary>Read-only context for assertions. Separate from the seeders' scoped contexts.</summary>
    public ApplicationDbContext Db { get; private set; } = null!;

    public async Task StartAsync(
        bool withDemo,
        bool withPresentationRestaurant = false,
        bool withPresentationMenu = false,
        bool withPresentationPricing = false,
        bool withPresentationInventory = false,
        bool withPresentationBaseline = false,
        bool withPresentationReportHistory = false)
    {
        await _db.StartAsync();
        string cs = _db.GetConnectionString();

        var services = new ServiceCollection();
        services.AddLogging(b => b.ClearProviders());
        services.AddDbContext<ApplicationDbContext>(o => o
            .UseNpgsql(cs, npgsql => npgsql
                .MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default)
                .UseVector())
            .UseSnakeCaseNamingConvention());

        services.Configure<BootstrapOptions>(o =>
        {
            o.PrintServiceUsername = "print-service";
            o.PrintServicePassword = "PrintSvc!123";
        });

        // Bootstrap human and service accounts hash their passwords through this.
        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddSingleton<IDateTimeProvider, Rpom.Infrastructure.Clock.DateTimeProvider>();

        // DemoInventorySeeder resolves IStockMovementService, which in turn needs IDbContext
        // (the same scoped ApplicationDbContext instance) and IUomConverter — none of these
        // were previously required by any seeder, so they must be registered here too.
        services.AddScoped<IDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());
        services.AddScoped<IUomConverter, UomConverter>();
        services.AddScoped<IStockMovementService, StockMovementService>();

        services.AddScoped<AccessSeeder>();
        services.AddScoped<BootstrapStaffSeeder>();
        services.AddScoped<PrintServiceAccountSeeder>();
        services.AddScoped<SystemLookupSeeder>();
        services.AddScoped<ConfigValueSeeder>();
        services.AddScoped<RoundingConfigSeeder>();
        services.AddScoped<DemoDataSeeder>();
        // DemoDataSeeder resolves each step from DI, so they all have to be registered.
        services.AddScoped<DemoRestaurantSeeder>();
        services.AddScoped<DemoMenuSeeder>();
        services.AddScoped<DemoPricingSeeder>();
        services.AddScoped<DemoStaffSeeder>();
        services.AddScoped<DemoOperationsSeeder>();
        services.AddScoped<DemoInventorySeeder>();
        services.AddScoped<PresentationRestaurantSeeder>();
        services.AddScoped<PresentationMenuSeeder>();
        services.AddScoped<PresentationPricingSeeder>();
        services.AddScoped<PresentationInventorySeeder>();
        services.AddScoped<PresentationValidationSeeder>();
        services.AddScoped<PresentationBaselineSeeder>();
        services.AddScoped<PresentationReportHistorySeeder>();

        _provider = services.BuildServiceProvider();

        await using (var scope = _provider.CreateAsyncScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await ctx.Database.MigrateAsync();

            // ESSENTIAL — mirrors Program.cs order.
            await scope.ServiceProvider.GetRequiredService<AccessSeeder>().SeedAsync();
            await scope.ServiceProvider.GetRequiredService<BootstrapStaffSeeder>().SeedAsync();
            await scope.ServiceProvider.GetRequiredService<PrintServiceAccountSeeder>().SeedAsync();
            await scope.ServiceProvider.GetRequiredService<SystemLookupSeeder>().SeedAsync();
            await scope.ServiceProvider.GetRequiredService<ConfigValueSeeder>().SeedAsync();
            await scope.ServiceProvider.GetRequiredService<RoundingConfigSeeder>().SeedAsync();

            if (withDemo)
            {
                await scope.ServiceProvider.GetRequiredService<DemoDataSeeder>().SeedAsync();
            }

            if (withPresentationBaseline)
            {
                await scope.ServiceProvider.GetRequiredService<PresentationBaselineSeeder>().SeedAsync();
            }
            else if (withPresentationRestaurant || withPresentationMenu || withPresentationPricing
                     || withPresentationInventory)
            {
                await scope.ServiceProvider.GetRequiredService<PresentationRestaurantSeeder>().SeedAsync();
            }

            if (!withPresentationBaseline
                && (withPresentationMenu || withPresentationPricing || withPresentationInventory))
            {
                await scope.ServiceProvider.GetRequiredService<PresentationMenuSeeder>().SeedAsync();
            }

            if (!withPresentationBaseline && (withPresentationPricing || withPresentationInventory))
            {
                await scope.ServiceProvider.GetRequiredService<PresentationPricingSeeder>().SeedAsync();
            }

            if (!withPresentationBaseline && withPresentationInventory)
            {
                await scope.ServiceProvider.GetRequiredService<PresentationInventorySeeder>().SeedAsync();
            }

            if (withPresentationReportHistory)
            {
                await scope.ServiceProvider.GetRequiredService<PresentationReportHistorySeeder>().SeedAsync();
            }
        }

        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(cs, npgsql => npgsql
                .MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default)
                .UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        Db = new ApplicationDbContext(options);
    }

    /// <summary>Re-runs every seeder a second time — used to prove idempotency.</summary>
    public async Task SeedAgainAsync(bool withDemo)
    {
        await using var scope = _provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AccessSeeder>().SeedAsync();
        await scope.ServiceProvider.GetRequiredService<BootstrapStaffSeeder>().SeedAsync();
        await scope.ServiceProvider.GetRequiredService<PrintServiceAccountSeeder>().SeedAsync();
        await scope.ServiceProvider.GetRequiredService<SystemLookupSeeder>().SeedAsync();
        await scope.ServiceProvider.GetRequiredService<ConfigValueSeeder>().SeedAsync();
        await scope.ServiceProvider.GetRequiredService<RoundingConfigSeeder>().SeedAsync();
        if (withDemo)
        {
            await scope.ServiceProvider.GetRequiredService<DemoDataSeeder>().SeedAsync();
        }
    }

    public async Task SeedPresentationInventoryAgainAsync()
    {
        await using var scope = _provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PresentationInventorySeeder>().SeedAsync();
    }

    public async Task SeedPresentationBaselineAgainAsync()
    {
        await using var scope = _provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PresentationBaselineSeeder>().SeedAsync();
    }

    public async Task SeedPresentationReportHistoryAgainAsync()
    {
        await using var scope = _provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PresentationReportHistorySeeder>().SeedAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (Db is not null)
        {
            await Db.DisposeAsync();
        }

        if (_provider is not null)
        {
            await _provider.DisposeAsync();
        }

        await _db.DisposeAsync();
    }
}

/// <summary>Shared per test class: essential layer only (Seed:Demo OFF).</summary>
public sealed class EssentialSeedFixture : SeedTestHost, IAsyncLifetime
{
    public Task InitializeAsync() => StartAsync(withDemo: false);
    Task IAsyncLifetime.DisposeAsync() => DisposeAsync().AsTask();
}

/// <summary>Shared per test class: essential + demo layers (Seed:Demo ON).</summary>
public sealed class DemoSeedFixture : SeedTestHost, IAsyncLifetime
{
    public Task InitializeAsync() => StartAsync(withDemo: true);
    Task IAsyncLifetime.DisposeAsync() => DisposeAsync().AsTask();
}

public sealed class PresentationRestaurantSeedFixture : SeedTestHost, IAsyncLifetime
{
    public Task InitializeAsync() => StartAsync(withDemo: false, withPresentationRestaurant: true);
    Task IAsyncLifetime.DisposeAsync() => DisposeAsync().AsTask();
}

public sealed class PresentationMenuSeedFixture : SeedTestHost, IAsyncLifetime
{
    public Task InitializeAsync() => StartAsync(withDemo: false, withPresentationMenu: true);
    Task IAsyncLifetime.DisposeAsync() => DisposeAsync().AsTask();
}

public sealed class PresentationPricingSeedFixture : SeedTestHost, IAsyncLifetime
{
    public Task InitializeAsync() => StartAsync(withDemo: false, withPresentationPricing: true);
    Task IAsyncLifetime.DisposeAsync() => DisposeAsync().AsTask();
}

public sealed class PresentationInventorySeedFixture : SeedTestHost, IAsyncLifetime
{
    public Task InitializeAsync() => StartAsync(withDemo: false, withPresentationInventory: true);
    Task IAsyncLifetime.DisposeAsync() => DisposeAsync().AsTask();
}

public sealed class PresentationBaselineSeedFixture : SeedTestHost, IAsyncLifetime
{
    public Task InitializeAsync() => StartAsync(withDemo: false, withPresentationBaseline: true);
    Task IAsyncLifetime.DisposeAsync() => DisposeAsync().AsTask();
}
