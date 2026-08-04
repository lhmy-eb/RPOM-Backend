namespace Rpom.Application.Abstraction.Ai;

/// <summary>Re-chunks + re-embeds a knowledge article into RagDocumentChunk. Call after create/update.</summary>
public interface IRestaurantKnowledgeIndexer
{
    Task ReindexAsync(long knowledgeId, CancellationToken ct);
    Task RemoveAsync(long knowledgeId, CancellationToken ct);
}
