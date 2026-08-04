namespace Rpom.Application.Abstraction.Ai;

/// <summary>Turns text into an embedding vector via the configured provider.
/// Returns null when embeddings are not configured (graceful degradation — same as chat).</summary>
public interface IEmbeddingService
{
    Task<float[]?> EmbedAsync(string text, CancellationToken ct);
}
