using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Application.Printing.GetCounterPrinters;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Operations;

public sealed class GetCounterPrintersTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _counterId;
    private int _otherCounterId;
    private static readonly DateTime Now = new(2026, 8, 16, 10, 0, 0, DateTimeKind.Utc);

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(),
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default)
                    .UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();

        var requestedCounter = new Counter
        {
            Name = "Quay 1", DisplayOrder = 1, IsActive = true,
            CreatedAt = Now, UpdatedAt = Now
        };
        var otherCounter = new Counter
        {
            Name = "Quay 2", DisplayOrder = 2, IsActive = true,
            CreatedAt = Now, UpdatedAt = Now
        };
        _ctx.Counters.AddRange(requestedCounter, otherCounter);
        await _ctx.SaveChangesAsync();
        _counterId = requestedCounter.Id;
        _otherCounterId = otherCounter.Id;

        _ctx.Printers.AddRange(
            new Printer
            {
                Code = "ACTIVE", Name = "Active", Type = PrinterType.Cashier,
                CounterId = _counterId, PrinterName = "EPSON_ACTIVE", IsActive = true,
                CreatedAt = Now, UpdatedAt = Now
            },
            new Printer
            {
                Code = "INACTIVE", Name = "Inactive", Type = PrinterType.Cashier,
                CounterId = _counterId, PrinterName = "EPSON_INACTIVE", IsActive = false,
                CreatedAt = Now, UpdatedAt = Now
            });
        _ctx.PrintConfigs.AddRange(
            new PrintConfig
            {
                CounterId = _counterId, PrintType = PrintType.TamTinh,
                PrinterName = "EPSON_ACTIVE", UpdatedAt = Now
            },
            new PrintConfig
            {
                CounterId = _counterId, PrintType = PrintType.KetThuc,
                PrinterName = "EPSON_INACTIVE", UpdatedAt = Now
            },
            new PrintConfig
            {
                CounterId = _otherCounterId, PrintType = PrintType.KiemMon,
                PrinterName = "OTHER_PRINTER", UpdatedAt = Now
            });
        await _ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task Returns_configs_only_for_requested_counter_including_inactive_printer_mapping()
    {
        var handler = new GetCounterPrinters.Handler(_ctx);

        var result = await handler.Handle(
            new GetCounterPrinters.Query(_counterId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Printers.Select(p => p.PrinterName)
            .Should().BeEquivalentTo("EPSON_ACTIVE");
        result.Value.Configs.Should().BeEquivalentTo(new[]
        {
            new GetCounterPrinters.PrintConfigItem(PrintType.TamTinh, "EPSON_ACTIVE"),
            new GetCounterPrinters.PrintConfigItem(PrintType.KetThuc, "EPSON_INACTIVE")
        });
    }
}
