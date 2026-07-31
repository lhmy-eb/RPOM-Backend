using Rpom.Domain.Access;

namespace Rpom.Domain.Ai;

/// <summary>
///     Free-text operating context the AI reads when computing lock-suggestion horizons
///     (e.g. stated closing time, known slow/rush patterns). Single active row expected;
///     IsActive lets Owner/Manager retire stale context without losing history.
/// </summary>
public class AiRestaurantContext
{
    public int Id { get; set; }

    public string Content { get; set; } = null!;

    /// <summary>Staff who last edited this context. NULL if seeded/system-set.</summary>
    public int? UpdatedByStaffId { get; set; }

    public DateTime UpdatedAt { get; set; }

    public bool IsActive { get; set; } = true;

    public virtual StaffAccount? UpdatedByStaff { get; set; }
}
