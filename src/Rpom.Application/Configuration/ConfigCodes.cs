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

    // ============ Kitchen ============
    public const string KitchenLateThresholdMinutes = "kitchen.late_threshold_minutes";

    // ============ Customer display + QR ============
    public const string CustomerDisplayIdleMediaUrl = "customer_display.idle_media_url";
    public const string PaymentQrTtlSeconds = "payment.qr_ttl_seconds";
    public const string CustomerDisplayPaidSplashSeconds = "customer_display.paid_splash_seconds";
    public const string DeviceOnlineThresholdSeconds = "device.online_threshold_seconds";

    // ============ Printing ============
    public const string KdsPrintCopiesDefault = "printer.copies_default";

    // ============ Table operation lock ============
    public const string TableLockTtlSeconds = "table.lock_ttl_seconds";

    // ============ Pagination ============
    public const string PaginationMaxPageSize = "pagination.max_page_size";

    // ============ Transfer table ============
    public const string TransferUseTargetAreaServiceCharge = "transfer.use_target_area_service_charge";

    // ============ Staff Scheduling ============
    public const string ScheduleMaxShiftsPerDay = "schedule.max_shifts_per_day";
    public const string ScheduleMaxHoursPerWeek = "schedule.max_hours_per_week";
    public const string ScheduleMaxConsecutiveWorkDays = "schedule.max_consecutive_work_days";
    public const string ScheduleMinRestHoursBetweenShifts = "schedule.min_rest_hours_between_shifts";
    public const string ScheduleAutoGenerateTemplateId = "schedule.auto_generate_template_id";
    public const string SchedulePublishedEditLeadTimeHours = "schedule.published_edit_lead_time_hours";
}
