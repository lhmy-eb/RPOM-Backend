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

        var defaults = new (string Code, string? Value, string ValueType, string Description, ConfigGroup Group)[]
        {
            // ----- Restaurant profile -----
            (ConfigCodes.RestaurantName, "RPOM Demo", ConfigValueType.Text, "Tên nhà hàng hiển thị trên bill", ConfigGroup.RestaurantProfile),
            (ConfigCodes.RestaurantAddress, "Hồ Chí Minh", ConfigValueType.Text, "Địa chỉ hiển thị trên bill", ConfigGroup.RestaurantProfile),
            (ConfigCodes.RestaurantTaxCode, "", ConfigValueType.Text, "Mã số thuế nhà hàng (VAT invoice)", ConfigGroup.RestaurantProfile),
            (ConfigCodes.RestaurantPhone, "", ConfigValueType.Text, "SĐT nhà hàng", ConfigGroup.RestaurantProfile),
            (ConfigCodes.VatDefaultPercent, "10.00", ConfigValueType.Number, "VAT mặc định (%); Ticket snapshot lúc thanh toán", ConfigGroup.RestaurantProfile),
            (ConfigCodes.ServiceChargeDefaultPercent, "5.00", ConfigValueType.Number, "Service charge mặc định (%)", ConfigGroup.RestaurantProfile),

            // ----- Reservation hold window -----
            (ConfigCodes.ReservationPreBufferMinutes, "30", ConfigValueType.Number, "Pre-buffer hold window (phút) trước TargetTime", ConfigGroup.Reservation),
            (ConfigCodes.ReservationGracePeriodMinutes, "30", ConfigValueType.Number, "Grace period hold window (phút) sau TargetTime", ConfigGroup.Reservation),
            (ConfigCodes.ReservationMinAdvanceMinutes, "120", ConfigValueType.Number, "Đặt bàn phải đặt trước tối thiểu (phút); 0 = tắt", ConfigGroup.Reservation),
            (ConfigCodes.ReservationTimeSlotGapMinutes, "30", ConfigValueType.Number, "Khoảng cách (phút) giữa các mốc giờ đặt bàn sinh từ ca", ConfigGroup.Reservation),

            // ----- Kitchen -----
            (ConfigCodes.KitchenLateThresholdMinutes, "15", ConfigValueType.Number,
                "Ngưỡng (phút) mà PROCESSING dish được hiển thị LATE trên KDS", ConfigGroup.Kitchen),
            (ConfigCodes.KitchenAutoUnlockAllOnNewDay, "false", ConfigValueType.Bool,
                "Mỗi nửa đêm tự gỡ TẤT CẢ khoá món (không quan tâm nguyên liệu); không báo Cashier/Order Staff", ConfigGroup.Kitchen),

            (ConfigCodes.KitchenAtcEnabled, "true", ConfigValueType.Bool, "Bật dải Gợi ý nấu tiếp (ATC) trên KDS", ConfigGroup.Kitchen),
            (ConfigCodes.KitchenAtcK, "2.0", ConfigValueType.Number, "ATC lookahead K — nhỏ→thiên EDD, lớn→thiên SPT", ConfigGroup.Kitchen),
            (ConfigCodes.KitchenAtcTopN, "5", ConfigValueType.Number, "Số món gợi ý tối đa", ConfigGroup.Kitchen),
            (ConfigCodes.KitchenAtcEstimatorMinSamples, "5", ConfigValueType.Number, "Số mẫu tối thiểu để dùng median cook-time", ConfigGroup.Kitchen),
            (ConfigCodes.KitchenAtcEstimatorWindowDays, "30", ConfigValueType.Number, "Cửa sổ lịch sử tính cook-time (ngày)", ConfigGroup.Kitchen),
            (ConfigCodes.KitchenAtcEstimatorOutlierCapMinutes, "240", ConfigValueType.Number, "Bỏ mẫu cook-time vượt ngưỡng (phút)", ConfigGroup.Kitchen),
            (ConfigCodes.KitchenAtcEstimatorRefreshMinutes, "10", ConfigValueType.Number, "TTL cache estimator cook-time (phút)", ConfigGroup.Kitchen),
            (ConfigCodes.KitchenAtcNearDueMinutes, "5", ConfigValueType.Number, "Ngưỡng slack (phút) gắn badge NEAR_DUE", ConfigGroup.Kitchen),
            (ConfigCodes.KitchenAtcQuickMinutes, "4", ConfigValueType.Number, "Ngưỡng p (phút) gắn badge QUICK", ConfigGroup.Kitchen),
            (ConfigCodes.KitchenAtcVipAreaWeightBonus, "1.0", ConfigValueType.Number, "ATC bonus trọng số α cho khu VIP (w = 1 + α; 0 = tắt). Khu VIP = cờ IsVip trên từng khu.", ConfigGroup.Kitchen),

            // ----- Customer display + QR -----
            (ConfigCodes.CustomerDisplayIdleMediaUrl, "", ConfigValueType.Text,
                "URL ảnh/video idle global cho màn hình khách (fallback khi display chưa set riêng).", ConfigGroup.CustomerDisplay),
            (ConfigCodes.PaymentQrTtlSeconds, "900", ConfigValueType.Number,
                "TTL (giây) của QR PENDING; quá hạn màn khách ngừng hiển thị + tự huỷ. 0 = không hết hạn.", ConfigGroup.CustomerDisplay),
            (ConfigCodes.CustomerDisplayPaidSplashSeconds, "10", ConfigValueType.Number,
                "Số giây màn khách hiện 'Thanh toán thành công' sau khi QR SUCCESS. 0 = tắt splash.", ConfigGroup.CustomerDisplay),

            // ----- Printing -----
            (ConfigCodes.KdsPrintCopiesDefault, "1", ConfigValueType.Number, "Số bản in mặc định cho printer", ConfigGroup.Printing),
            (ConfigCodes.PrintAutoPrintOnClose, "true", ConfigValueType.Bool,
                "Auto tạo lệnh in KET_THUC khi đóng ticket; false = cashier tự bấm In kết thúc", ConfigGroup.Printing),
            (ConfigCodes.PosAutoCloseOnFullPayment, "false", ConfigValueType.Bool,
                "POS tự đóng ticket ngay khi thu đủ tiền; false = thu ngân tự bấm Kết thúc", ConfigGroup.Printing),

            // ----- Table operation lock -----
            (ConfigCodes.TableLockTtlSeconds, "60", ConfigValueType.Number,
                "Thời gian giữ lock bàn (giây) sau heartbeat cuối", ConfigGroup.TableLock),

            // ----- Ticket/table operating mode -----
            (ConfigCodes.TicketAllowMultipleOpenTicketsPerTable, "true", ConfigValueType.Bool,
                "Bật: QUICK_SERVICE, một bàn có nhiều phiếu và mỗi phiếu chỉ giữ một bàn. " +
                "Tắt: RESTAURANT, mỗi bàn chỉ thuộc một phiếu và một phiếu có thể giữ nhiều bàn cùng khu.",
                ConfigGroup.TicketTable),

            // ----- Pagination -----
            (ConfigCodes.PaginationMaxPageSize, "500", ConfigValueType.Number,
                "Số bản ghi tối đa cho mỗi trang khi list", ConfigGroup.Pagination),

            // ----- Transfer table -----
            (ConfigCodes.TransferUseTargetAreaServiceCharge, "true", ConfigValueType.Bool,
                "Khi chuyển bàn sang khu khác: true = dùng service charge của khu đích; false = giữ service charge của phiếu.", ConfigGroup.Transfer),

            // ----- E-Invoice (MInvoice) -----
            (ConfigCodes.EInvoiceEnabled, "false", ConfigValueType.Bool,
                "Bật HĐĐT: đóng bill thì tạo sẵn yêu cầu hoá đơn (tắt vẫn xuất tay từng phiếu được)", ConfigGroup.EInvoice),
            (ConfigCodes.EInvoiceAutoPublishEnabled, "false", ConfigValueType.Bool,
                "Bật worker tự phát hành các yêu cầu HĐĐT đang chờ; tắt = chỉ phát hành khi bấm tay", ConfigGroup.EInvoice),
            (ConfigCodes.EInvoiceMInvoiceBaseUrl, "", ConfigValueType.Text, "Host MInvoice — tenant-specific, loaded by scripts/einvoice.local.sh", ConfigGroup.EInvoice),
            (ConfigCodes.EInvoiceUsername, "", ConfigValueType.Text, "Tài khoản API MInvoice", ConfigGroup.EInvoice),
            (ConfigCodes.EInvoicePassword, "", ConfigValueType.Text, "Mật khẩu API MInvoice", ConfigGroup.EInvoice),
            (ConfigCodes.EInvoiceMaDvcs, "", ConfigValueType.Text, "Mã đơn vị cơ sở MInvoice — tenant-specific, loaded by scripts/einvoice.local.sh", ConfigGroup.EInvoice),
            (ConfigCodes.EInvoiceSeries, "", ConfigValueType.Text, "Ký hiệu hóa đơn máy tính tiền (vd 1C25MYY)", ConfigGroup.EInvoice),
            (ConfigCodes.EInvoicePaymentMethodName, "TM/CK", ConfigValueType.Text, "Hình thức thanh toán mặc định trên hóa đơn", ConfigGroup.EInvoice),
            (ConfigCodes.EInvoicePublishDelayMinutes, "5", ConfigValueType.Number, "Số phút chờ sau khi đóng bill rồi mới phát hành (grace window)", ConfigGroup.EInvoice),
            (ConfigCodes.EInvoiceMaxRetry, "5", ConfigValueType.Number, "Số lần worker retry khi phát hành lỗi", ConfigGroup.EInvoice),
            (ConfigCodes.EInvoicePollIntervalSeconds, "15", ConfigValueType.Number, "Chu kỳ worker quét (giây)", ConfigGroup.EInvoice),
            (ConfigCodes.EInvoiceTaxLookupQuickMasterUrl, "", ConfigValueType.Text, "Link QuickMasterAPI để tra cứu MST", ConfigGroup.EInvoice),
            (ConfigCodes.EInvoiceTaxLookupApiKey, "", ConfigValueType.Text, "Key auth sang QuickMasterAPI (nếu cần)", ConfigGroup.EInvoice),

            // ----- Staff Scheduling -----
            (ConfigCodes.ScheduleMaxShiftsPerDay, "1", ConfigValueType.Number, "Số ca tối đa 1 nhân viên/ngày (C1)", ConfigGroup.Scheduling),
            (ConfigCodes.ScheduleMaxHoursPerWeek, "48", ConfigValueType.Number, "Trần giờ làm/tuần mỗi nhân viên — hard constraint (C2)", ConfigGroup.Scheduling),
            (ConfigCodes.ScheduleMaxConsecutiveWorkDays, "6", ConfigValueType.Number, "Số ngày làm liên tiếp tối đa (C3)", ConfigGroup.Scheduling),
            (ConfigCodes.ScheduleMinRestHoursBetweenShifts, "12", ConfigValueType.Number, "Số giờ nghỉ tối thiểu giữa 2 ca (C4)", ConfigGroup.Scheduling),
            (ConfigCodes.ScheduleAutoGenerateTemplateId, "", ConfigValueType.Number, "Id template dùng auto-generate; rỗng = chưa cấu hình", ConfigGroup.Scheduling),
            (ConfigCodes.ScheduleAutoGenerateRunAt, "MON 00:00", ConfigValueType.Text, "Thời điểm job auto tạo draft tuần sau: 'DOW HH:mm'", ConfigGroup.Scheduling),
            (ConfigCodes.ScheduleAutoPublishDeadline, "SAT 18:00", ConfigValueType.Text, "Deadline auto-publish draft tuần sau: 'DOW HH:mm'", ConfigGroup.Scheduling),
            (ConfigCodes.SchedulePublishedEditLeadTimeHours, "24", ConfigValueType.Number, "Chỉ sửa assignment đã published khi còn cách ≥ số giờ này", ConfigGroup.Scheduling),
            (ConfigCodes.ScheduleSwapRequestLeadTimeHours, "24", ConfigValueType.Number, "Phải tạo swap trước ngày ca sớm nhất ≥ số giờ này", ConfigGroup.Scheduling),
            (ConfigCodes.ScheduleSwapEscalationLeadTimeHours, "24", ConfigValueType.Number, "Cửa sổ (giờ) quét escalation trước ngày ca sớm nhất", ConfigGroup.Scheduling),

            // ----- Email (SMTP) -----
            (ConfigCodes.EmailEnabled, "false", ConfigValueType.Bool, "Bật gửi email (SMTP)", ConfigGroup.Email),
            (ConfigCodes.EmailSmtpHost, "", ConfigValueType.Text, "SMTP host", ConfigGroup.Email),
            (ConfigCodes.EmailSmtpPort, "587", ConfigValueType.Number, "SMTP port", ConfigGroup.Email),
            (ConfigCodes.EmailSmtpUsername, "", ConfigValueType.Text, "SMTP username", ConfigGroup.Email),
            (ConfigCodes.EmailSmtpPassword, "", ConfigValueType.Text, "SMTP password", ConfigGroup.Email),
            (ConfigCodes.EmailEnableSsl, "true", ConfigValueType.Bool, "Bật SSL/TLS cho SMTP", ConfigGroup.Email),
            (ConfigCodes.EmailFromAddress, "no-reply@rpom.local", ConfigValueType.Text, "Địa chỉ gửi", ConfigGroup.Email),
            (ConfigCodes.EmailFromName, "RPOM", ConfigValueType.Text, "Tên hiển thị người gửi", ConfigGroup.Email),

            // ----- AI lock suggestion -----
            (ConfigCodes.AiLockSuggestionEnabled, "true", ConfigValueType.Bool, "Bật/tắt gợi ý khoá món bằng AI", ConfigGroup.AiLockSuggestion),
            (ConfigCodes.AiLockSuggestionIntervalMinutes, "15", ConfigValueType.Number, "Chu kỳ chạy pipeline (phút); demo có thể hạ xuống 1", ConfigGroup.AiLockSuggestion),
            (ConfigCodes.AiLockSuggestionMinGainAmount, "100000", ConfigValueType.Number, "Cổng 2: chênh lệch doanh thu tối thiểu (VND) mới gọi LLM", ConfigGroup.AiLockSuggestion),
            (ConfigCodes.AiLockSuggestionSupersedePercent, "25", ConfigValueType.Number, "Ngưỡng %, thay gợi ý đang treo khi gain đổi vượt mức này", ConfigGroup.AiLockSuggestion),
            (ConfigCodes.AiLockSuggestionSafetyRatio, "0.8", ConfigValueType.Number, "Van an toàn: cờ cảnh báo khi gain LLM < tỉ lệ này × gain OR", ConfigGroup.AiLockSuggestion),
            (ConfigCodes.AiLockSuggestionLastRunAt, "", ConfigValueType.Text, "Trạng thái: lần chạy pipeline gần nhất (job tự ghi)", ConfigGroup.AiLockSuggestion),

            // ----- Azure OpenAI (lock-suggestion advisor) -----
            (ConfigCodes.AzureOpenAiEndpoint, "", ConfigValueType.Text, "Base URL Azure OpenAI/Foundry — tenant-specific, loaded by scripts/azure-openai.local.sh", ConfigGroup.AiLockSuggestion),
            (ConfigCodes.AzureOpenAiApiKey, "", ConfigValueType.Text, "API key Azure OpenAI/Foundry — tenant-specific, loaded by scripts/azure-openai.local.sh", ConfigGroup.AiLockSuggestion),
            (ConfigCodes.AzureOpenAiDeployment, "gpt-5.1", ConfigValueType.Text, "Tên deployment model trên Azure OpenAI/Foundry", ConfigGroup.AiLockSuggestion),
            (ConfigCodes.AzureOpenAiEmbeddingDeployment, "text-embedding-3-small", ConfigValueType.Text, "Tên deployment embedding trên Azure OpenAI/Foundry — dùng cho RAG", ConfigGroup.AiLockSuggestion)
        };

        var existing = (await db.ConfigValues.Select(x => x.Code).ToListAsync(ct)).ToHashSet();
        int added = 0;
        foreach ((string Code, string? Value, string ValueType, string Description, ConfigGroup Group) d in defaults)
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
                Group = d.Group,
                UpdatedAt = now,
                UpdatedByStaffAccountId = null
            });
            added++;
        }

        // Backfill Group cho các row cũ thiếu Group (thêm cột Group sau khi đã seed lần đầu)
        var defaultsByCode = defaults.ToDictionary(d => d.Code, d => d.Group);
        var staleRows = await db.ConfigValues
            .Where(x => string.IsNullOrEmpty(x.Group.ToString()) || x.Group.ToString() == "0")
            .ToListAsync(ct);
        int backfilled = 0;
        foreach (var row in staleRows)
        {
            if (defaultsByCode.TryGetValue(row.Code, out var group))
            {
                row.Group = group;
                backfilled++;
            }
        }

        if (added > 0 || backfilled > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        logger.LogInformation("ConfigValueSeeder finished — {Added} new rows seeded, {Backfilled} groups backfilled ({Total} codes in catalog).",
            added, backfilled, defaults.Length);
    }
}
