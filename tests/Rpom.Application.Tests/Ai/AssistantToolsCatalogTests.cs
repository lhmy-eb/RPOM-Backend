using System.Text.Json;
using FluentAssertions;
using Rpom.Application.Access;
using Rpom.Infrastructure.Ai.Chat;
using Rpom.Infrastructure.Ai.Chat.ReportTools;

namespace Rpom.Application.Tests.Ai;

public sealed class AssistantToolsCatalogTests
{
    private static readonly string[] ExpectedTools =
    [
        "getRevenueSummary", "getRevenueBreakdown", "getRevenueBills",
        "getCashDocuments", "getShiftSessions", "getItemSalesDetails",
        "getCategoryPerformance", "getItemPerformance", "getTopSellers",
        "getTopOrderStaffByItem", "getIngredientConsumption", "getStockAlerts",
        "getStockLevel", "getTicketOperations", "getCartOperations",
        "getOrderItemOperations", "getPaymentOperations", "explainConcept",
        "presentReport",
    ];

    [Fact]
    public void Defs_ExposeOnlyTheApprovedSemanticCatalog()
    {
        string[] names = AssistantTools.Defs.Select(tool => tool.Function.Name).ToArray();

        names.Should().BeEquivalentTo(ExpectedTools);
        names.Should().OnlyHaveUniqueItems();
        names.Should().NotContain(
            "getSalesByPeriod", "compareSalesPeriods", "analyzeItemPerformance", "getCashVariance");
    }

    [Fact]
    public void ReportSchemas_DeclareExactlyTheApprovedFilters()
    {
        AssertProperties("getRevenueSummary",
            "fromDate", "toDate", "counterId", "counterSearch", "areaId", "areaSearch",
            "shiftId", "shiftSearch", "compareFromDate", "compareToDate");
        AssertProperties("getRevenueBreakdown",
            "fromDate", "toDate", "counterId", "counterSearch", "areaId", "areaSearch",
            "shiftId", "shiftSearch", "seriesType", "groupBy", "pageNumber", "pageSize");
        AssertProperties("getRevenueBills",
            "fromDate", "toDate", "counterId", "counterSearch", "areaId", "areaSearch",
            "shiftId", "shiftSearch", "pageNumber", "pageSize");
        AssertProperties("getCashDocuments",
            "fromDate", "toDate", "counterId", "counterSearch", "cashDrawerSessionId",
            "direction", "status", "documentId", "documentCode", "documentTypeId",
            "documentTypeSearch", "partySearch", "minAmount", "maxAmount", "pageNumber", "pageSize");
        AssertProperties("getShiftSessions",
            "fromDate", "toDate", "counterId", "counterSearch", "shiftId", "shiftSearch",
            "cashDrawerSessionId", "staffSearch", "pageNumber", "pageSize");
        AssertProperties("getItemSalesDetails",
            "fromDate", "toDate", "counterId", "counterSearch", "areaId", "areaSearch",
            "ticketId", "ticketCode", "pageNumber", "pageSize");
        AssertProperties("getCategoryPerformance",
            "fromDate", "toDate", "counterId", "counterSearch", "areaId", "areaSearch",
            "categoryId", "categorySearch", "pageNumber", "pageSize");
        AssertProperties("getItemPerformance",
            "fromDate", "toDate", "counterId", "counterSearch", "areaId", "areaSearch",
            "categoryId", "categorySearch", "itemId", "itemCode", "itemSearch", "pageNumber", "pageSize");
        AssertProperties("getTopSellers",
            "fromDate", "toDate", "counterId", "counterSearch", "areaId", "areaSearch", "topN", "by");
        AssertProperties("getTopOrderStaffByItem",
            "fromDate", "toDate", "counterId", "counterSearch", "areaId", "areaSearch",
            "itemId", "itemCode", "itemSearch", "pageNumber", "pageSize");
        AssertProperties("getIngredientConsumption",
            "fromDate", "toDate", "itemId", "itemCode", "itemSearch", "pageNumber", "pageSize");
        AssertProperties("getStockAlerts",
            "itemId", "itemCode", "itemSearch", "stockStatus", "pageNumber", "pageSize");
        AssertProperties("getStockLevel",
            "itemId", "itemCode", "itemSearch", "lowOnly", "pageNumber", "pageSize");
    }

