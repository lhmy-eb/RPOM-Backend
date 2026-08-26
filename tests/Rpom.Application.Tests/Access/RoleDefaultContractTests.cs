using FluentAssertions;
using Rpom.Application.Access;

namespace Rpom.Application.Tests.Access;

public sealed class RoleDefaultContractTests
{
    [Fact]
    public void ManagerPermissions_AreExactlyInventoryReportsAndSchedule()
    {
        string[] expected =
        [
            Permissions.StaffLogin,
            Permissions.InventoryView,
            Permissions.InventoryManage,
            Permissions.ReportRevenue,
            Permissions.ReportShift,
            Permissions.ReportItemConsumption,
            Permissions.ReportExportExcel,
            Permissions.ScheduleTemplateManage,
            Permissions.ScheduleManage,
            Permissions.ScheduleView,
            Permissions.ScheduleViewOwn,
            Permissions.SwapRequest,
            Permissions.SwapApprove
        ];

        RolePermissionDefaults.ForRole(Roles.Manager).Should().BeEquivalentTo(expected);
        RolePermissionDefaults.ForRole(Roles.Manager).Should().NotContain(
        [
            Permissions.MasterDataView,
            Permissions.MasterDataManage,
            Permissions.StaffAccountManage
        ]);
    }

    [Fact]
    public void ManagerPages_AreExactlyTheFourApprovedErpPages()
    {
        RolePageDefaults.ForRole(Roles.Manager).Should().BeEquivalentTo(
        [
            Pages.NextErpStock,
            Pages.NextErpStockMovement,
            Pages.NextErpReports,
            Pages.NextErpSchedule
        ]);
    }

    [Theory]
    [InlineData(Roles.Owner)]
    [InlineData(Roles.AdminVendor)]
    public void FullAccessRoles_ReceiveEveryDeclaredPermissionAndPage(string role)
    {
        RolePermissionDefaults.ForRole(role).Should().BeEquivalentTo(Permissions.All);
        RolePageDefaults.ForRole(role).Should().BeEquivalentTo(Pages.All);
    }

    [Fact]
    public void CashierPermissions_AreExactlyTheApprovedCashierTemplate()
    {
        string[] expected =
        [
            Permissions.StaffLogin,
            Permissions.CashierFloorPlan,
            Permissions.CashierViewTicket,
            Permissions.CashierViewMenu,
            Permissions.TicketOpen,
            Permissions.TicketViewDetail,
            Permissions.TicketTransfer,
            Permissions.TicketMerge,
            Permissions.TicketSplit,
            Permissions.TicketCancel,
            Permissions.TicketList,
            Permissions.TicketAuditLog,
            Permissions.OrderAddItems,
            Permissions.OrderSendKitchen,
            Permissions.OrderItemRush,
            Permissions.OrderItemCancelPending,
            Permissions.OrderItemRefundLine,
            Permissions.OrderItemMarkDone,
            Permissions.TicketDiscountPolicy,
            Permissions.TicketApplyDiscount,
            Permissions.TicketClose,
            Permissions.CashDrawerOpen,
            Permissions.CashDrawerClose,
            Permissions.CashDrawerViewSummary,
            Permissions.PaymentCash,
            Permissions.PaymentQr,
            Permissions.PaymentCancelPending,
            Permissions.PaymentDeleteRecord,
            Permissions.CashDocumentCreateReceive,
            Permissions.CashDocumentCreatePayment,
            Permissions.CashDocumentVoid,
            Permissions.CashDocumentView,
            Permissions.ReservationView,
            Permissions.ReservationCreate,
            Permissions.ReservationSeat,
            Permissions.ReservationCancel,
            Permissions.ReservationUpdate,
            Permissions.PrintTrigger,
            Permissions.PrintConfigManage,
            Permissions.EInvoiceIssue,
            Permissions.EInvoiceView,
            Permissions.EInvoiceUpdateBuyer,
            Permissions.EInvoicePublish,
            Permissions.EInvoiceCancel,
            Permissions.NotificationView,
            Permissions.ScheduleViewOwn,
            Permissions.SwapRequest
        ];

        RolePermissionDefaults.ForRole(Roles.Cashier).Should().BeEquivalentTo(expected);
        RolePermissionDefaults.ForRole(Roles.Cashier).Should().NotContain(Permissions.MasterDataManage);
        RolePageDefaults.ForRole(Roles.Cashier).Should().BeEquivalentTo(
        [
            Pages.CashierFloorPlan,
            Pages.CashierTickets,
            Pages.CashierMenu,
            Pages.CashierPayment,
            Pages.CashierCashDrawer
        ]);
    }

    [Fact]
    public void OrderStaffPermissions_AreExactlyTheApprovedOrderTemplate()
    {
        string[] expected =
        [
            Permissions.StaffLogin,
            Permissions.CashierFloorPlan,
            Permissions.CashierViewTicket,
            Permissions.CashierViewMenu,
            Permissions.TicketOpen,
            Permissions.TicketViewDetail,
            Permissions.TicketTransfer,
            Permissions.TicketMerge,
            Permissions.TicketSplit,
            Permissions.TicketCancel,
            Permissions.TicketList,
            Permissions.TicketAuditLog,
            Permissions.OrderAddItems,
            Permissions.OrderSendKitchen,
            Permissions.OrderItemRush,
            Permissions.OrderItemCancelPending,
            Permissions.OrderItemRefundLine,
            Permissions.OrderItemMarkDone,
            Permissions.ReservationView,
            Permissions.ReservationCreate,
            Permissions.ReservationSeat,
            Permissions.ReservationCancel,
            Permissions.ReservationUpdate,
            Permissions.NotificationView,
            Permissions.ScheduleViewOwn,
            Permissions.SwapRequest
        ];

        RolePermissionDefaults.ForRole(Roles.OrderStaff).Should().BeEquivalentTo(expected);
        RolePermissionDefaults.ForRole(Roles.OrderStaff).Should().NotContain(Permissions.PaymentCash);
        RolePageDefaults.ForRole(Roles.OrderStaff).Should().BeEquivalentTo(
        [
            Pages.OrderFloorPlan,
            Pages.OrderTickets,
            Pages.OrderMenu
        ]);
    }

    [Fact]
    public void KitchenStaffPermissions_AreExactlyTheApprovedKitchenTemplate()
    {
        string[] expected =
        [
            Permissions.StaffLogin,
            Permissions.KdsView,
            Permissions.OrderItemStartCooking,
            Permissions.OrderItemMarkReady,
            Permissions.OrderItemProcessReturn,
            Permissions.ItemToggleAvailability,
            Permissions.PrintConfigManage,
            Permissions.AiLockSuggestionView,
            Permissions.AiLockSuggestionReview,
            Permissions.NotificationView,
            Permissions.ScheduleViewOwn,
            Permissions.SwapRequest
        ];

        RolePermissionDefaults.ForRole(Roles.KitchenStaff).Should().BeEquivalentTo(expected);
        RolePermissionDefaults.ForRole(Roles.KitchenStaff).Should().NotContain(Permissions.OrderItemMarkDone);
        RolePageDefaults.ForRole(Roles.KitchenStaff).Should().BeEquivalentTo(
        [
            Pages.KitchenKds,
            Pages.KitchenStations,
            Pages.KitchenIngredients
        ]);
    }

    [Fact]
    public void UnknownRole_HasNoDefaultAccess()
    {
        RolePermissionDefaults.ForRole("UNKNOWN").Should().BeEmpty();
        RolePageDefaults.ForRole("UNKNOWN").Should().BeEmpty();
    }
}
