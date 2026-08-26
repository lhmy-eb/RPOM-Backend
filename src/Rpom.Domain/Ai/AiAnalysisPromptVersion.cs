using Rpom.Domain.Access;
using Rpom.Domain.Common;

namespace Rpom.Domain.Ai;

/// <summary>
///     Immutable saved version of a global or report-scoped AI analysis prompt.
/// </summary>
public sealed class AiAnalysisPromptVersion : Entity
{
    public long Id { get; set; }
    public string ScopeKey { get; set; } = null!;
    public string Scope { get; set; } = null!;
    public string? ReportType { get; set; }
    public string Content { get; set; } = "";
    public int VersionNumber { get; set; }
    public bool IsActive { get; set; }
    public long? RestoredFromId { get; set; }
    public int CreatedByStaffId { get; set; }
    public DateTime CreatedAt { get; set; }

    public AiAnalysisPromptVersion? RestoredFrom { get; set; }
    public StaffAccount CreatedByStaff { get; set; } = null!;
}
