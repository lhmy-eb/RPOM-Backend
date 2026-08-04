using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Domain.Ai;

namespace Rpom.Infrastructure.Ai.Chat;

/// <summary>Re-chunks + re-embeds a <see cref="RestaurantKnowledge"/> article into RagDocumentChunk
/// (SourceType=RESTAURANT_KNOWLEDGE, SourceId=knowledgeId). Graceful when embeddings are unconfigured:
/// chunks are still stored (with a null Embedding) rather than the whole operation failing.</summary>
internal sealed class RestaurantKnowledgeIndexer(
    IDbContext db,
    IEmbeddingService embedding,
    IDateTimeProvider clock) : IRestaurantKnowledgeIndexer
{
    private const int MaxChunkChars = 2000;
    private const string EmbeddingModelName = "text-embedding-3-small";

    public async Task ReindexAsync(long knowledgeId, CancellationToken ct)
    {
        RestaurantKnowledge? article = await db.RestaurantKnowledge
            .FirstOrDefaultAsync(x => x.Id == knowledgeId, ct);

        if (article is null || !article.IsActive)
        {
            await RemoveChunksAsync(knowledgeId, ct);
            return;
        }

        await RemoveChunksAsync(knowledgeId, ct);

        List<string> chunks = SplitIntoChunks(article.Content);
        DateTime now = clock.UtcNow;

        for (int i = 0; i < chunks.Count; i++)
        {
            string chunkText = chunks[i];
            float[]? vec = await embedding.EmbedAsync(chunkText, ct);

            db.RagDocumentChunks.Add(new RagDocumentChunk
            {
                SourceType = RagSourceType.RestaurantKnowledge,
                SourceId = knowledgeId,
                SourceRef = article.Title,
                ChunkText = chunkText,
                ChunkOrder = i,
                Embedding = vec is null ? null : new Pgvector.Vector(vec),
                EmbeddingModel = vec is null ? null : EmbeddingModelName,
                IsActive = true,
                IndexedAt = now,
                CreatedAt = now,
                UpdatedAt = now,
            });
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveAsync(long knowledgeId, CancellationToken ct)
    {
        await RemoveChunksAsync(knowledgeId, ct);
    }

    private async Task RemoveChunksAsync(long knowledgeId, CancellationToken ct)
    {
        List<RagDocumentChunk> existing = await db.RagDocumentChunks
            .Where(x => x.SourceType == RagSourceType.RestaurantKnowledge && x.SourceId == knowledgeId)
            .ToListAsync(ct);

        if (existing.Count > 0)
        {
            db.RagDocumentChunks.RemoveRange(existing);
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>Splits on blank lines (paragraphs), then greedily packs paragraphs into chunks up to
    /// ~<see cref="MaxChunkChars"/> chars. Empty/whitespace content yields zero chunks.</summary>
    private static List<string> SplitIntoChunks(string content)
    {
        var chunks = new List<string>();
        if (string.IsNullOrWhiteSpace(content))
        {
            return chunks;
        }

        string[] paragraphs = content
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToArray();

        if (paragraphs.Length == 0)
        {
            return chunks;
        }

        var current = new System.Text.StringBuilder();
        foreach (string paragraph in paragraphs)
        {
            if (current.Length > 0 && current.Length + 2 + paragraph.Length > MaxChunkChars)
            {
                chunks.Add(current.ToString());
                current.Clear();
            }

            if (current.Length > 0)
            {
                current.Append("\n\n");
            }

            current.Append(paragraph);
        }

        if (current.Length > 0)
        {
            chunks.Add(current.ToString());
        }

        return chunks;
    }
}
