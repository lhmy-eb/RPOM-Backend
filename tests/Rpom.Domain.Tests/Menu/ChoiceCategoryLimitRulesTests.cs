using FluentAssertions;
using Rpom.Domain.Common;
using Rpom.Domain.Menu;

namespace Rpom.Domain.Tests.Menu;

/// <summary>
///     Rules shared by SetModifiers and UpdateChoiceCategory, so every case here stands for both
///     entry points: the same violation must be rejected whether the owner moved the modifiers or
///     moved the group's limits.
/// </summary>
public class ChoiceCategoryLimitRulesTests
{
    private static ChoiceCategoryLimitRules.Row Row(
        int itemId, int min, int max, bool isActive = true) =>
        new(itemId, $"Món {itemId}", min, max, isActive);

    [Fact]
    public void CoherentGroup_Passes()
    {
        Error? e = ChoiceCategoryLimitRules.Validate(1, 2, new[] { Row(20, 0, 2), Row(21, 0, 1) });
        e.Should().BeNull();
    }

    [Fact]
    public void MaxPerModifier_AboveMaxChoice_Rejected()
    {
        Error? e = ChoiceCategoryLimitRules.Validate(0, 2, new[] { Row(20, 0, 3) });
        e!.Code.Should().Be("Modifier.MaxPerModifierExceedsMaxChoice");
    }

    [Fact]
    public void MinPerModifier_AboveOwnMax_Rejected_EvenWhenSwitchedOff()
    {
        // A row whose own Min beats its own Max is incoherent data that would start rejecting
        // orders the moment the owner re-enables it, so IsActive=false is no excuse.
        Error? e = ChoiceCategoryLimitRules.Validate(0, 5, new[] { Row(20, 3, 2, isActive: false) });
        e!.Code.Should().Be("Modifier.MinPerModifierExceedsMaxPerModifier");
    }

    [Fact]
    public void SumOfMinPerModifier_AboveMaxChoice_Rejected()
    {
        Error? e = ChoiceCategoryLimitRules.Validate(0, 2, new[] { Row(20, 2, 2), Row(21, 1, 2) });
        e!.Code.Should().Be("Modifier.MinPerModifierSumExceedsMaxChoice");
    }

    [Fact]
    public void MinChoice_BeyondWhatTheGroupCanAddUpTo_Rejected()
    {
        // MinChoice 3 but the two options together top out at 2 — the cashier could never satisfy
        // the group, so the set menu would be unorderable.
        Error? e = ChoiceCategoryLimitRules.Validate(3, 4, new[] { Row(20, 0, 1), Row(21, 0, 1) });
        e!.Code.Should().Be("ChoiceCategory.MinChoiceUnreachable");
    }

    [Fact]
    public void RequiredGroup_WithNoModifiers_Rejected()
    {
        Error? e = ChoiceCategoryLimitRules.Validate(1, null, Array.Empty<ChoiceCategoryLimitRules.Row>());
        e!.Code.Should().Be("ChoiceCategory.MinChoiceUnreachable");
    }

    [Fact]
    public void OptionalGroup_WithNoModifiers_Passes()
    {
        Error? e = ChoiceCategoryLimitRules.Validate(0, 1, Array.Empty<ChoiceCategoryLimitRules.Row>());
        e.Should().BeNull();
    }

    [Fact]
    public void SwitchedOffModifiers_CountTowardNeitherLimit()
    {
        // Disabled rows are invisible to the cashier (GetMenu filters IsActive), so they must not
        // prop up MinChoice...
        Error? unreachable = ChoiceCategoryLimitRules.Validate(
            2, 2, new[] { Row(20, 0, 1), Row(21, 0, 2, isActive: false) });
        unreachable!.Code.Should().Be("ChoiceCategory.MinChoiceUnreachable");

        // ...nor eat into MaxChoice via their own minimums.
        Error? sum = ChoiceCategoryLimitRules.Validate(
            0, 1, new[] { Row(20, 1, 1), Row(21, 1, 1, isActive: false) });
        sum.Should().BeNull();
    }
}
