using Rpom.Domain.Common;

namespace Rpom.Domain.Operations;
public class KitchenNotification : Entity
{
    public long Id { get; set; }
    public string Type { get; set; } = null!;
    public string Title { get; set; } = null!;
    public string Body { get; set; } = null!;
    public int? RefItemId { get; set; }
    public int? CreatedByKitchenStationId { get; set; }
    public int CreatedByStaffId { get; set; }
    public DateTime CreatedAt { get; set; }
}
