using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Application.Printing.GetKitchenStationPrinters;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Operations;

public sealed class GetKitchenStationPrintersTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _stationId;
    private int _otherStationId;
    private static readonly DateTime Now = new(2026, 8, 6, 10, 0, 0, DateTimeKind.Utc);

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(),
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();

        var hot = new KitchenStation { Code = "HOT", Name = "Bếp Nóng", IsActive = true,
            CreatedAt = Now, UpdatedAt = Now };
        var bar = new KitchenStation { Code = "BAR", Name = "Bar", IsActive = true,
            CreatedAt = Now, UpdatedAt = Now };
        _ctx.AddRange(hot, bar);
        await _ctx.SaveChangesAsync();
        _stationId = hot.Id;
        _otherStationId = bar.Id;

        _ctx.Printers.AddRange(
            new Printer { Code = "HOT_A", Name = "Hot A", Type = PrinterType.Kitchen,
                KitchenStationId = hot.Id, PrinterName = "EPSON_HOT_A",
                IpAddress = "192.168.1.50", PrintCopy = 1, IsActive = true,
                CreatedAt = Now, UpdatedAt = Now },
            new Printer { Code = "HOT_OLD", Name = "Hot Old", Type = PrinterType.Kitchen,
                KitchenStationId = hot.Id, PrinterName = "EPSON_HOT_OLD",
                PrintCopy = 1, IsActive = false,
                CreatedAt = Now, UpdatedAt = Now },
            new Printer { Code = "BAR_A", Name = "Bar A", Type = PrinterType.Kitchen,
                KitchenStationId = bar.Id, PrinterName = "EPSON_BAR_A",
                PrintCopy = 1, IsActive = true,
                CreatedAt = Now, UpdatedAt = Now });
        await _ctx.SaveChangesAsync();

        _ctx.PrintConfigs.AddRange(
            new PrintConfig
            {
                KitchenStationId = hot.Id, PrintType = PrintType.Bep,
                PrinterName = "EPSON_HOT_OLD", UpdatedAt = Now
            },
            new PrintConfig
            {
                KitchenStationId = bar.Id, PrintType = PrintType.Bep,
                PrinterName = "EPSON_BAR_A", UpdatedAt = Now
            });
        await _ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task Returns_only_active_printers_of_the_requested_station()
    {
        var handler = new GetKitchenStationPrinters.Handler(_ctx);

        var result = await handler.Handle(
            new GetKitchenStationPrinters.Query(_stationId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Printers.Should().ContainSingle();
        result.Value.Printers[0].PrinterName.Should().Be("EPSON_HOT_A");
        result.Value.Printers[0].IpAddress.Should().Be("192.168.1.50");
    }

    [Fact]
    public async Task Returns_empty_for_a_station_with_no_registered_printer()
    {
        var handler = new GetKitchenStationPrinters.Handler(_ctx);
        int unusedStationId = _otherStationId + 1000;

        var result = await handler.Handle(
            new GetKitchenStationPrinters.Query(unusedStationId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Printers.Should().BeEmpty();
    }

    [Fact]
    public async Task Returns_configs_only_for_requested_station_including_inactive_printer_mapping()
    {
        var handler = new GetKitchenStationPrinters.Handler(_ctx);

        var result = await handler.Handle(
            new GetKitchenStationPrinters.Query(_stationId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Configs.Should().BeEquivalentTo(new[]
        {
            new GetKitchenStationPrinters.PrintConfigItem(PrintType.Bep, "EPSON_HOT_OLD")
        });
    }
}
