using System.Text.Json;
using Rpom.Application.Access;

namespace Rpom.Infrastructure.Ai.Chat.ReportTools;

/// <summary>Report-only assistant definitions and their ERP-equivalent permission boundaries.</summary>
internal static class AssistantReportTools
{
    public static readonly IReadOnlyDictionary<string, string> RequiredPermissions =
        new Dictionary<string, string>(StringComparer.Ordinal)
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
        };

    public static readonly IReadOnlySet<string> Names =
        RequiredPermissions.Keys.ToHashSet(StringComparer.Ordinal);

    public static readonly List<AzureChatCompletionClient.ChatTool> Defs =
    [
        Tool("getRevenueSummary",
            "Tổng quan doanh thu đã chốt sổ và đầy đủ KPI của báo cáo ERP. Dùng cho tổng tiền, hóa đơn, giảm giá, phí phục vụ, VAT, thanh toán hoặc so sánh hai kỳ.",
            """{"type":"object","properties":{"fromDate":{"type":"string","format":"date"},"toDate":{"type":"string","format":"date"},"counterId":{"type":"integer","minimum":1},"counterSearch":{"type":"string"},"areaId":{"type":"integer","minimum":1},"areaSearch":{"type":"string"},"shiftId":{"type":"integer","minimum":1},"shiftSearch":{"type":"string"},"compareFromDate":{"type":"string","format":"date"},"compareToDate":{"type":"string","format":"date"}},"required":["fromDate","toDate"]}"""),
        Tool("getRevenueBreakdown",
            "Một chuỗi doanh thu để vẽ biểu đồ: phân rã theo thời gian/quầy/khu vực/ca hoặc kỳ hiện tại so với kỳ trước. AUTO tự chọn độ chi tiết vừa payload.",
            """{"type":"object","properties":{"fromDate":{"type":"string","format":"date"},"toDate":{"type":"string","format":"date"},"counterId":{"type":"integer","minimum":1},"counterSearch":{"type":"string"},"areaId":{"type":"integer","minimum":1},"areaSearch":{"type":"string"},"shiftId":{"type":"integer","minimum":1},"shiftSearch":{"type":"string"},"seriesType":{"type":"string","enum":["BREAKDOWN","CURRENT_VS_PREVIOUS"]},"groupBy":{"type":"string","enum":["AUTO","DAY","HOUR","COUNTER","AREA","SHIFT","WEEK","MONTH","YEAR"]},"pageNumber":{"type":"integer","minimum":1,"default":1},"pageSize":{"type":"integer","minimum":1,"maximum":50,"default":25}},"required":["fromDate","toDate","seriesType"]}"""),
        Tool("getRevenueBills",
            "Danh sách hóa đơn chi tiết đúng như báo cáo doanh thu ERP, có phân trang. Không dùng để tìm riêng một số phiếu; câu hỏi đó dùng công cụ vận hành phiếu.",
            """{"type":"object","properties":{"fromDate":{"type":"string","format":"date"},"toDate":{"type":"string","format":"date"},"counterId":{"type":"integer","minimum":1},"counterSearch":{"type":"string"},"areaId":{"type":"integer","minimum":1},"areaSearch":{"type":"string"},"shiftId":{"type":"integer","minimum":1},"shiftSearch":{"type":"string"},"pageNumber":{"type":"integer","minimum":1,"default":1},"pageSize":{"type":"integer","minimum":1,"maximum":25,"default":10}},"required":["fromDate","toDate"]}"""),
        Tool("getCashDocuments",
            "Phiếu thu và phiếu chi, gồm trạng thái, loại chứng từ, đối tượng, số tiền và ca/quầy. Dùng cho câu hỏi về thu chi ngoài thanh toán hóa đơn.",
            """{"type":"object","properties":{"fromDate":{"type":"string","format":"date"},"toDate":{"type":"string","format":"date"},"counterId":{"type":"integer","minimum":1},"counterSearch":{"type":"string"},"cashDrawerSessionId":{"type":"integer","minimum":1},"direction":{"type":"string","enum":["RECEIVE","PAYMENT"]},"status":{"type":"string","enum":["ACTIVE","VOIDED","ALL"],"default":"ACTIVE"},"documentId":{"type":"integer","minimum":1},"documentCode":{"type":"string"},"documentTypeId":{"type":"integer","minimum":1},"documentTypeSearch":{"type":"string"},"partySearch":{"type":"string"},"minAmount":{"type":"number","minimum":0},"maxAmount":{"type":"number","minimum":0},"pageNumber":{"type":"integer","minimum":1,"default":1},"pageSize":{"type":"integer","minimum":1,"maximum":50,"default":25}},"required":["fromDate","toDate"]}"""),
        Tool("getShiftSessions",
            "Các ca thu ngân đã đóng và toàn bộ số liệu đối soát: tiền đầu/cuối ca, doanh thu, thu chi, số kỳ vọng và chênh lệch.",
            """{"type":"object","properties":{"fromDate":{"type":"string","format":"date"},"toDate":{"type":"string","format":"date"},"counterId":{"type":"integer","minimum":1},"counterSearch":{"type":"string"},"shiftId":{"type":"integer","minimum":1},"shiftSearch":{"type":"string"},"cashDrawerSessionId":{"type":"integer","minimum":1},"staffSearch":{"type":"string"},"pageNumber":{"type":"integer","minimum":1,"default":1},"pageSize":{"type":"integer","minimum":1,"maximum":25,"default":10}},"required":["fromDate","toDate"]}"""),
        Tool("getItemSalesDetails",
            "Chi tiết món của các phiếu đã chốt sổ, gồm mọi field của báo cáo bán hàng chi tiết ERP. Có thể tìm bằng mã phiếu hoặc định danh phiếu.",
            """{"type":"object","properties":{"fromDate":{"type":"string","format":"date"},"toDate":{"type":"string","format":"date"},"counterId":{"type":"integer","minimum":1},"counterSearch":{"type":"string"},"areaId":{"type":"integer","minimum":1},"areaSearch":{"type":"string"},"ticketId":{"type":"integer","minimum":1},"ticketCode":{"type":"string"},"pageNumber":{"type":"integer","minimum":1,"default":1},"pageSize":{"type":"integer","minimum":1,"maximum":5,"default":2}},"required":["fromDate","toDate"]}"""),
        Tool("getCategoryPerformance",
            "Hiệu quả bán hàng đã chốt sổ theo danh mục món, gồm số lượng, doanh thu và giảm giá.",
            """{"type":"object","properties":{"fromDate":{"type":"string","format":"date"},"toDate":{"type":"string","format":"date"},"counterId":{"type":"integer","minimum":1},"counterSearch":{"type":"string"},"areaId":{"type":"integer","minimum":1},"areaSearch":{"type":"string"},"categoryId":{"type":"integer","minimum":1},"categorySearch":{"type":"string"},"pageNumber":{"type":"integer","minimum":1,"default":1},"pageSize":{"type":"integer","minimum":1,"maximum":50,"default":25}},"required":["fromDate","toDate"]}"""),
        Tool("getItemPerformance",
            "Hiệu quả bán hàng đã chốt sổ theo từng món: mã, tên, đơn vị, số lượng, doanh thu, giảm giá và số hóa đơn.",
            """{"type":"object","properties":{"fromDate":{"type":"string","format":"date"},"toDate":{"type":"string","format":"date"},"counterId":{"type":"integer","minimum":1},"counterSearch":{"type":"string"},"areaId":{"type":"integer","minimum":1},"areaSearch":{"type":"string"},"categoryId":{"type":"integer","minimum":1},"categorySearch":{"type":"string"},"itemId":{"type":"integer","minimum":1},"itemCode":{"type":"string"},"itemSearch":{"type":"string"},"pageNumber":{"type":"integer","minimum":1,"default":1},"pageSize":{"type":"integer","minimum":1,"maximum":50,"default":25}},"required":["fromDate","toDate"]}"""),
        Tool("getTopSellers",
            "Xếp hạng món bán chạy theo doanh thu hoặc số lượng, giữ đầy đủ định danh và tỷ trọng từ báo cáo ERP.",
            """{"type":"object","properties":{"fromDate":{"type":"string","format":"date"},"toDate":{"type":"string","format":"date"},"counterId":{"type":"integer","minimum":1},"counterSearch":{"type":"string"},"areaId":{"type":"integer","minimum":1},"areaSearch":{"type":"string"},"topN":{"type":"integer","minimum":1,"maximum":50,"default":10},"by":{"type":"string","enum":["REVENUE","QUANTITY"],"default":"REVENUE"}},"required":["fromDate","toDate"]}"""),
        Tool("getTopOrderStaffByItem",
            "Top nhân viên tạo order cho từng món trên phiếu đã đóng; số lượng thuần đã trừ hoàn món và bỏ dòng hủy.",
            """{"type":"object","properties":{"fromDate":{"type":"string","format":"date"},"toDate":{"type":"string","format":"date"},"counterId":{"type":"integer","minimum":1},"counterSearch":{"type":"string"},"areaId":{"type":"integer","minimum":1},"areaSearch":{"type":"string"},"itemId":{"type":"integer","minimum":1},"itemCode":{"type":"string"},"itemSearch":{"type":"string"},"pageNumber":{"type":"integer","minimum":1,"default":1},"pageSize":{"type":"integer","minimum":1,"maximum":10,"default":5}},"required":["fromDate","toDate"]}"""),
        Tool("getIngredientConsumption",
            "Tiêu hao nguyên liệu thực tế toàn nhà hàng từ sổ kho, gồm lượng đã dùng, tồn hiện tại và tỷ lệ sử dụng.",
            """{"type":"object","properties":{"fromDate":{"type":"string","format":"date"},"toDate":{"type":"string","format":"date"},"itemId":{"type":"integer","minimum":1},"itemCode":{"type":"string"},"itemSearch":{"type":"string"},"pageNumber":{"type":"integer","minimum":1,"default":1},"pageSize":{"type":"integer","minimum":1,"maximum":50,"default":25}},"required":["fromDate","toDate"]}"""),
        Tool("getStockAlerts",
            "Snapshot cảnh báo tồn kho của báo cáo ERP: tồn hiện tại, ngưỡng, trạng thái cảnh báo và lần biến động cuối.",
            """{"type":"object","properties":{"itemId":{"type":"integer","minimum":1},"itemCode":{"type":"string"},"itemSearch":{"type":"string"},"stockStatus":{"type":"string","enum":["NEGATIVE","LOW","OK"]},"pageNumber":{"type":"integer","minimum":1,"default":1},"pageSize":{"type":"integer","minimum":1,"maximum":50,"default":25}}}"""),
        Tool("getStockLevel",
            "Snapshot tồn kho vận hành hiện tại: tồn khả dụng, tồn giữ chỗ, ngưỡng cảnh báo và thời điểm cập nhật.",
            """{"type":"object","properties":{"itemId":{"type":"integer","minimum":1},"itemCode":{"type":"string"},"itemSearch":{"type":"string"},"lowOnly":{"type":"boolean","default":false},"pageNumber":{"type":"integer","minimum":1,"default":1},"pageSize":{"type":"integer","minimum":1,"maximum":50,"default":25}}}"""),
    ];

    private static AzureChatCompletionClient.ChatTool Tool(
        string name,
        string description,
        string parametersJson) => new()
        {
            Function = new AzureChatCompletionClient.ChatFunctionDef
            {
                Name = name,
                Description = description,
                Parameters = JsonDocument.Parse(parametersJson).RootElement.Clone(),
            },
        };
}
