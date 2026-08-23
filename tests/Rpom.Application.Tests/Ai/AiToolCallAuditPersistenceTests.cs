using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Pgvector.EntityFrameworkCore;
using Rpom.Domain.Ai;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Ai;

/// <summary>jsonb deliberately normalizes JSON; audit correctness is semantic, not byte equality.</summary>
public sealed class AiToolCallAuditPersistenceTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(), options => options
                .MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default)
                .UseVector())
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

    [Fact]
    public async Task OutputJson_IsSemanticallyEqualToEveryModelVisibleSuccessAndError_AfterJsonbRoundTrip()
    {
        DateTime now = DateTime.UtcNow;
        var conversation = new AiConversation
        {
            Status = AiConversationStatus.Active,
            StartedAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        };
        var message = new AiMessage
        {
            Conversation = conversation,
            Role = AiMessageRole.ToolCall,
            Content = "[]",
            SequenceNumber = 1,
            CreatedAt = now,
        };
        string[] modelToolContents =
        [
            "{ \"resultId\" : \"r1\", \"data\" : { \"total\" : 1 } }",
            "{\"error\":\"invalid_arguments\",\"code\":\"validation.invalid_date\",\"message\":\"fromDate must be an ISO date\",\"type\":\"VALIDATION\"}",
            "{\"error\":\"permission_denied\",\"code\":\"report:revenue\",\"message\":\"This tool requires report:revenue\",\"type\":\"AUTHORIZATION\"}",
        ];
        string[] statuses = [AiToolCallStatus.Success, AiToolCallStatus.Error, AiToolCallStatus.RejectedPermission];

        for (int index = 0; index < modelToolContents.Length; index++)
        {
            _ctx.AiToolCallLogs.Add(new AiToolCallLog
            {
                Message = message,
                ToolName = "getSalesByPeriod",
                InputJson = "{}",
                OutputJson = modelToolContents[index],
                Status = statuses[index],
                ErrorMessage = index == 0 ? null : "structured tool error",
                LatencyMs = 1,
                CreatedAt = now,
            });
        }
        await _ctx.SaveChangesAsync();
        _ctx.ChangeTracker.Clear();

        List<AiToolCallLog> persisted = await _ctx.AiToolCallLogs.OrderBy(log => log.Id).ToListAsync();
        persisted.Should().HaveCount(3);
        for (int index = 0; index < persisted.Count; index++)
        {
            persisted[index].OutputJson.Should().NotBeNull();
            JsonNode.DeepEquals(JsonNode.Parse(modelToolContents[index]), JsonNode.Parse(persisted[index].OutputJson!))
                .Should().BeTrue();
        }
    }
}
