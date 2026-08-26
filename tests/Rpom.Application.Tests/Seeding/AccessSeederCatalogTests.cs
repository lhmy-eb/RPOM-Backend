using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Access;

namespace Rpom.Application.Tests.Seeding;

public sealed class AccessSeederCatalogTests(EssentialSeedFixture fixture)
    : IClassFixture<EssentialSeedFixture>
{
    private readonly SeedTestHost _host = fixture;

    [Fact]
    public void PagesAll_ContainsAiAnalysisPromptManagementPage()
    {
        Pages.All.Should().Contain("nexterp.ai_analysis_prompts");
    }

    [Fact]
    public async Task SeedAsync_AddsAiAnalysisPromptManagementPageToNextErpCatalog()
    {
        var page = await _host.Db.Pages
            .Include(x => x.Module)
            .SingleOrDefaultAsync(x => x.Code == "nexterp.ai_analysis_prompts");

        page.Should().NotBeNull();
        page!.Name.Should().Be("Cấu hình prompt phân tích AI");
        page.Module.Code.Should().Be(Modules.NextErp);
    }
}
