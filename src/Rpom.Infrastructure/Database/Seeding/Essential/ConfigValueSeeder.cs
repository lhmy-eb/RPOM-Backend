using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Configuration;
using Rpom.Domain.Configuration;

namespace Rpom.Infrastructure.Database.Seeding.Essential;

/// <summary>
///     Idempotent seeder for ConfigValue defaults. Inserts rows missing from DB;
///     never overwrites rows Owner has edited.
/// </summary>
public sealed class ConfigValueSeeder(
    IServiceScopeFactory serviceScopeFactory,
    ILogger<ConfigValueSeeder> logger)
{
    public async Task SeedAsync(CancellationToken ct = default)
    {
        using IServiceScope scope = serviceScopeFactory.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        IDateTimeProvider clock = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();
        DateTime now = clock.UtcNow;

        var defaults = new (string Code, string? Value, string ValueType, string Description)[]
        {
            // ----- Restaurant profile -----
            (ConfigCodes.RestaurantName, "RPOM Demo", ConfigValueType.Text, "Tên nhà hàng hiển thị trên bill"),
            (ConfigCodes.RestaurantAddress, "Hồ Chí Minh", ConfigValueType.Text, "Địa chỉ hiển thị trên bill"),
            (ConfigCodes.RestaurantTaxCode, "", ConfigValueType.Text, "Mã số thuế nhà hàng (VAT invoice)"),
            (ConfigCodes.RestaurantPhone, "", ConfigValueType.Text, "SĐT nhà hàng"),
            (ConfigCodes.VatDefaultPercent, "10.00", ConfigValueType.Number, "VAT mặc định (%); Ticket snapshot lúc thanh toán"),
            (ConfigCodes.ServiceChargeDefaultPercent, "5.00", ConfigValueType.Number, "Service charge mặc định (%)"),

            // ----- Reservation hold window -----
            (ConfigCodes.ReservationPreBufferMinutes, "30", ConfigValueType.Number, "Pre-buffer hold window (phút) trước TargetTime"),
            (ConfigCodes.ReservationGracePeriodMinutes, "30", ConfigValueType.Number, "Grace period hold window (phút) sau TargetTime"),
            (ConfigCodes.ReservationMinAdvanceMinutes, "120", ConfigValueType.Number, "Đặt bàn phải đặt trước tối thiểu (phút); 0 = tắt"),

            // ----- Kitchen -----
            (ConfigCodes.KitchenLateThresholdMinutes, "15", ConfigValueType.Number,
                "Ngưỡng (phút) mà PROCESSING dish được hiển thị LATE trên KDS"),

            (ConfigCodes.KitchenAtcEnabled, "true", ConfigValueType.Bool, "Bật dải Gợi ý nấu tiếp (ATC) trên KDS"),
            (ConfigCodes.KitchenAtcK, "2.0", ConfigValueType.Number, "ATC lookahead K — nhỏ→thiên EDD, lớn→thiên SPT"),
            (ConfigCodes.KitchenAtcTopN, "5", ConfigValueType.Number, "Số món gợi ý tối đa"),
            (ConfigCodes.KitchenAtcEstimatorMinSamples, "5", ConfigValueType.Number, "Số mẫu tối thiểu để dùng median cook-time"),
            (ConfigCodes.KitchenAtcEstimatorWindowDays, "30", ConfigValueType.Number, "Cửa sổ lịch sử tính cook-time (ngày)"),
            (ConfigCodes.KitchenAtcEstimatorOutlierCapMinutes, "240", ConfigValueType.Number, "Bỏ mẫu cook-time vượt ngưỡng (phút)"),
            (ConfigCodes.KitchenAtcEstimatorRefreshMinutes, "10", ConfigValueType.Number, "TTL cache estimator cook-time (phút)"),
            (ConfigCodes.KitchenAtcNearDueMinutes, "5", ConfigValueType.Number, "Ngưỡng slack (phút) gắn badge NEAR_DUE"),
            (ConfigCodes.KitchenAtcQuickMinutes, "4", ConfigValueType.Number, "Ngưỡng p (phút) gắn badge QUICK"),

            // ----- Customer display + QR -----
            (ConfigCodes.CustomerDisplayIdleMediaUrl, "", ConfigValueType.Text,
                "URL ảnh/video idle global cho màn hình khách (fallback khi display chưa set riêng)."),
            (ConfigCodes.PaymentQrTtlSeconds, "900", ConfigValueType.Number,
                "TTL (giây) của QR PENDING; quá hạn màn khách ngừng hiển thị + tự huỷ. 0 = không hết hạn."),
            (ConfigCodes.CustomerDisplayPaidSplashSeconds, "10", ConfigValueType.Number,
                "Số giây màn khách hiện 'Thanh toán thành công' sau khi QR SUCCESS. 0 = tắt splash."),
            (ConfigCodes.DeviceOnlineThresholdSeconds, "120", ConfigValueType.Number,
                "Ngưỡng (giây) coi thiết bị (terminal/display) là ONLINE tính từ LastSeenAt."),

            // ----- Printing -----
            (ConfigCodes.KdsPrintCopiesDefault, "1", ConfigValueType.Number, "Số bản in mặc định cho printer"),
            (ConfigCodes.PrintAutoCloseAfterPayment, "false", ConfigValueType.Bool,
                "Auto tạo lệnh in KET_THUC + close ticket sau khi thanh toán đủ; false = cashier tự click In kết thúc"),

            // ----- Table operation lock -----
            (ConfigCodes.TableLockTtlSeconds, "60", ConfigValueType.Number,
                "Thời gian giữ lock bàn (giây) sau heartbeat cuối"),

            // ----- Pagination -----
            (ConfigCodes.PaginationMaxPageSize, "500", ConfigValueType.Number,
                "Số bản ghi tối đa cho mỗi trang khi list"),

            // ----- Transfer table -----
            (ConfigCodes.TransferUseTargetAreaServiceCharge, "true", ConfigValueType.Bool,
                "Khi chuyển bàn sang khu khác: true = dùng service charge của khu đích; false = giữ service charge của phiếu."),

            // ----- E-Invoice (MInvoice) -----
            (ConfigCodes.EInvoiceEnabled, "false", ConfigValueType.Bool, "Bật auto-issue hóa đơn điện tử khi đóng bill"),
            (ConfigCodes.EInvoiceMInvoiceBaseUrl, "", ConfigValueType.Text, "Host MInvoice — tenant-specific, loaded by scripts/einvoice.local.sh"),
            (ConfigCodes.EInvoiceUsername, "", ConfigValueType.Text, "Tài khoản API MInvoice"),
            (ConfigCodes.EInvoicePassword, "", ConfigValueType.Text, "Mật khẩu API MInvoice"),
            (ConfigCodes.EInvoiceMaDvcs, "", ConfigValueType.Text, "Mã đơn vị cơ sở MInvoice — tenant-specific, loaded by scripts/einvoice.local.sh"),
            (ConfigCodes.EInvoiceSeries, "", ConfigValueType.Text, "Ký hiệu hóa đơn máy tính tiền (vd 1C25MYY)"),
            (ConfigCodes.EInvoicePaymentMethodName, "TM/CK", ConfigValueType.Text, "Hình thức thanh toán mặc định trên hóa đơn"),
            (ConfigCodes.EInvoicePublishDelayMinutes, "5", ConfigValueType.Number, "Số phút chờ sau khi đóng bill rồi mới phát hành (grace window)"),
            (ConfigCodes.EInvoiceMaxRetry, "5", ConfigValueType.Number, "Số lần worker retry khi phát hành lỗi"),
            (ConfigCodes.EInvoicePollIntervalSeconds, "15", ConfigValueType.Number, "Chu kỳ worker quét (giây)"),
            (ConfigCodes.EInvoiceTaxLookupQuickMasterUrl, "", ConfigValueType.Text, "Link QuickMasterAPI để tra cứu MST"),
            (ConfigCodes.EInvoiceTaxLookupApiKey, "", ConfigValueType.Text, "Key auth sang QuickMasterAPI (nếu cần)"),

            // ----- Staff Scheduling -----
            (ConfigCodes.ScheduleMaxShiftsPerDay, "1", ConfigValueType.Number, "Số ca tối đa 1 nhân viên/ngày (C1)"),
            (ConfigCodes.ScheduleMaxHoursPerWeek, "48", ConfigValueType.Number, "Trần giờ làm/tuần mỗi nhân viên — hard constraint (C2)"),
            (ConfigCodes.ScheduleMaxConsecutiveWorkDays, "6", ConfigValueType.Number, "Số ngày làm liên tiếp tối đa (C3)"),
            (ConfigCodes.ScheduleMinRestHoursBetweenShifts, "12", ConfigValueType.Number, "Số giờ nghỉ tối thiểu giữa 2 ca (C4)"),
            (ConfigCodes.ScheduleAutoGenerateTemplateId, "", ConfigValueType.Number, "Id template dùng auto-generate; rỗng = chưa cấu hình"),
            (ConfigCodes.ScheduleAutoGenerateRunAt, "MON 00:00", ConfigValueType.Text, "Thời điểm job auto tạo draft tuần sau: 'DOW HH:mm'"),
            (ConfigCodes.ScheduleAutoPublishDeadline, "SAT 18:00", ConfigValueType.Text, "Deadline auto-publish draft tuần sau: 'DOW HH:mm'"),
            (ConfigCodes.SchedulePublishedEditLeadTimeHours, "24", ConfigValueType.Number, "Chỉ sửa assignment đã published khi còn cách ≥ số giờ này"),
            (ConfigCodes.ScheduleSwapRequestLeadTimeHours, "24", ConfigValueType.Number, "Phải tạo swap trước ngày ca sớm nhất ≥ số giờ này"),
            (ConfigCodes.ScheduleSwapEscalationLeadTimeHours, "24", ConfigValueType.Number, "Cửa sổ (giờ) quét escalation trước ngày ca sớm nhất"),

            // ----- Email (SMTP) -----
            (ConfigCodes.EmailEnabled, "false", ConfigValueType.Bool, "Bật gửi email (SMTP)"),
            (ConfigCodes.EmailSmtpHost, "", ConfigValueType.Text, "SMTP host"),
            (ConfigCodes.EmailSmtpPort, "587", ConfigValueType.Number, "SMTP port"),
            (ConfigCodes.EmailSmtpUsername, "", ConfigValueType.Text, "SMTP username"),
            (ConfigCodes.EmailSmtpPassword, "", ConfigValueType.Text, "SMTP password"),
            (ConfigCodes.EmailEnableSsl, "true", ConfigValueType.Bool, "Bật SSL/TLS cho SMTP"),
            (ConfigCodes.EmailFromAddress, "no-reply@rpom.local", ConfigValueType.Text, "Địa chỉ gửi"),
            (ConfigCodes.EmailFromName, "RPOM", ConfigValueType.Text, "Tên hiển thị người gửi"),

            // ----- AI lock suggestion -----
            (ConfigCodes.AiLockSuggestionEnabled, "true", ConfigValueType.Bool, "Bật/tắt gợi ý khoá món bằng AI"),
            (ConfigCodes.AiLockSuggestionIntervalMinutes, "15", ConfigValueType.Number, "Chu kỳ chạy pipeline (phút); demo có thể hạ xuống 1"),
            (ConfigCodes.AiLockSuggestionMinGainAmount, "100000", ConfigValueType.Number, "Cổng 2: chênh lệch doanh thu tối thiểu (VND) mới gọi LLM"),
            (ConfigCodes.AiLockSuggestionSupersedePercent, "25", ConfigValueType.Number, "Ngưỡng %, thay gợi ý đang treo khi gain đổi vượt mức này"),
            (ConfigCodes.AiLockSuggestionSafetyRatio, "0.8", ConfigValueType.Number, "Van an toàn: cờ cảnh báo khi gain LLM < tỉ lệ này × gain OR"),
            (ConfigCodes.AiLockSuggestionLastRunAt, "", ConfigValueType.Text, "Trạng thái: lần chạy pipeline gần nhất (job tự ghi)")
};

        var existing = (await db.ConfigValues.Select(x => x.Code).ToListAsync(ct)).ToHashSet();
        int added = 0;
        foreach ((string Code, string? Value, string ValueType, string Description) d in defaults)
        {
            if (existing.Contains(d.Code))
            {
                continue;
            }

            db.ConfigValues.Add(new ConfigValue
            {
                Code = d.Code,
                Value = d.Value,
                ValueType = d.ValueType,
                Description = d.Description,
                UpdatedAt = now,
                UpdatedByStaffAccountId = null
            });
            added++;
        }

        if (added > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        logger.LogInformation("ConfigValueSeeder finished — {Added} new rows seeded ({Total} codes in catalog).",
            added, defaults.Length);
    }
}
