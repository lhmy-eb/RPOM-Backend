using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Printing.UpdatePrintJobStatus;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Operations;

public sealed class UpdatePrintJobStatusTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private long _jobId;
    private static readonly DateTime Now = new(2026, 6, 30, 11, 0, 0, DateTimeKind.Utc);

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
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        _ctx.Add(counter);
        await _ctx.SaveChangesAsync();

        var job = new PrintJob
        {
            PrintType = PrintType.TamTinh, EntityType = PrintEntityType.Ticket,
            EntityId = 1, PrinterName = "EPSON_A", CounterId = counter.Id,
            Status = PrintJobStatus.Pending, CreatedAt = DateTime.UtcNow
        };
        _ctx.PrintJobs.Add(job);
        await _ctx.SaveChangesAsync();
        _jobId = job.Id;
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
    public async Task Printed_sets_status_and_printedAt()
    {
        var handler = new UpdatePrintJobStatus.Handler(_ctx, Clock());
        var r = await handler.Handle(
            new UpdatePrintJobStatus.Command(_jobId, PrintJobStatus.Printed, null), CancellationToken.None);

        r.IsSuccess.Should().BeTrue();
        var job = await _ctx.PrintJobs.SingleAsync();
        job.Status.Should().Be(PrintJobStatus.Printed);
        job.PrintedAt.Should().Be(Now);
    }

    [Fact]
    public async Task Failed_records_error_message()
    {
        var handler = new UpdatePrintJobStatus.Handler(_ctx, Clock());
        var r = await handler.Handle(
            new UpdatePrintJobStatus.Command(_jobId, PrintJobStatus.Failed, "Het giay"), CancellationToken.None);

        r.IsSuccess.Should().BeTrue();
        var job = await _ctx.PrintJobs.SingleAsync();
        job.Status.Should().Be(PrintJobStatus.Failed);
        job.ErrorMessage.Should().Be("Het giay");
    }

    [Fact]
    public async Task Invalid_status_rejected()
    {
        var handler = new UpdatePrintJobStatus.Handler(_ctx, Clock());
        var r = await handler.Handle(
            new UpdatePrintJobStatus.Command(_jobId, "WHATEVER", null), CancellationToken.None);

        r.IsFailure.Should().BeTrue();
        r.Error.Should().Be(PrintJobErrors.InvalidStatus);
    }
}
