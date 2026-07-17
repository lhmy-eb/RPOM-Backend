using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Printing.GetUpdatedTemplates;
using Rpom.Application.Printing.UploadPrintTemplate;
using Rpom.Domain.Operations;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Operations;

public sealed class PrintTemplateTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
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
    public async Task Upload_creates_then_overwrites_bumping_version()
    {
        var up = new UploadPrintTemplate.Handler(_ctx, Clock());
        await up.Handle(new UploadPrintTemplate.Command(PrintType.Bep, "kitchen", new byte[] { 1, 2 }), CancellationToken.None);
        await up.Handle(new UploadPrintTemplate.Command(PrintType.Bep, "kitchen v2", new byte[] { 3 }), CancellationToken.None);

        var t = await _ctx.PrintTemplates.SingleAsync(x => x.PrintType == PrintType.Bep);
        t.Name.Should().Be("kitchen v2");
        t.Version.Should().Be(2);
        t.FileContent.Should().BeEquivalentTo(new byte[] { 3 });
    }

    [Fact]
    public async Task GetUpdated_returns_only_templates_above_version_cursor()
    {
        var up = new UploadPrintTemplate.Handler(_ctx, Clock());
        await up.Handle(new UploadPrintTemplate.Command(PrintType.Bep, "k", new byte[] { 1 }), CancellationToken.None);
        await up.Handle(new UploadPrintTemplate.Command(PrintType.TamTinh, "t", new byte[] { 2 }), CancellationToken.None);

        var get = new GetUpdatedTemplates.Handler(_ctx);
        var r = await get.Handle(new GetUpdatedTemplates.Query(SinceVersion: 0), CancellationToken.None);

        r.Value.Templates.Should().HaveCount(2);
        r.Value.Templates.Should().OnlyContain(t => t.FileContentBase64.Length > 0);
    }
}
