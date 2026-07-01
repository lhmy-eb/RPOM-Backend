using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Application.Printing.GetPrintJobs;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Operations;

public sealed class GetPrintJobsTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private static readonly DateTime BaseTime = new(2026, 6, 30, 10, 0, 0, DateTimeKind.Utc);
    private int _counterId;
    private int _stationId;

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

        var counter = new Counter { Name = "Counter 1", DisplayOrder = 1, IsActive = true,
            CreatedAt = BaseTime, UpdatedAt = BaseTime };
        var station = new KitchenStation { Code = "BN", Name = "Bep Nong", IsActive = true,
            CreatedAt = BaseTime, UpdatedAt = BaseTime };
        _ctx.AddRange(counter, station);
        await _ctx.SaveChangesAsync();
        _counterId = counter.Id;
        _stationId = station.Id;

        _ctx.PrintJobs.AddRange(
            new PrintJob { PrintType = PrintType.TamTinh, EntityType = PrintEntityType.Ticket, EntityId = 101,
                PrinterName = "EPSON_A", CounterId = _counterId, Status = PrintJobStatus.Pending,
                CreatedAt = BaseTime.AddSeconds(1) },
            new PrintJob { PrintType = PrintType.KetThuc, EntityType = PrintEntityType.Ticket, EntityId = 102,
                PrinterName = "EPSON_A", CounterId = _counterId, Status = PrintJobStatus.Pending,
                CreatedAt = BaseTime.AddSeconds(2) },
            new PrintJob { PrintType = PrintType.TamTinh, EntityType = PrintEntityType.Ticket, EntityId = 103,
                PrinterName = "EPSON_A", CounterId = _counterId, Status = PrintJobStatus.Printed,
                CreatedAt = BaseTime.AddSeconds(3) },
            new PrintJob { PrintType = PrintType.Bep, EntityType = PrintEntityType.OrderItem, EntityId = 104,
                PrinterName = "EPSON_B", KitchenStationId = _stationId, Status = PrintJobStatus.Pending,
                CreatedAt = BaseTime.AddSeconds(4) });
        await _ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task Counter_scope_returns_only_its_pending_jobs_oldest_first()
    {
        var handler = new GetPrintJobs.Handler(_ctx);
        var result = await handler.Handle(
            new GetPrintJobs.Query(CounterId: _counterId, KitchenStationId: null, Take: 20), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Jobs.Should().HaveCount(2);
        result.Value.Jobs[0].EntityId.Should().Be(101);
    }

    [Fact]
    public async Task Kitchen_scope_returns_only_its_pending_jobs()
    {
        var handler = new GetPrintJobs.Handler(_ctx);
        var result = await handler.Handle(
            new GetPrintJobs.Query(CounterId: null, KitchenStationId: _stationId, Take: 20), CancellationToken.None);

        result.Value.Jobs.Should().ContainSingle();
        result.Value.Jobs[0].PrintType.Should().Be(PrintType.Bep);
    }
}
