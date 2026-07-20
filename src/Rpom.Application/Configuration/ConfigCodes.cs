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

    // ============ Kitchen ============
    public const string KitchenLateThresholdMinutes = "kitchen.late_threshold_minutes";

    // ---- Kitchen ATC cook-suggestion ----
    public const string KitchenAtcEnabled = "kitchen.atc.enabled";
    public const string KitchenAtcK = "kitchen.atc.k";
    public const string KitchenAtcTopN = "kitchen.atc.top_n";
    public const string KitchenAtcDefaultPrepMinutes = "kitchen.atc.default_prep_minutes";
    public const string KitchenAtcEstimatorMinSamples = "kitchen.atc.estimator.min_samples";
    public const string KitchenAtcEstimatorWindowDays = "kitchen.atc.estimator.window_days";
    public const string KitchenAtcEstimatorOutlierCapMinutes = "kitchen.atc.estimator.outlier_cap_minutes";
    public const string KitchenAtcEstimatorRefreshMinutes = "kitchen.atc.estimator.refresh_minutes";
    public const string KitchenAtcNearDueMinutes = "kitchen.atc.near_due_minutes";
    public const string KitchenAtcQuickMinutes = "kitchen.atc.quick_minutes";

    // ============ Customer display + QR ============
    public const string CustomerDisplayIdleMediaUrl = "customer_display.idle_media_url";
    public const string PaymentQrTtlSeconds = "payment.qr_ttl_seconds";
    public const string CustomerDisplayPaidSplashSeconds = "customer_display.paid_splash_seconds";
    public const string DeviceOnlineThresholdSeconds = "device.online_threshold_seconds";

    // ============ Printing ============
    public const string KdsPrintCopiesDefault = "printer.copies_default";

    /// <summary>BOOL — true: auto-create KET_THUC print job + close ticket once fully paid; false: cashier must click "In kết thúc".</summary>
    public const string PrintAutoCloseAfterPayment = "print.auto_close_after_payment";

    // ============ Table operation lock ============
    public const string TableLockTtlSeconds = "table.lock_ttl_seconds";

    // ============ Pagination ============
    public const string PaginationMaxPageSize = "pagination.max_page_size";

    // ============ Transfer table ============
    public const string TransferUseTargetAreaServiceCharge = "transfer.use_target_area_service_charge";

    // ============ E-Invoice (MInvoice) ============
    public const string EInvoiceEnabled = "einvoice.enabled";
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
}
