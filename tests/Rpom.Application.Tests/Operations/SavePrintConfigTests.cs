using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Printing.SavePrintConfig;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Operations;

public sealed class SavePrintConfigTests : IAsyncLifetime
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

        _ctx.Printers.Add(new Printer { Code = "A", Name = "A", Type = PrinterType.Cashier,
            CounterId = _counterId, PrinterName = "EPSON_A", IsActive = true,
            CreatedAt = Now, UpdatedAt = Now });
        await _ctx.SaveChangesAsync();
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
    public async Task Upserts_config_for_counter_and_type()
    {
        var handler = new SavePrintConfig.Handler(_ctx, Clock());
        await handler.Handle(new SavePrintConfig.Command(_counterId, null, PrintType.TamTinh, "EPSON_A"), CancellationToken.None);
        await handler.Handle(new SavePrintConfig.Command(_counterId, null, PrintType.TamTinh, "EPSON_A"), CancellationToken.None);

        var configs = await _ctx.PrintConfigs.Where(c => c.CounterId == _counterId).ToListAsync();
        configs.Should().ContainSingle();
        configs[0].PrinterName.Should().Be("EPSON_A");
    }

    [Fact]
    public async Task Rejects_unregistered_printer()
    {
        var handler = new SavePrintConfig.Handler(_ctx, Clock());
        var r = await handler.Handle(new SavePrintConfig.Command(_counterId, null, PrintType.TamTinh, "GHOST"), CancellationToken.None);
        r.IsFailure.Should().BeTrue();
        r.Error.Should().Be(PrintConfigErrors.PrinterNotRegistered);
    }
}
