using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Printing.RegisterPrinters;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Operations;

public sealed class RegisterPrintersTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _counterId;
    private static readonly DateTime Now = new(2026, 6, 30, 9, 0, 0, DateTimeKind.Utc);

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

        var counter = new Counter { Name = "Quay 1", DisplayOrder = 1, IsActive = true,
            CreatedAt = Now, UpdatedAt = Now };
        _ctx.Counters.Add(counter);
        await _ctx.SaveChangesAsync();
        _counterId = counter.Id;
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    private static IDateTimeProvider Clock()
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(Now);
        return c;
    }

    [Fact]
    public async Task Registers_new_printers_and_deactivates_missing_ones()
    {
        _ctx.Printers.Add(new Printer { Code = "OLD", Name = "Old", Type = PrinterType.Cashier,
            CounterId = _counterId, PrinterName = "OLD_PRINTER", IsActive = true,
            CreatedAt = Now, UpdatedAt = Now });
        await _ctx.SaveChangesAsync();

        var handler = new RegisterPrinters.Handler(_ctx, Clock());
        var r = await handler.Handle(new RegisterPrinters.Command(
            CounterId: _counterId, KitchenStationId: null,
            Printers: new[]
            {
                new RegisterPrinters.PrinterInfo("EPSON_A", "192.168.1.50"),
                new RegisterPrinters.PrinterInfo("EPSON_B", null)
            }), CancellationToken.None);

        r.IsSuccess.Should().BeTrue();
        var active = await _ctx.Printers.Where(p => p.CounterId == _counterId && p.IsActive)
            .Select(p => p.PrinterName).ToListAsync();
        active.Should().BeEquivalentTo(new[] { "EPSON_A", "EPSON_B" });

        var old = await _ctx.Printers.SingleAsync(p => p.PrinterName == "OLD_PRINTER");
        old.IsActive.Should().BeFalse();
    }
}
