using System.Text.Json;
using FluentAssertions;
using Rpom.Infrastructure.Ai.Chat;

namespace Rpom.Application.Tests.Ai;

public class AgentVisualizationTests
{
    [Fact]
    public void ResolveDataRef_UsesExplicitOperationalBreakdown_AndNeverFallsBackToEnvelopeRows()
    {
        var cache = new Dictionary<string, JsonElement>
        {
            ["r1"] = JsonDocument.Parse("""{"summary":{"total":7},"breakdowns":{"byStatus":[{"status":"DONE","count":7}]},"rows":[{"id":1}],"returnedCount":1,"totalCount":7,"isTruncated":true}""").RootElement,
        };

        AgentService.BuildVisualizations(Args("r1.breakdowns.byStatus"), cache)
            .Single().Data.Should().ContainSingle();
        AgentService.BuildVisualizations(Args("r1.rows"), cache).Should().BeEmpty();
        AgentService.BuildVisualizations(Args("r1"), cache).Should().BeEmpty();
        AgentService.BuildVisualizations(Args("r1.data"), cache).Should().BeEmpty();
        AgentService.BuildVisualizations(Args("r1.breakdowns"), cache).Should().BeEmpty();
    }

    [Fact]
    public void ResolveDataRef_AcceptsNonTruncatedRows_ButRejectsNestedArrays()
    {
        var cache = new Dictionary<string, JsonElement>
        {
            ["r1"] = JsonDocument.Parse("""{"summary":{},"breakdowns":{"byStatus":[[{"status":"DONE"}]]},"rows":[{"id":1}],"totalCount":1,"isTruncated":false}""").RootElement,
        };

        AgentService.BuildVisualizations(Args("r1.rows", "id", "id"), cache)
            .Single().Data.Should().ContainSingle();
        AgentService.BuildVisualizations(Args("r1.breakdowns.byStatus"), cache).Should().BeEmpty();
    }

    [Fact]
    public void ResolveDataRef_RejectsNestedObjectsInOperationalRows_ButAcceptsFlatBreakdownAndRows()
    {
        var cache = new Dictionary<string, JsonElement>
        {
            ["r1"] = JsonDocument.Parse("""{"summary":{},"breakdowns":{"topStaffByItem":[{"itemName":"Coffee","staffName":"Alice","quantity":3}]},"rows":[{"itemName":"Coffee","topStaff":[{"staffName":"Alice","quantity":3}]}],"totalCount":1,"isTruncated":false}""").RootElement,
        };

        AgentService.BuildVisualizations(Args("r1.rows"), cache).Should().BeEmpty();
        AgentService.BuildVisualizations(
                Args("r1.breakdowns.topStaffByItem", "itemName", "quantity"), cache)
            .Single().Data.Should().ContainSingle();

        var flatRows = new Dictionary<string, JsonElement>
        {
            ["r2"] = JsonDocument.Parse("""{"summary":{},"breakdowns":{},"rows":[{"itemName":"Coffee","quantity":3,"active":true,"note":null}],"totalCount":1,"isTruncated":false}""").RootElement,
        };
        AgentService.BuildVisualizations(Args("r2.rows", "itemName", "quantity"), flatRows)
            .Single().Data.Should().ContainSingle();
    }

    [Fact]
    public void ResolveDataRef_AcceptsCompleteAutoReportRowsAndRejectsATruncatedExplicitPage()
    {
        var complete = new Dictionary<string, JsonElement>
        {
            ["r1"] = JsonDocument.Parse("""{"requestedGroupBy":"AUTO","effectiveGroupBy":"WEEK","rows":[{"label":"2026-W36","totalRevenue":100}],"totalCount":1,"isTruncated":false}""").RootElement,
        };
        var truncated = new Dictionary<string, JsonElement>
        {
            ["r1"] = JsonDocument.Parse("""{"requestedGroupBy":"DAY","effectiveGroupBy":"DAY","rows":[{"label":"2026-09-01","totalRevenue":100}],"totalCount":2,"isTruncated":true}""").RootElement,
        };

        AgentService.BuildVisualizations(Args("r1.rows", "label", "totalRevenue"), complete)
            .Single().Data.Should().ContainSingle();
        AgentService.BuildVisualizations(Args("r1.rows", "label", "totalRevenue"), truncated)
            .Should().BeEmpty();
        AgentService.BuildVisualizations(Args("r1.data.rows", "label", "totalRevenue"), truncated)
            .Should().BeEmpty();
    }

