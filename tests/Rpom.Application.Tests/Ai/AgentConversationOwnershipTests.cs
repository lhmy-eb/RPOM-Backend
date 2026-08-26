using System.Net;
using System.Text;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Configuration;
using Rpom.Domain.Access;
using Rpom.Domain.Ai;
using Rpom.Infrastructure.Ai.Chat;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Ai;

public sealed class AgentConversationOwnershipTests : IAsyncLifetime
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
    public async Task RunAsync_ForeignConversationIdCreatesCallerConversationWithoutReplayingOrChangingVictimHistory()
    {
        DateTime now = new(2026, 8, 23, 8, 0, 0, DateTimeKind.Utc);
        await SeedStaffAsync(now);
        var victim = new AiConversation
        {
            OwnerStaffId = 1,
            Title = "Victim conversation",
            Status = AiConversationStatus.Active,
            StartedAt = now,
            CreatedAt = now,
            UpdatedAt = now,
            MessageCount = 2,
        };
        _ctx.AiConversations.Add(victim);
        await _ctx.SaveChangesAsync();
        _ctx.AiMessages.AddRange(
            new AiMessage { ConversationId = victim.Id, Role = AiMessageRole.User, Content = "victim-secret", SequenceNumber = 1, CreatedAt = now },
            new AiMessage { ConversationId = victim.Id, Role = AiMessageRole.Assistant, Content = "victim-answer", SequenceNumber = 2, CreatedAt = now });
        await _ctx.SaveChangesAsync();

        var recordingHandler = new RecordingHandler();
        AgentService agent = CreateAgent(recordingHandler, now);
        AgentTurnResult result = await agent.RunAsync(
            2, new HashSet<string>(), victim.Id, "attacker message", null, CancellationToken.None);

        result.ConversationId.Should().NotBe(victim.Id);
        AiConversation callerConversation = await _ctx.AiConversations.SingleAsync(c => c.Id == result.ConversationId);
        callerConversation.OwnerStaffId.Should().Be(2);
        callerConversation.MessageCount.Should().Be(2);

        AiConversation unchangedVictim = await _ctx.AiConversations.AsNoTracking().SingleAsync(c => c.Id == victim.Id);
        unchangedVictim.MessageCount.Should().Be(2);
        List<AiMessage> victimMessages = await _ctx.AiMessages.AsNoTracking()
            .Where(m => m.ConversationId == victim.Id).OrderBy(m => m.SequenceNumber).ToListAsync();
        victimMessages.Select(m => m.Content).Should().Equal("victim-secret", "victim-answer");
        recordingHandler.Requests.Should().ContainSingle();
        recordingHandler.Requests.Single().Should().NotContain("victim-secret");
        recordingHandler.Requests.Single().Should().NotContain("victim-answer");
    }

    private AgentService CreateAgent(RecordingHandler handler, DateTime now)
    {
        var values = new Dictionary<string, string?>
        {
            [ConfigCodes.AzureOpenAiEndpoint] = "https://ai.example.test",
            [ConfigCodes.AzureOpenAiApiKey] = "test-key",
            [ConfigCodes.AzureOpenAiDeployment] = "test-deployment",
        };
        var config = new FakeConfig(values);
        var client = new AzureChatCompletionClient(new HttpClient(handler), config, NullLogger<AzureChatCompletionClient>.Instance);
        var sender = Substitute.For<ISender>();
        var embedding = Substitute.For<IEmbeddingService>();
        var dispatcher = new AssistantToolDispatcher(sender, embedding, _ctx);
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(now);
        return new AgentService(client, _ctx, clock, dispatcher, NullLogger<AgentService>.Instance);
    }

    private async Task SeedStaffAsync(DateTime now)
    {
        var role = new Role { Id = 1, Code = "TEST", Name = "Test", IsSystemRole = true, CreatedAt = now, UpdatedAt = now };
        _ctx.AddRange(role,
            new StaffAccount { Id = 1, Username = "victim", FullName = "Victim", PasswordHash = "hash", RoleId = role.Id, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new StaffAccount { Id = 2, Username = "attacker", FullName = "Attacker", PasswordHash = "hash", RoleId = role.Id, IsActive = true, CreatedAt = now, UpdatedAt = now });
        await _ctx.SaveChangesAsync();
    }

    private sealed class FakeConfig(Dictionary<string, string?> values) : IConfigValueService
    {
        public Task<string?> GetAsync(string code, CancellationToken ct = default) => Task.FromResult(values.GetValueOrDefault(code));
        public Task<bool> ExistsAsync(string code, CancellationToken ct = default) => Task.FromResult(values.ContainsKey(code));
        public Task<bool> SetAsync(string code, string? value, int? updatedByStaffAccountId, CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"message":{"role":"assistant","content":"safe reply"},"finish_reason":"stop"}],"usage":{"total_tokens":1}}""", Encoding.UTF8, "application/json"),
            };
        }
    }
}
