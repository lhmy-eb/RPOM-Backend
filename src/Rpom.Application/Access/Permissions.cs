namespace Rpom.Application.Access;

/// <summary>
///     Permission catalog — source of truth for permission codes.
///     <para>
///         Convention: <c>{aggregate}:{action}</c> colon-namespaced (e.g. <c>ticket:open</c>).
///         Strings used as policy names in <c>.RequireAuthorization("...")</c> AND
///         as <c>Permission.Code</c> column values seeded into DB by AccessSeeder.
///     </para>
///     <para>
///         To add a new permission: add a const here, then add a row in AccessSeeder
///         with the matching PermissionGroup. No DB migration needed.
///     </para>
/// </summary>
public static class Permissions
{
    // ============ Common ============
    public const string StaffLogin = "staff:login";

    // ============ Master Data (Owner/Manager via NextERP) ============
    public const string MasterDataView = "master_data:view";
    public const string MasterDataManage = "master_data:manage";

    // ============ Inventory — Manager/Owner ==========
    public const string InventoryView = "inventory:view";
    public const string InventoryManage = "inventory:manage";

    // ============ POS — Order Staff + Cashier ============
    public const string TicketOpen = "ticket:open";
    public const string TicketViewDetail = "ticket:view_detail";
    public const string TicketTransfer = "ticket:transfer";
    public const string TicketMerge = "ticket:merge";
    public const string TicketSplit = "ticket:split";
    public const string TicketCancel = "ticket:cancel";
    public const string OrderAddItems = "order:add_items";
    public const string OrderSendKitchen = "order:send_kitchen";
    public const string OrderItemCancelPending = "order_item:cancel_pending";
    public const string OrderItemRefundLine = "order_item:refund_line";
    public const string OrderItemRush = "order_item:rush";
    public const string ReservationView = "reservation:view";
    public const string ReservationCreate = "reservation:create";
    public const string ReservationSeat = "reservation:seat";
    public const string ReservationCancel = "reservation:cancel";
    public const string ReservationUpdate = "reservation:update";
    public const string NotificationView = "notification:view";

    // ============ POS — Ticket Management ============
    public const string TicketList = "ticket:list";
    public const string TicketAuditLog = "ticket:audit_log";

    // ============ KDS — Kitchen Staff ============
    public const string KdsView = "kds:view";
    public const string OrderItemStartCooking = "order_item:start_cooking";
    public const string OrderItemMarkReady = "order_item:mark_ready";
    public const string OrderItemMarkDone = "order_item:mark_done";
    public const string OrderItemProcessReturn = "order_item:process_return";
    public const string ItemToggleAvailability = "item:toggle_availability";

    // ============ Cashier — payment + cash drawer ============
    /// <summary>Open a cash drawer at a counter (count opening cash).</summary>
    public const string CashDrawerOpen = "cash_drawer:open";

    /// <summary>
    ///     Close a cash drawer (count closing cash). Can be issued to a different
    ///     staff than the opener — e.g. Manager force-closing on cashier behalf.
    /// </summary>
    public const string CashDrawerClose = "cash_drawer:close";

    public const string CashDrawerViewSummary = "cash_drawer:view_summary";

    public const string PaymentCash = "payment:cash";
    public const string PaymentQr = "payment:qr";
    public const string PaymentCancelPending = "payment:cancel_pending";
    public const string PaymentDeleteRecord = "payment:delete_record";

    // Cash vouchers (phiếu thu / phiếu chi)
    public const string CashDocumentCreateReceive = "cash_document:create_receive";
    public const string CashDocumentCreatePayment = "cash_document:create_payment";
    public const string CashDocumentVoid = "cash_document:void";
    public const string CashDocumentView = "cash_document:view";
    public const string TicketDiscountPolicy = "ticket:viewdiscount_policy";
    public const string TicketApplyDiscount = "ticket:apply_discount";
    public const string TicketClose = "ticket:close";
    public const string EInvoiceIssue = "e_invoice:issue";

    // Cashier read APIs — load floor plan, tickets, and menu for NextCashier.
    public const string CashierFloorPlan = "floor_plan:view_cashier";
    public const string CashierViewTicket = "ticket:view_cashier";
    public const string CashierViewMenu = "menu:view_cashier";

    // ============ Printing ============
    /// <summary>Cashier triggers a print (tạm tính / kết thúc) + manages print config.</summary>
    public const string PrintTrigger = "print:trigger";
    public const string PrintConfigManage = "print:config_manage";

    /// <summary>Print Service service-account scope (poll jobs, post status, sync, register).</summary>
    public const string PrintServiceAccess = "print:service_access";

    // ============ Reporting — Manager/Owner ============
    public const string ReportRevenue = "report:revenue";
    public const string ReportShift = "report:shift";
    public const string ReportItemConsumption = "report:item_consumption";
    public const string ReportExportExcel = "report:export_excel";

    // ============ AI Operations Assistant ============
    public const string AiAsk = "ai:ask";
    public const string AiViewNotifications = "ai:view_notifications";
    public const string AiKnowledgeManage = "ai:knowledge_manage";
    public const string AiMonitor = "ai:monitor";

    // ============ AI Lock Suggestion — Kitchen Staff / Manager / Owner ============
    public const string AiLockSuggestionView = "ai_lock_suggestion:view";
    public const string AiLockSuggestionReview = "ai_lock_suggestion:review";
    public const string AiLockSuggestionManage = "ai_lock_suggestion:manage";

    // ============ Access Control — Owner ============
    public const string StaffAccountManage = "staff_account:manage";
    public const string RoleManage = "role:manage";
    public const string PermissionAssign = "permission:assign";
    public const string PageAccessAssign = "page_access:assign";

    // ============ Configuration — Owner/Manager ============
    public const string ConfigView = "config:view";
    public const string ConfigManage = "config:manage";

    /// <summary>Owner edits per-field rounding precision (RoundingConfig).</summary>
    public const string UpdateRoundingConfig = "rounding_config:update";

    // ============ E-Invoice (Cashier) ============
    public const string EInvoiceView = "einvoice:view";
    public const string EInvoiceUpdateBuyer = "einvoice:update_buyer";
    public const string EInvoicePublish = "einvoice:publish";
    public const string EInvoiceCancel = "einvoice:cancel";

    // ============ Staff Scheduling — Manager + Staff ============
    public const string ScheduleTemplateManage = "schedule:template_manage";
    public const string ScheduleManage = "schedule:manage";
    public const string ScheduleView = "schedule:view";
    public const string ScheduleViewOwn = "schedule:view_own";
    public const string SwapRequest = "swap:request";
    public const string SwapApprove = "swap:approve";

    /// <summary>Every declared permission code, used by full-access bootstrap roles.</summary>
    public static readonly IReadOnlyList<string> All = typeof(Permissions)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(field => field.IsLiteral && !field.IsInitOnly && field.FieldType == typeof(string))
        .Select(field => (string)field.GetRawConstantValue()!)
        .Distinct(StringComparer.Ordinal)
        .ToArray();
}