    [Fact]
    public void ResolveDataRef_AcceptsWireEnvelopeDataSegmentForCachedReportRows()
    {
        var cache = new Dictionary<string, JsonElement>
        {
            ["r1"] = JsonDocument.Parse("""{"rows":[{"label":"2026-07-01","totalRevenue":586440}],"totalCount":1,"isTruncated":false}""").RootElement,
        };

        AgentService.BuildVisualizations(Args("r1.data.rows", "label", "totalRevenue"), cache)
            .Single().Data.Should().ContainSingle();
    }

    private static JsonElement Args(
        string dataRef,
        string xField = "status",
        string seriesField = "count") => JsonDocument.Parse(
        $$"""{"visualizations":[{"kind":"chart","title":"test","chartType":"bar","xField":"{{xField}}","series":[{"name":"Số lượng","field":"{{seriesField}}"}],"dataRef":"{{dataRef}}"}]}""").RootElement;

    [Fact]
    public void BuildVisualizations_OmitsChart_WhenRequiredMetadataIsMissing()
    {
        JsonElement args = JsonDocument.Parse(
            """{"visualizations":[{"kind":"chart","title":"Thiếu loại","xField":"day","series":[{"name":"Doanh thu","field":"revenue"}],"inlineData":[{"day":"01","revenue":10}]}]}""").RootElement;

        AgentService.BuildVisualizations(args, new Dictionary<string, JsonElement>())
            .Should().BeEmpty();
    }

    [Fact]
    public void BuildVisualizations_OmitsEntries_WithoutRenderableContent()
    {
        JsonElement args = JsonDocument.Parse(
            """{"visualizations":[{"kind":"chart","title":"Rỗng","chartType":"bar","xField":"name","series":[{"name":"Số lượng","field":"quantity"}],"inlineData":[]},{"kind":"table","title":"Rỗng","columns":[{"field":"name","header":"Tên"}],"inlineData":[]},{"kind":"kpi","title":"Rỗng","metrics":[]}]}""").RootElement;

        AgentService.BuildVisualizations(args, new Dictionary<string, JsonElement>())
            .Should().BeEmpty();
    }

    [Fact]
    public void BuildVisualizations_OmitsChart_WhenSelectedFieldsAreAbsentFromData()
    {
        JsonElement args = JsonDocument.Parse(
            """{"visualizations":[{"kind":"chart","title":"Sai field","chartType":"bar","xField":"name","series":[{"name":"Doanh thu","field":"revenue"}],"inlineData":[{"itemName":"Phở","total":100000}]}]}""").RootElement;

        AgentService.BuildVisualizations(args, new Dictionary<string, JsonElement>())
            .Should().BeEmpty();
    }

    [Fact]
    public void BuildVisualizations_AcceptsCompleteChart_WithFlatInlineReportData()
    {
        JsonElement args = JsonDocument.Parse(
            """{"visualizations":[{"kind":"chart","title":"Doanh thu","chartType":"line","xField":"day","series":[{"name":"Doanh thu","field":"revenue"}],"inlineData":[{"day":"01","revenue":10}]}]}""").RootElement;

        var result = AgentService.BuildVisualizations(
            args, new Dictionary<string, JsonElement>());

        result.Should().ContainSingle();
        result.Single().Data.Should().ContainSingle();
    }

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
