using Rpom.Domain.Common;

namespace Rpom.Domain.Ai;

/// <summary>An operational-knowledge article the restaurant authors (process, policy, how-to).
/// Edited whole in the ERP; on save it is chunked + embedded into RagDocumentChunk
/// (SourceType=RESTAURANT_KNOWLEDGE, SourceId=this.Id) for the AI assistant's explainConcept tool.</summary>
public class RestaurantKnowledge : Entity
{
    public long Id { get; set; }
    public string Title { get; set; } = null!;
    public string Content { get; set; } = null!;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
