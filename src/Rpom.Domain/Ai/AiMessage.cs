using Rpom.Domain.Common;

namespace Rpom.Domain.Ai;

/// <summary>
///     Single message in an AiConversation. Weak entity — cannot exist without parent.
///     Append-only by service contract. Actor derived from parent OwnerStaffId for USER,
///     "system" for non-USER messages (no CreatedByStaffId column).
/// </summary>
public class AiMessage : Entity
{
    public long Id { get; set; }

    /// <summary>Parent conversation. Cascade delete with conversation.</summary>
    public long ConversationId { get; set; }

    /// <summary>USER | ASSISTANT | TOOL_CALL | SYSTEM (see <see cref="AiMessageRole" />).</summary>
    public string Role { get; set; } = null!;

    /// <summary>Message body. For USER/ASSISTANT/SYSTEM: text. For TOOL_CALL: JSON of tool input/output.</summary>
    public string Content { get; set; } = null!;

    /// <summary>Order within conversation (1, 2, 3, ...). Stable; no insertions between.</summary>
    public int SequenceNumber { get; set; }

    /// <summary>
    ///     Idempotency identity for a user turn finalized after the provider call. Historical and
    ///     non-user messages keep NULL; new user messages receive one unique value.
    /// </summary>
    public Guid? TurnId { get; set; }

    /// <summary>LLM token count snapshot — for cost tracking + context-window management.</summary>
    public int? TokenCount { get; set; }

    /// <summary>
    ///     JSON array of the visualizations rendered for this ASSISTANT turn (the resolved
    ///     AiVisualization list). NULL for turns with no charts and for non-ASSISTANT messages.
    ///     Persisted so reopening a past session re-renders its charts, not only its text.
    /// </summary>
    public string? VisualizationsJson { get; set; }

    /// <summary>
    ///     Serialized report inputs used only to retain analysis provenance. This is internal
    ///     context and is intentionally excluded from conversation responses.
    /// </summary>
    public string? ReportContextJson { get; set; }

    public DateTime CreatedAt { get; set; }

    public virtual AiConversation Conversation { get; set; } = null!;
    public virtual ICollection<AiToolCallLog> ToolCalls { get; set; } = new List<AiToolCallLog>();
}
