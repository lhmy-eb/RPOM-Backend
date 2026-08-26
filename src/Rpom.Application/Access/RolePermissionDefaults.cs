namespace Rpom.Application.Access;

/// <summary>
///     Default permission-code template per role. NOT a runtime gate — a convenience
///     applied to bootstrap/demo accounts and by the "Apply role default" action.
///     Unknown roles get an empty default.
/// </summary>
public static class RolePermissionDefaults
{
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> ByRole =
        new Dictionary<string, IReadOnlyList<string>>
        {
            [Roles.Owner] = Permissions.All,
            [Roles.AdminVendor] = Permissions.All,
            [Roles.Manager] = new[]
            {
                Permissions.StaffLogin,
                Permissions.InventoryView, Permissions.InventoryManage,
                Permissions.ReportRevenue, Permissions.ReportShift, Permissions.ReportItemConsumption,
                Permissions.ReportExportExcel,
                Permissions.ScheduleTemplateManage, Permissions.ScheduleManage,
                Permissions.ScheduleView, Permissions.ScheduleViewOwn,
                Permissions.SwapRequest, Permissions.SwapApprove
            },
            [Roles.Cashier] = new[]
            {
                Permissions.StaffLogin,
                Permissions.CashierFloorPlan, Permissions.CashierViewTicket, Permissions.CashierViewMenu,
                Permissions.TicketOpen, Permissions.TicketViewDetail, Permissions.TicketTransfer,
                Permissions.TicketMerge, Permissions.TicketSplit, Permissions.TicketCancel,
                Permissions.TicketList, Permissions.TicketAuditLog,
                Permissions.OrderAddItems, Permissions.OrderSendKitchen, Permissions.OrderItemRush,
                Permissions.OrderItemCancelPending, Permissions.OrderItemRefundLine,
                Permissions.OrderItemMarkDone,
                Permissions.TicketDiscountPolicy, Permissions.TicketApplyDiscount,
                Permissions.TicketClose,
                Permissions.CashDrawerOpen, Permissions.CashDrawerClose,
                Permissions.CashDrawerViewSummary,
                Permissions.PaymentCash, Permissions.PaymentQr, Permissions.PaymentCancelPending,
                Permissions.PaymentDeleteRecord,
                Permissions.CashDocumentCreateReceive, Permissions.CashDocumentCreatePayment,
                Permissions.CashDocumentVoid, Permissions.CashDocumentView,
                Permissions.ReservationView, Permissions.ReservationCreate,
                Permissions.ReservationSeat, Permissions.ReservationCancel, Permissions.ReservationUpdate,
                Permissions.PrintTrigger, Permissions.PrintConfigManage,
                Permissions.EInvoiceIssue,
                Permissions.EInvoiceView, Permissions.EInvoiceUpdateBuyer,
                Permissions.EInvoicePublish, Permissions.EInvoiceCancel,
                Permissions.NotificationView,
                Permissions.ScheduleViewOwn, Permissions.SwapRequest
            },
            [Roles.OrderStaff] = new[]
            {
                Permissions.StaffLogin,
                Permissions.CashierFloorPlan, Permissions.CashierViewTicket, Permissions.CashierViewMenu,
                Permissions.TicketOpen, Permissions.TicketViewDetail, Permissions.TicketTransfer,
                Permissions.TicketMerge, Permissions.TicketSplit, Permissions.TicketCancel,
                Permissions.TicketList, Permissions.TicketAuditLog,
                Permissions.OrderAddItems, Permissions.OrderSendKitchen, Permissions.OrderItemRush,
                Permissions.OrderItemCancelPending, Permissions.OrderItemRefundLine,
                Permissions.OrderItemMarkDone,
                Permissions.ReservationView, Permissions.ReservationCreate,
                Permissions.ReservationSeat, Permissions.ReservationCancel, Permissions.ReservationUpdate,
                Permissions.NotificationView,
                Permissions.ScheduleViewOwn, Permissions.SwapRequest
            },
            [Roles.KitchenStaff] = new[]
            {
                Permissions.StaffLogin,
                Permissions.KdsView, Permissions.OrderItemStartCooking, Permissions.OrderItemMarkReady,
                Permissions.OrderItemProcessReturn, Permissions.ItemToggleAvailability,
                Permissions.PrintConfigManage,
                Permissions.AiLockSuggestionView, Permissions.AiLockSuggestionReview,
                Permissions.NotificationView,
                Permissions.ScheduleViewOwn, Permissions.SwapRequest
            }
        };

    /// <summary>Default permission codes for a role, or empty if the role has no template.</summary>
    public static IReadOnlyList<string> ForRole(string roleCode) =>
        ByRole.TryGetValue(roleCode, out IReadOnlyList<string>? perms)
            ? perms
            : Array.Empty<string>();
}
