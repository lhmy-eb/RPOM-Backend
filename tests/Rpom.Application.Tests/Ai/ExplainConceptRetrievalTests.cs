using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Pgvector;
using Rpom.Domain.Ai;
using Rpom.Infrastructure.Ai.Chat;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Ai;

public sealed class ExplainConceptRetrievalTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(),
                npgsqlOptions => npgsqlOptions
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

    /// <summary>Deterministic 1536-dim vector: all zeros except index 0 = a.</summary>
    private static float[] V(float a)
    {
        var v = new float[1536];
        v[0] = a;
        return v;
    }

    [Fact]
    public async Task RetrieveKnowledgeAsync_ReturnsOnlyRestaurantKnowledge_ClosestFirst()
    {
        DateTime now = DateTime.UtcNow;

        var chunkA = new RagDocumentChunk
        {
            SourceType = RagSourceType.RestaurantKnowledge,
            SourceRef = "Quy trình mở ca",
            SourceId = null,
            ChunkText = "Trước khi mở ca, thu ngân kiểm tiền đầu ca và xác nhận trên hệ thống.",
            ChunkOrder = 0,
            Embedding = new Vector(V(1.0f)),
            IsActive = true,
            IndexedAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        };
        var chunkB = new RagDocumentChunk
        {
            SourceType = RagSourceType.Glossary,
            SourceRef = "Glossary X",
            SourceId = null,
            ChunkText = "Định nghĩa thuật ngữ X trong hệ thống.",
            ChunkOrder = 0,
            Embedding = new Vector(V(-1.0f)),
            IsActive = true,
            IndexedAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        };
        _ctx.RagDocumentChunks.AddRange(chunkA, chunkB);
        await _ctx.SaveChangesAsync();

        float[] queryVector = V(1.0f); // closest to chunk A

        var result = await AgentService.RetrieveKnowledgeAsync(_ctx, queryVector, 4, CancellationToken.None);

        result.Should().ContainSingle(r => r.SourceRef == "Quy trình mở ca");
        result.Should().NotContain(r => r.SourceRef == "Glossary X");
    }
}
