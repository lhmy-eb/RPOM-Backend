using System.Text.Json;
using FluentAssertions;
using Rpom.Infrastructure.Ai.Chat;

namespace Rpom.Application.Tests.Ai;

public class AgentVisualizationTests
{
    [Fact]
    public void ResolveDataRef_InjectsRowsFromCachedToolResult()
    {
        var cache = new Dictionary<string, JsonElement>
        {
            ["r1"] = JsonDocument.Parse("""{"total":74,"daily":[{"day":"14","revenue":12},{"day":"15","revenue":9}]}""").RootElement,
        };
        var vizArgs = JsonDocument.Parse(
            """{"visualizations":[{"kind":"chart","title":"DT","chartType":"line","xField":"day","series":[{"name":"Doanh thu","field":"revenue"}],"dataRef":"r1.daily"}]}""").RootElement;

        var result = AgentService.BuildVisualizations(vizArgs, cache);

        result.Should().HaveCount(1);
        result[0].ChartType.Should().Be("line");
        result[0].Data.Should().HaveCount(2);
        result[0].Data![0]["revenue"]!.ToString().Should().Be("12");
    }
}
