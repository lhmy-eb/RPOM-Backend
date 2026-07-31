using Rpom.Domain.Access;

namespace Rpom.Domain.Ai;

/// <summary>
///     AI-assisted "which ingredients to lock before we run out" suggestion.
///     OR (operations research) computes a baseline projected gain first (Or*);
///     the LLM may then review and override with its own verdict (Llm*) — LlmVerdict
///     is NULL until that call completes ("chưa qua AI"), never defaulted to REJECT.
///     Staff review is the final gate: only APPROVED suggestions drive a lock action.
/// </summary>
public class LockSuggestion
{
    public long Id { get; set; }
    public string Status { get; set; } = LockSuggestionStatus.Pending;
    public long? SupersededById { get; set; }

    public DateTime HorizonUntil { get; set; }
    public string HorizonSource { get; set; } = Ai.HorizonSource.Default;
    public string HorizonBasis { get; set; } = null!;

    public decimal OrProjectedGain { get; set; }

    public string? LlmVerdict { get; set; }          // null = LLM unavailable ("chưa qua AI")
    public decimal? LlmProjectedGain { get; set; }
    public string? LlmReasoning { get; set; }
    public bool IsBelowOrBaseline { get; set; }

    public long? AiConversationId { get; set; }
    public string? AiModel { get; set; }
    public int? AiLatencyMs { get; set; }
    public int? AiTokenCount { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public int? ReviewedByStaffId { get; set; }

    public virtual LockSuggestion? SupersededBy { get; set; }
    public virtual AiConversation? AiConversation { get; set; }
    public virtual StaffAccount? ReviewedByStaff { get; set; }
    public virtual ICollection<LockSuggestionIngredient> Ingredients { get; set; } = new List<LockSuggestionIngredient>();
    public virtual ICollection<LockSuggestionItem> Items { get; set; } = new List<LockSuggestionItem>();
}
