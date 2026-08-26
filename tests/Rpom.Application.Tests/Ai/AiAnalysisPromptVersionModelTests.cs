using FluentAssertions;
using Rpom.Domain.Ai;

namespace Rpom.Application.Tests.Ai;

public sealed class AiAnalysisPromptVersionModelTests
{
    [Fact]
    public void NewVersion_HoldsAppendOnlyIdentityAndOptionalRestoreSource()
    {
        var row = new AiAnalysisPromptVersion
        {
            ScopeKey = "REPORT:TOP_ORDER_STAFF_BY_ITEM",
            Scope = "REPORT",
            ReportType = "TOP_ORDER_STAFF_BY_ITEM",
            Content = "Ưu tiên đào tạo chéo.",
            VersionNumber = 2,
            IsActive = true,
            RestoredFromId = 7,
            CreatedByStaffId = 1,
            CreatedAt = new DateTime(2026, 8, 26, 0, 0, 0, DateTimeKind.Utc),
        };

        row.ScopeKey.Should().Be("REPORT:TOP_ORDER_STAFF_BY_ITEM");
        row.RestoredFromId.Should().Be(7);
    }
}
