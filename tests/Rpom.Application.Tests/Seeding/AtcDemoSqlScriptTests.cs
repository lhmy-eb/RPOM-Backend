using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Rpom.Application.Tests.Seeding;

public sealed class AtcDemoSqlScriptTests : IAsyncLifetime
{
    private readonly SeedTestHost _host = new();

    public Task InitializeAsync() => _host.StartAsync(
        withDemo: false,
        withPresentationBaseline: true,
        withPresentationReportHistory: true);

    Task IAsyncLifetime.DisposeAsync() => _host.DisposeAsync().AsTask();

    [Fact]
    public async Task AtcDemoSeed_RunsOnFreshPresentationDatabaseAndIsIdempotent()
    {
        (await _host.Db.OrderItems.CountAsync()).Should().Be(0);

        await ExecuteScriptAsync("atc_demo_seed.sql");
        _host.Db.ChangeTracker.Clear();

        await AssertSeedContractAsync();

        await ExecuteScriptAsync("atc_demo_seed.sql");
        _host.Db.ChangeTracker.Clear();

        await AssertSeedContractAsync();

        await ExecuteScriptAsync("atc_demo_scenario.sql");
        _host.Db.ChangeTracker.Clear();

        await AssertScenarioContractAsync();

        await ExecuteScriptAsync("atc_demo_scenario.sql");
        _host.Db.ChangeTracker.Clear();

        await AssertScenarioContractAsync();
    }

    private async Task AssertSeedContractAsync()
    {
        var history = await _host.Db.OrderItems
            .Where(x => x.Notes == "__ATC_SEED__")
            .ToListAsync();
        history.Should().HaveCount(63);
        history.Select(x => x.ItemId).Distinct().Should().HaveCount(9);
        history.Should().OnlyContain(x => x.Status == "DONE");

        var contextTickets = await _host.Db.Tickets
            .Where(x => x.Notes == "__ATC_SEED_CONTEXT__")
            .ToListAsync();
        contextTickets.Should().ContainSingle();
        contextTickets[0].Status.Should().Be("CANCELLED");
        contextTickets[0].TotalAmount.Should().Be(0m);

        var contextOrders = await _host.Db.Orders
            .Where(x => x.Notes == "__ATC_SEED_CONTEXT__")
            .ToListAsync();
        contextOrders.Should().ContainSingle();
        contextOrders[0].Status.Should().Be("DONE");
        history.Should().OnlyContain(x => x.OrderId == contextOrders[0].Id
                                          && x.TicketId == contextTickets[0].Id);
    }

    private async Task AssertScenarioContractAsync()
    {
        var pending = await _host.Db.OrderItems
            .Where(x => x.Ticket.Notes == "__ATC_KDS__"
                        && x.KitchenStation != null
                        && x.KitchenStation.Code == "BN"
                        && x.Status == "PENDING")
            .ToListAsync();
        pending.Should().HaveCount(9);
        pending.Select(x => x.ItemId).Distinct().Should().HaveCount(9);
        pending.Should().ContainSingle(x => x.IsRushed);

        bool hasUnmarkedActiveBnDetails = await _host.Db.OrderItemDetails.AnyAsync(x =>
            x.KitchenStation != null
            && x.KitchenStation.Code == "BN"
            && (x.Status == "PENDING" || x.Status == "PROCESSING" || x.Status == "READY")
            && x.OrderItem.Ticket.Notes != "__ATC_KDS__");
        hasUnmarkedActiveBnDetails.Should().BeFalse();
    }

    private async Task ExecuteScriptAsync(string scriptName)
    {
        string scriptPath = FindScriptPath(scriptName);
        string sql = string.Join('\n', File.ReadLines(scriptPath)
            .Where(line => !line.TrimStart().StartsWith('\\')));
        await _host.Db.Database.ExecuteSqlRawAsync(sql);
    }

    private static string FindScriptPath(string scriptName)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string candidate = Path.Combine(directory.FullName, "scripts", scriptName);
            if (File.Exists(candidate)) return candidate;
            directory = directory.Parent;
        }

        throw new FileNotFoundException($"Could not locate scripts/{scriptName} from the test output path.");
    }
}
