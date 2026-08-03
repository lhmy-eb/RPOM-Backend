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

    [Fact]
    public void ResolveDataRef_DescendsIntoSingleArrayProperty_WhenRefPointsAtObject()
    {
        // Model referenced the whole tool-result object ("r1") instead of "r1.items".
        var cache = new Dictionary<string, JsonElement>
        {
            ["r1"] = JsonDocument.Parse("""{"items":[{"itemName":"Phở","revenue":500000},{"itemName":"Cơm","revenue":250000}]}""").RootElement,
        };
        var vizArgs = JsonDocument.Parse(
            """{"visualizations":[{"kind":"chart","title":"Top","chartType":"bar","xField":"itemName","series":[{"name":"Doanh thu","field":"revenue"}],"dataRef":"r1"}]}""").RootElement;

        var result = AgentService.BuildVisualizations(vizArgs, cache);

        result[0].Data.Should().HaveCount(2);
        result[0].Data![0]["itemName"]!.ToString().Should().Be("Phở");
    }

    [Fact]
    public void ResolveDataRef_ToleratesEnvelopeDataSegment()
    {
        // Model mirrored the tool-output envelope shape and wrote "r1.data.items",
        // but the cache stores only the inner payload {items:[...]} under "r1".
        var cache = new Dictionary<string, JsonElement>
        {
            ["r1"] = JsonDocument.Parse("""{"items":[{"itemName":"Phở","revenue":500000}]}""").RootElement,
        };
        var vizArgs = JsonDocument.Parse(
            """{"visualizations":[{"kind":"chart","title":"Top","chartType":"bar","xField":"itemName","series":[{"name":"DT","field":"revenue"}],"dataRef":"r1.data.items"}]}""").RootElement;

        var result = AgentService.BuildVisualizations(vizArgs, cache);

        result[0].Data.Should().HaveCount(1);
        result[0].Data![0]["itemName"]!.ToString().Should().Be("Phở");
    }

    [Fact]
    public void BuildVisualizations_Table_ParsesColumnsAndData()
    {
        var cache = new Dictionary<string, JsonElement>
        {
            ["r2"] = JsonDocument.Parse("""[{"itemName":"Phở","qty":10,"revenue":500000},{"itemName":"Cơm","qty":5,"revenue":250000}]""").RootElement,
        };
        var args = JsonDocument.Parse(
            """{"visualizations":[{"kind":"table","title":"Top món","columns":[{"field":"itemName","header":"Món"},{"field":"qty","header":"SL"},{"field":"revenue","header":"Doanh thu","format":"money"}],"dataRef":"r2"}]}""").RootElement;

        var result = AgentService.BuildVisualizations(args, cache);

        result.Should().HaveCount(1);
        result[0].Kind.Should().Be("table");
        result[0].Columns.Should().HaveCount(3);
        result[0].Columns![2].Format.Should().Be("money");
        result[0].Data.Should().HaveCount(2);
    }

    [Fact]
    public void BuildVisualizations_Kpi_ParsesMetricsFromInlineData()
    {
        var args = JsonDocument.Parse(
            """{"visualizations":[{"kind":"kpi","title":"So sánh","metrics":[{"label":"Kỳ này","value":"12.000.000","unit":"đ"},{"label":"Thay đổi","value":"+8%"}]}]}""").RootElement;

        var result = AgentService.BuildVisualizations(args, new Dictionary<string, JsonElement>());

        result.Should().HaveCount(1);
        result[0].Kind.Should().Be("kpi");
        result[0].Metrics.Should().HaveCount(2);
        result[0].Metrics![0].Label.Should().Be("Kỳ này");
        result[0].Metrics![1].Value.Should().Be("+8%");
    }
}
