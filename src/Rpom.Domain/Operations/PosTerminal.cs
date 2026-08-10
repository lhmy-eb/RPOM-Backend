using Rpom.Domain.Common;

namespace Rpom.Domain.Operations;

/// <summary>
///     A physical POS machine, identified by its <see cref="DeviceToken" />. NOT bound to a counter — the
///     same machine can serve any counter. The operating counter is decided at runtime by the cashier's
///     open CashDrawerSession and the ticket being handled, not by a fixed column here.
/// </summary>
public class PosTerminal : Entity
{
    public int Id { get; set; }
    public string Name { get; set; } = null!;
    public string DeviceToken { get; set; } = null!;
    public DateTime? LastSeenAt { get; set; }
    public bool IsOnTicketScreen { get; set; } = true;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
