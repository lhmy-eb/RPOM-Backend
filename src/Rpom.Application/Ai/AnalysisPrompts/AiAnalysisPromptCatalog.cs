namespace Rpom.Application.Ai.AnalysisPrompts;

public static class AiAnalysisPromptCatalog
{
    public const string GlobalScope = "GLOBAL";
    public const string ReportScope = "REPORT";

    public sealed record ReportType(string Code, string Label);

    public static readonly IReadOnlyList<ReportType> ReportTypes =
    [
        new("REVENUE_SUMMARY", "Báo cáo doanh thu tổng thể"),
        new("REVENUE", "Doanh thu"),
        new("TICKET_LIST", "Danh sách phiếu"),
        new("ITEM_SALES", "Bán hàng"),
        new("CATEGORY", "Danh mục"),
        new("ITEM", "Món hàng"),
        new("TOP_ORDER_STAFF_BY_ITEM", "Top nhân viên theo món"),
        new("TOP_SELLERS", "Top bán chạy"),
        new("SHIFT", "Ca làm việc"),
        new("INGREDIENT", "Nguyên liệu"),
        new("STOCK_ALERT", "Tồn kho"),
    ];

    public static bool IsValidScope(string scope) =>
        scope is GlobalScope or ReportScope;

    public static bool IsValidReportType(string? reportType) =>
        reportType is not null && ReportTypes.Any(x => x.Code == reportType);

    public static string ScopeKey(string scope, string? reportType) => scope switch
    {
        GlobalScope when reportType is null => GlobalScope,
        ReportScope when IsValidReportType(reportType) => $"{ReportScope}:{reportType}",
        _ => throw new ArgumentException("Invalid AI analysis prompt scope.", nameof(scope)),
    };
}