    [Fact]
    public void Schemas_DoNotAdvertiseUnsafeOrUnsupportedFilters()
    {
        Properties("getRevenueBills").TryGetProperty("ticketId", out _).Should().BeFalse();

        foreach (string name in new[] { "getStockAlerts", "getStockLevel" })
        {
            JsonElement properties = Properties(name);
            foreach (string field in new[] { "fromDate", "toDate", "counterId", "areaId" })
            {
                properties.TryGetProperty(field, out _).Should().BeFalse($"{name} is a current snapshot");
            }
        }

        JsonElement consumption = Properties("getIngredientConsumption");
        consumption.TryGetProperty("counterId", out _).Should().BeFalse();
        consumption.TryGetProperty("areaId", out _).Should().BeFalse();
    }

    [Fact]
    public void Schemas_BoundPagingAndEnumeratedChoices()
    {
        AssertEnum("getRevenueBreakdown", "seriesType", "BREAKDOWN", "CURRENT_VS_PREVIOUS");
        AssertEnum("getRevenueBreakdown", "groupBy", "AUTO", "DAY", "HOUR", "COUNTER", "AREA", "SHIFT", "WEEK", "MONTH", "YEAR");
        AssertEnum("getTopSellers", "by", "REVENUE", "QUANTITY");
        AssertEnum("getCashDocuments", "direction", "RECEIVE", "PAYMENT");
        AssertEnum("getCashDocuments", "status", "ACTIVE", "VOIDED", "ALL");
        AssertEnum("getStockAlerts", "stockStatus", "NEGATIVE", "LOW", "OK");

        var expectedMaximums = new Dictionary<string, int>
        {
            ["getRevenueBreakdown"] = 50,
            ["getRevenueBills"] = 25,
            ["getCashDocuments"] = 50,
            ["getShiftSessions"] = 25,
            ["getItemSalesDetails"] = 5,
            ["getCategoryPerformance"] = 50,
            ["getItemPerformance"] = 50,
            ["getTopOrderStaffByItem"] = 10,
            ["getIngredientConsumption"] = 50,
            ["getStockAlerts"] = 50,
            ["getStockLevel"] = 50,
        };

        foreach ((string name, int maximum) in expectedMaximums)
        {
            JsonElement pageSize = Properties(name).GetProperty("pageSize");
            pageSize.GetProperty("minimum").GetInt32().Should().Be(1);
            pageSize.GetProperty("maximum").GetInt32().Should().Be(maximum);
        }

        JsonElement topN = Properties("getTopSellers").GetProperty("topN");
        topN.GetProperty("minimum").GetInt32().Should().Be(1);
        topN.GetProperty("maximum").GetInt32().Should().Be(50);
    }

    [Fact]
    public void ReportTools_UseTheApprovedPermissionBoundary()
    {
        AssistantReportTools.RequiredPermissions.Should().BeEquivalentTo(
            new Dictionary<string, string>
            {
                ["getRevenueSummary"] = Permissions.ReportRevenue,
                ["getRevenueBreakdown"] = Permissions.ReportRevenue,
                ["getRevenueBills"] = Permissions.ReportRevenue,
                ["getCashDocuments"] = Permissions.CashDocumentView,
                ["getShiftSessions"] = Permissions.ReportShift,
                ["getItemSalesDetails"] = Permissions.ReportItemConsumption,
                ["getCategoryPerformance"] = Permissions.ReportItemConsumption,
                ["getItemPerformance"] = Permissions.ReportItemConsumption,
                ["getTopSellers"] = Permissions.ReportItemConsumption,
                ["getTopOrderStaffByItem"] = Permissions.ReportItemConsumption,
                ["getIngredientConsumption"] = Permissions.ReportItemConsumption,
                ["getStockAlerts"] = Permissions.ReportItemConsumption,
                ["getStockLevel"] = Permissions.InventoryView,
            });
    }

