using Rpom.Domain.Common;

namespace Rpom.Domain.Ai;

/// <summary>
///     Audit trace of tool invocations within an ASSISTANT message. Sub-detail of AiMessage.
///     Indexable for metrics (usage, latency) + permission audit (REJECTED_PERMISSION).
///     Data tools enforce the calling user's mapped StaffAccountPermission; explainConcept and
///     presentReport require only the chat endpoint's ai:ask permission.
/// </summary>
public class AiToolCallLog : Entity
{
    public long Id { get; set; }

    /// <summary>Parent ASSISTANT message that issued this tool call.</summary>
    public long MessageId { get; set; }

    /// <summary>
    ///     getRevenueSummary | getRevenueBreakdown | getRevenueBills | getCashDocuments |
    ///     getShiftSessions | getItemSalesDetails | getCategoryPerformance | getItemPerformance |
    ///     getTopSellers | getTopOrderStaffByItem | getIngredientConsumption | getStockAlerts |
    ///     getStockLevel | getTicketOperations | getCartOperations | getOrderItemOperations |
    ///     getPaymentOperations | explainConcept | presentReport |
    ///     getTopOrderStaffByItem | getTicketOperations | getCartOperations | getOrderItemOperations |
    ///     getPaymentOperations.
    /// </summary>
    public string ToolName { get; set; } = null!;

    /// <summary>Tool input parameters as JSON.</summary>
    public string InputJson { get; set; } = null!;

    /// <summary>
    ///     Model-visible tool output for successes and structured errors. PostgreSQL jsonb may normalize
    ///     formatting, so a reloaded value is JSON-semantically equal to the content sent to the model.
    /// </summary>
    public string? OutputJson { get; set; }

    /// <summary>SUCCESS | ERROR | TIMEOUT | REJECTED_PERMISSION (see <see cref="AiToolCallStatus" />).</summary>
    public string Status { get; set; } = AiToolCallStatus.Success;

    /// <summary>Populated when Status != SUCCESS.</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>Execution time in ms — for performance monitoring + §10 evaluation metrics.</summary>
    public int? LatencyMs { get; set; }

    public DateTime CreatedAt { get; set; }

    public virtual AiMessage Message { get; set; } = null!;
}
