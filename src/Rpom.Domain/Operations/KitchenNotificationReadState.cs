using Rpom.Domain.Access;
using Rpom.Domain.Common;

namespace Rpom.Domain.Operations;
public class KitchenNotificationReadState : Entity
{
    public int StaffAccountId { get; set; }
    public long LastReadNotificationId { get; set; }
    public DateTime UpdatedAt { get; set; }

    public virtual StaffAccount StaffAccount { get; set; } = null!;
}
