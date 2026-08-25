namespace Rpom.Application.Configuration;

/// <summary>
///     Catalog of all known config codes. Adding a new config:
///     (1) add const here, (2) add seed default in ConfigValueSeeder.
///     Codes use dot-namespace convention <c>{aggregate}.{key}</c>.
/// </summary>
public static class ConfigCodes
{
    // ============ Restaurant profile ============
    public const string RestaurantName = "restaurant.name";
    public const string RestaurantAddress = "restaurant.address";
    public const string RestaurantTaxCode = "restaurant.tax_code";
    public const string RestaurantPhone = "restaurant.phone";
    public const string VatDefaultPercent = "restaurant.vat_default_percent";
    public const string ServiceChargeDefaultPercent = "restaurant.service_charge_default_percent";

    // ============ Reservation hold window ============
    public const string ReservationPreBufferMinutes = "reservation.pre_buffer_minutes";
    public const string ReservationGracePeriodMinutes = "reservation.grace_period_minutes";

    /// <summary>Đặt bàn phải đặt trước tối thiểu bao nhiêu phút so với hiện tại. 0 = tắt (cho phép cả quá khứ).</summary>
    public const string ReservationMinAdvanceMinutes = "reservation.min_advance_minutes";
    public const string ReservationTimeSlotGapMinutes = "reservation.time_slot_gap_minutes";

    // ============ Kitchen ============
    public const string KitchenLateThresholdMinutes = "kitchen.late_threshold_minutes";
    public const string KitchenAutoUnlockAllOnNewDay = "kitchen.auto_unlock_all_on_new_day";

    // ---- Kitchen ATC cook-suggestion ----
    public const string KitchenAtcEnabled = "kitchen.atc.enabled";
    public const string KitchenAtcK = "kitchen.atc.k";
    public const string KitchenAtcTopN = "kitchen.atc.top_n";
    public const string KitchenAtcEstimatorMinSamples = "kitchen.atc.estimator.min_samples";
    public const string KitchenAtcEstimatorWindowDays = "kitchen.atc.estimator.window_days";
    public const string KitchenAtcEstimatorOutlierCapMinutes = "kitchen.atc.estimator.outlier_cap_minutes";
    public const string KitchenAtcEstimatorRefreshMinutes = "kitchen.atc.estimator.refresh_minutes";
    public const string KitchenAtcNearDueMinutes = "kitchen.atc.near_due_minutes";
    public const string KitchenAtcQuickMinutes = "kitchen.atc.quick_minutes";
    // VIP-area priority: adds a multiplicative weight α to the ATC efficiency term for dishes whose
    // serving area is flagged VIP (Area.IsVip) — w = 1 + α. Keeps urgency (slack) untouched →
    // "prioritised", not "always wins". α is runtime-config (which areas = the Area.IsVip toggle).
    public const string KitchenAtcVipAreaWeightBonus = "kitchen.atc.vip_area_weight_bonus";

    // ============ Customer display + QR ============
    public const string CustomerDisplayIdleMediaUrl = "customer_display.idle_media_url";
    public const string PaymentQrTtlSeconds = "payment.qr_ttl_seconds";
    public const string CustomerDisplayPaidSplashSeconds = "customer_display.paid_splash_seconds";

    // ============ Printing ============
    public const string KdsPrintCopiesDefault = "printer.copies_default";

    /// <summary>BOOL — true (default): CloseTicket also enqueues the KET_THUC print job; false: cashier must trigger the print separately.</summary>
    public const string PrintAutoPrintOnClose = "print.auto_print_on_close";

    /// <summary>
    ///     BOOL — false (default). Read by the POS via GET /api/cashier/pos-settings: when a ticket
    ///     becomes fully paid the FE closes it automatically instead of waiting for "Kết thúc".
    ///     Nothing on the server acts on this; closing stays an explicit call.
    /// </summary>
    public const string PosAutoCloseOnFullPayment = "pos.auto_close_on_full_payment";

    // ============ Table operation lock ============
    public const string TableLockTtlSeconds = "table.lock_ttl_seconds";

    // ============ Ticket/table operating mode ============
    public const string TicketAllowMultipleOpenTicketsPerTable = "ticket.allow_multiple_open_tickets_per_table";

    // ============ Pagination ============
    public const string PaginationMaxPageSize = "pagination.max_page_size";

    // ============ Transfer table ============
    public const string TransferUseTargetAreaServiceCharge = "transfer.use_target_area_service_charge";