    [Fact]
    public void SystemPrompt_MapsBusinessAliasesToSemanticTools()
    {
        string prompt = AssistantTools.BuildSystemPrompt(new DateTime(2026, 9, 3));

        prompt.Should().Contain("doanh thu, tiền bán hàng, tiền hàng, doanh số");
        prompt.Should().Contain("hóa đơn, hoá đơn, bill, phiếu, ticket");
        prompt.Should().Contain("giảm giá, chiết khấu");
        prompt.Should().Contain("phí phục vụ, phí dịch vụ");
        prompt.Should().Contain("phiếu thu, khoản thu, thu ngoài bán hàng");
        prompt.Should().Contain("phiếu chi, khoản chi, chi tiền mặt");
        prompt.Should().Contain("ca, phiên quỹ, bàn giao quỹ, lệch quỹ");
        prompt.Should().Contain("món, mặt hàng, sản phẩm");
        prompt.Should().Contain("nguyên liệu, tiêu hao");
        prompt.Should().Contain("tồn kho, tồn hiện tại, tồn giữ chỗ, sắp hết, dưới ngưỡng");

        prompt.Should().Contain("getRevenueSummary");
        prompt.Should().Contain("getRevenueBreakdown");
        prompt.Should().Contain("getCashDocuments");
        prompt.Should().Contain("getShiftSessions");
        prompt.Should().Contain("getStockAlerts");
        prompt.Should().Contain("getStockLevel");
    }

    [Fact]
    public void SystemPrompt_ExplainsDomainBoundariesAndChartDataReacquisition()
    {
        string prompt = AssistantTools.BuildSystemPrompt(new DateTime(2026, 9, 3));

        prompt.Should().Contain("Ticket").And.Contain("OPEN/CLOSED/CANCELLED");
        prompt.Should().Contain("TicketInvoice").And.Contain("bất biến");
        prompt.Should().Contain("CartItem").And.Contain("giỏ nháp");
        prompt.Should().Contain("OrderItem").And.Contain("vòng đời món");
        prompt.Should().Contain("TicketPaymentDetail").And.Contain("vòng đời thanh toán");
        prompt.Should().Contain("Document").And.Contain("không phải doanh thu bán hàng");
        prompt.Should().Contain("CashDrawerSession").And.Contain("chênh lệch quỹ");
        prompt.Should().Contain("gọi lại công cụ dữ liệu");
        prompt.Should().Contain("bộ lọc của ngữ cảnh hội thoại");
        prompt.Should().Contain("không thay thế bằng chỉ số gần giống");

        prompt.Should().NotContain("getSalesByPeriod");
        prompt.Should().NotContain("compareSalesPeriods");
        prompt.Should().NotContain("analyzeItemPerformance");
        prompt.Should().NotContain("getCashVariance");
    }

    private static void AssertProperties(string toolName, params string[] expected)
    {
        Properties(toolName).EnumerateObject().Select(property => property.Name)
            .Should().BeEquivalentTo(expected, options => options.WithoutStrictOrdering());
    }

    private static void AssertEnum(string toolName, string propertyName, params string[] expected)
    {
        Properties(toolName).GetProperty(propertyName).GetProperty("enum")
            .EnumerateArray().Select(value => value.GetString())
            .Should().BeEquivalentTo(expected);
    }

    private static JsonElement Properties(string toolName) =>
        AssistantTools.Defs.Single(tool => tool.Function.Name == toolName)
            .Function.Parameters.GetProperty("properties");
}
