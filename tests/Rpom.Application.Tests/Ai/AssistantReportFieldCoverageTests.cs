using FluentAssertions;
using CategoryReport = Rpom.Application.Reports.CategoryReport.CategoryReport;
using DetailedRevenueReport = Rpom.Application.Reports.DetailedRevenueReport.DetailedRevenueReport;
using GetStockDashboard = Rpom.Application.Inventory.GetStockDashboard.GetStockDashboard;
using IngredientConsumption = Rpom.Application.Reports.IngredientConsumption.IngredientConsumption;
using ItemReport = Rpom.Application.Reports.ItemReport.ItemReport;
using ItemSalesDetail = Rpom.Application.Reports.ItemSalesDetail.ItemSalesDetail;
using ListCashDocuments = Rpom.Application.CashDocuments.ListCashDocuments.ListCashDocuments;
using RevenueReport = Rpom.Application.Reports.RevenueReport.RevenueReport;
using ShiftReport = Rpom.Application.Reports.ShiftReport.ShiftReport;
using StockAlertReport = Rpom.Application.Reports.StockAlertReport.StockAlertReport;
using TopOrderStaffByItemReport = Rpom.Application.Reports.TopOrderStaffByItemReport.TopOrderStaffByItemReport;
using TopSellerReport = Rpom.Application.Reports.TopSellerReport.TopSellerReport;

namespace Rpom.Application.Tests.Ai;

public sealed class AssistantReportFieldCoverageTests
{
    [Fact]
    public void AuthoritativeReportResponses_KeepEveryErpFieldCovered()
    {
        AssertProperties<RevenueReport.Response>(
            "TotalRevenue", "TotalSubtotal", "TotalDiscount", "TotalServiceCharge", "TotalVat",
            "TotalRoundingAdjustment", "AverageBill", "RevenuePerGuest", "RevenuePerHour",
            "BillCount", "TotalGuests", "TotalItemsSold", "AverageItemsPerBill", "AverageGuestsPerBill",
            "DiscountedBillCount", "DiscountRate", "AverageDiscountPerDiscountedBill",
            "TotalDiscountPercent", "CashAmount", "QrAmount", "CashRate", "QrRate", "TotalPaidAmount",
            "AveragePaymentCountPerBill", "PaidVsRevenueDelta", "AverageServiceDurationMinutes",
            "CancelledItemCount", "CancellationRate", "RefundAmount", "OpenTicketCount",
            "CancelledTicketCount", "PrevPeriodRevenue", "PrevPeriodChangePct",
            "SameDowLastWeekRevenue", "SameDowChangePct", "ThirtyDayAvgRevenue",
            "VsThirtyDayAvgPct", "TotalReceive", "TotalPayment", "Breakdown", "RevenueTrend");
        AssertProperties<RevenueReport.BreakdownRow>(
            "Label", "TotalRevenue", "TotalSubtotal", "TotalDiscount", "TotalServiceCharge",
            "TotalVat", "AverageBill", "BillCount", "TotalGuests", "CashAmount", "QrAmount",
            "TotalPaidAmount", "AverageServiceDurationMinutes");
        AssertProperties<RevenueReport.TrendPoint>("Label", "CurrentRevenue", "PreviousRevenue");

        AssertProperties<DetailedRevenueReport.Response>("Bills", "Summary", "PageNumber", "PageSize", "TotalCount");
        AssertProperties<DetailedRevenueReport.BillRow>(
            "RowNumber", "TicketId", "TicketCode", "ClosedAt", "TableCode", "AreaName",
            "CounterName", "ShiftName", "WaiterName", "ClosedByName", "GuestCount",
            "ItemCount", "Subtotal", "DiscountAmount", "ServiceChargeAmount", "VatAmount",
            "TotalAmount", "PaidAmount", "RefundAmount", "Status", "CancellationReason",
            "DurationMinutes", "PaymentMethods");
        AssertProperties<DetailedRevenueReport.SummaryRow>(
            "TotalBills", "TotalRevenue", "TotalDiscount", "TotalPaid", "AverageBill");

        AssertProperties<ItemSalesDetail.Response>("Bills", "Summary", "PageNumber", "PageSize", "TotalCount");
        AssertProperties<ItemSalesDetail.BillWithItems>(
            "RowNumber", "TicketId", "TicketCode", "ClosedAt", "TableCode", "AreaName",
            "WaiterName", "GuestCount", "Subtotal", "DiscountAmount", "ServiceChargeAmount",
            "TotalAmount", "PaidAmount", "Status", "Items");
        AssertProperties<ItemSalesDetail.BillItemRow>(
            "RowNumber", "ItemCode", "ItemName", "UomCode", "Quantity", "UnitPrice",
            "ChoicePricePerUnit", "VatPercent", "LineSubtotal", "DiscountAmount", "TotalAmount", "Modifiers");
        AssertProperties<ItemSalesDetail.SummaryRow>(
            "TotalBills", "TotalItems", "TotalQuantity", "TotalRevenue", "TotalDiscount", "TotalPaid");

        AssertProperties<CategoryReport.Response>(
            "CategoryId", "CategoryName", "ParentCategoryName", "TotalQuantity", "TotalRevenue", "TotalDiscount");
        AssertProperties<ItemReport.Response>(
            "ItemId", "ItemCode", "ItemName", "UomCode", "TotalQuantity", "TotalRevenue", "TotalDiscount", "BillCount");
        AssertProperties<TopSellerReport.Response>(
            "Rank", "ItemId", "ItemCode", "ItemName", "TotalQuantity", "TotalRevenue", "PercentageOfTotal");
        AssertProperties<ShiftReport.Response>(
            "CashDrawerSessionId", "CounterId", "CounterName", "ShiftId", "ShiftName",
            "OpenedByStaffName", "ClosedByStaffName", "OpenedAt", "ClosedAt", "OpeningCash",
            "ExpectedClosingCash", "ActualClosingCash", "Variance", "TotalBills", "TotalRevenue",
            "CashRevenue", "QrRevenue", "TotalReceive", "TotalPayment");
        AssertProperties<IngredientConsumption.Response>(
            "IngredientItemId", "IngredientCode", "IngredientName", "BaseUomCode",
            "TotalConsumedQty", "CurrentStock", "PercentUsed");
        AssertProperties<StockAlertReport.Response>(
            "ItemId", "ItemCode", "ItemName", "BaseUomCode", "BaseUomName", "CurrentQty",
            "LowStockThreshold", "Status", "LastMovementAt");
        AssertProperties<TopOrderStaffByItemReport.Response>(
            "ItemId", "ItemCode", "ItemName", "UomCode", "TotalQuantity", "TopStaff");
        AssertProperties<TopOrderStaffByItemReport.StaffRank>(
            "Rank", "StaffAccountId", "StaffName", "Quantity", "PercentageOfItemQuantity");
        AssertProperties<GetStockDashboard.StockItem>(
            "ItemId", "ItemCode", "ItemName", "BaseUomCode", "BaseUomName", "CurrentQty",
            "ReservedQty", "LowStockThreshold", "LastMovementAt", "UpdatedAt");
        AssertProperties<ListCashDocuments.Response>(
            "DocumentId", "Code", "Direction", "DocumentTypeId", "DocumentTypeName", "Amount",
            "PartyName", "Description", "CashDrawerSessionId", "CounterId", "Status", "CreatedAt");
    }

    private static void AssertProperties<T>(params string[] expected)
    {
        typeof(T).GetProperties().Select(property => property.Name)
            .Should().BeEquivalentTo(expected, options => options.WithoutStrictOrdering());
    }
}
