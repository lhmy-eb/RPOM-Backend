using FluentAssertions;
using Rpom.Application.Inventory.CreateStockMovement;
using Rpom.Domain.Inventory;

namespace Rpom.Application.Tests.Inventory;

/// <summary>
/// Pure-unit coverage of CreateStockMovement.Validator (no DB) — focused on the
/// FR-OWN-15 rule that a reason is mandatory for adjustments (ADJUST_IN / ADJUST_OUT)
/// but optional for a fresh stock-in (STOCK_IN).
/// </summary>
public class CreateStockMovementValidatorTests
{
    private static CreateStockMovement.Command Cmd(string movementType, string? reason)
        => new(ItemId: 1, MovementType: movementType, Quantity: 5m, UomId: 1, Reason: reason);

    private static bool Valid(CreateStockMovement.Command cmd)
        => new CreateStockMovement.Validator().Validate(cmd).IsValid;

    [Fact]
    public void StockIn_WithoutReason_Passes()
        => Valid(Cmd(StockMovementType.StockIn, null)).Should().BeTrue();

    [Fact]
    public void AdjustIn_WithoutReason_Fails()
        => Valid(Cmd(StockMovementType.AdjustIn, null)).Should().BeFalse();

    [Fact]
    public void AdjustOut_WithoutReason_Fails()
        => Valid(Cmd(StockMovementType.AdjustOut, null)).Should().BeFalse();

    [Fact]
    public void AdjustOut_WithWhitespaceReason_Fails()
        => Valid(Cmd(StockMovementType.AdjustOut, "   ")).Should().BeFalse();

    [Fact]
    public void AdjustIn_WithReason_Passes()
        => Valid(Cmd(StockMovementType.AdjustIn, "Kiem ke phat hien thua")).Should().BeTrue();

    [Fact]
    public void AdjustOut_WithReason_Passes()
        => Valid(Cmd(StockMovementType.AdjustOut, "Hang hong")).Should().BeTrue();
}