    // ============ E-Invoice (MInvoice) ============

    /// <summary>BOOL — false (default). Bật hoá đơn điện tử: CloseTicket tạo sẵn yêu cầu HĐĐT
    /// cho mỗi bill đóng. Tắt vẫn xuất tay được từng phiếu — xem
    /// <see cref="EInvoiceAutoPublishEnabled"/> cho phần tự phát hành.</summary>
    public const string EInvoiceEnabled = "einvoice.enabled";

    /// <summary>BOOL — false (default). Bật worker tự phát hành các yêu cầu HĐĐT đang chờ.
    /// Độc lập hoàn toàn với <see cref="EInvoiceEnabled"/>: tắt cái này thì yêu cầu vẫn được
    /// tạo nhưng nằm im cho tới khi thu ngân bấm phát hành.</summary>
    public const string EInvoiceAutoPublishEnabled = "einvoice.auto_publish_enabled";
    public const string EInvoiceMInvoiceBaseUrl = "einvoice.minvoice_base_url";
    public const string EInvoiceUsername = "einvoice.username";
    public const string EInvoicePassword = "einvoice.password";
    public const string EInvoiceMaDvcs = "einvoice.ma_dvcs";
    public const string EInvoiceSeries = "einvoice.invoice_series";
    public const string EInvoicePaymentMethodName = "einvoice.payment_method_name";
    public const string EInvoicePublishDelayMinutes = "einvoice.publish_delay_minutes";
    public const string EInvoiceMaxRetry = "einvoice.max_retry";
    public const string EInvoicePollIntervalSeconds = "einvoice.poll_interval_seconds";
    public const string EInvoiceTaxLookupQuickMasterUrl = "einvoice.taxlookup_quickmaster_url";
    public const string EInvoiceTaxLookupApiKey = "einvoice.taxlookup_api_key";

    // ============ Staff Scheduling ============
    public const string ScheduleMaxShiftsPerDay = "schedule.max_shifts_per_day";
    public const string ScheduleMaxHoursPerWeek = "schedule.max_hours_per_week";
    public const string ScheduleMaxConsecutiveWorkDays = "schedule.max_consecutive_work_days";
    public const string ScheduleMinRestHoursBetweenShifts = "schedule.min_rest_hours_between_shifts";
    public const string ScheduleAutoGenerateTemplateId = "schedule.auto_generate_template_id";
    public const string ScheduleAutoGenerateRunAt = "schedule.auto_generate_run_at";
    public const string ScheduleAutoPublishDeadline = "schedule.auto_publish_deadline";
    public const string SchedulePublishedEditLeadTimeHours = "schedule.published_edit_lead_time_hours";
    public const string ScheduleSwapRequestLeadTimeHours = "schedule.swap_request_lead_time_hours";
    public const string ScheduleSwapEscalationLeadTimeHours = "schedule.swap_escalation_lead_time_hours";

    // ============ Email (SMTP) ============
    public const string EmailEnabled = "email.enabled";
    public const string EmailSmtpHost = "email.smtp_host";
    public const string EmailSmtpPort = "email.smtp_port";
    public const string EmailSmtpUsername = "email.smtp_username";
    public const string EmailSmtpPassword = "email.smtp_password";
    public const string EmailEnableSsl = "email.enable_ssl";
    public const string EmailFromAddress = "email.from_address";
    public const string EmailFromName = "email.from_name";

    // ----- AI lock suggestion -----
    public const string AiLockSuggestionEnabled = "ai_lock_suggestion.enabled";
    public const string AiLockSuggestionIntervalMinutes = "ai_lock_suggestion.check_interval_minutes";
    public const string AiLockSuggestionMinGainAmount = "ai_lock_suggestion.min_gain_amount";
    public const string AiLockSuggestionSupersedePercent = "ai_lock_suggestion.supersede_change_percent";
    public const string AiLockSuggestionSafetyRatio = "ai_lock_suggestion.safety_ratio";
    public const string AiLockSuggestionLastRunAt = "ai_lock_suggestion.last_run_at";

    // ----- Azure OpenAI (lock-suggestion advisor) -----
    public const string AzureOpenAiEndpoint = "azure_openai.endpoint";
    public const string AzureOpenAiApiKey = "azure_openai.api_key";
    public const string AzureOpenAiDeployment = "azure_openai.deployment";
    public const string AzureOpenAiEmbeddingDeployment = "azure_openai.embedding_deployment";
}
