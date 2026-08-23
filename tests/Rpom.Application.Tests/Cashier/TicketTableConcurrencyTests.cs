using System.Data.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Application.Abstraction.Tables;
using Rpom.Domain.Common;
using Rpom.Domain.Restaurant;
using Rpom.Infrastructure.Database;
using Rpom.Infrastructure.Tables;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Cashier;

public sealed class TicketTableConcurrencyTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _database =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();

    private readonly SqlRecorder _sqlRecorder = new();
    private DbContextOptions<ApplicationDbContext> _options = null!;
    private int _tableA;
    private int _tableB;

    public async Task InitializeAsync()
    {
        await _database.StartAsync();
        _options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(
                _database.GetConnectionString(),
                npgsqlOptions => npgsqlOptions
                    .MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default)
                    .UseVector())
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(_sqlRecorder)
            .Options;

        await using var context = new ApplicationDbContext(_options);
        await context.Database.MigrateAsync();

        DateTime now = DateTime.UtcNow;
        var counter = new Counter { Name = "Q1", IsActive = true, CreatedAt = now, UpdatedAt = now };
        var area = new Area { Counter = counter, Name = "Khu A", IsActive = true, CreatedAt = now, UpdatedAt = now };
        var tableA = NewTable(area, "A01", now);
        var tableB = NewTable(area, "A02", now);
        context.AddRange(counter, area, tableA, tableB);
        await context.SaveChangesAsync();
        _tableA = tableA.Id;
        _tableB = tableB.Id;
        _sqlRecorder.Commands.Clear();
    }

    public Task DisposeAsync() => _database.DisposeAsync().AsTask();

    [Fact]
    public async Task LockAsync_BlocksConcurrentOwnerUntilFirstTransactionCompletes()
    {
        await using var first = new ApplicationDbContext(_options);
        await using var second = new ApplicationDbContext(_options);
        await using var firstTransaction = await first.Database.BeginTransactionAsync();
        await using var secondTransaction = await second.Database.BeginTransactionAsync();
        ITableRowLockService firstLock = new PostgresTableRowLockService(first);
        ITableRowLockService secondLock = new PostgresTableRowLockService(second);

        await firstLock.LockAsync([_tableA], CancellationToken.None);
        Task blocked = secondLock.LockAsync([_tableA], CancellationToken.None);

        (await Task.WhenAny(blocked, Task.Delay(300))).Should().NotBe(blocked);

        await firstTransaction.CommitAsync();
        await blocked.WaitAsync(TimeSpan.FromSeconds(5));
        await secondTransaction.RollbackAsync();
    }

    [Fact]
    public async Task LockAsync_OrdersRowsInsidePostgresStatement()
    {
        await using var context = new ApplicationDbContext(_options);
        await using var transaction = await context.Database.BeginTransactionAsync();
        ITableRowLockService rowLock = new PostgresTableRowLockService(context);

        await rowLock.LockAsync([_tableB, _tableA, _tableB], CancellationToken.None);

        _sqlRecorder.Commands.Should().Contain(command =>
            command.Contains("ORDER BY id FOR UPDATE", StringComparison.OrdinalIgnoreCase));
        await transaction.RollbackAsync();
    }

    private static Table NewTable(Area area, string code, DateTime now) => new()
    {
        Area = area,
        Code = code,
        SeatCount = 4,
        Status = TableStatus.Available,
        IsActive = true,
        CreatedAt = now,
        UpdatedAt = now
    };

    private sealed class SqlRecorder : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
