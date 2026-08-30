using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.Payments;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Configuration;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;
using Rpom.Domain.Sales;

namespace Rpom.Application.CustomerDisplays.PollCustomerDisplayState;
public static class PollCustomerDisplayState
{
    public sealed record Command(string DeviceToken, string ClientId) : ICommand<Response>;

    public sealed record Response(
        string Mode,
        int DisplayId,
        string DisplayName,
        int PosTerminalId,
        string CounterName,
        string? IdleMediaUrl,
        QrInfo? Qr,
        PaidInfo? Paid,
        TicketSnapshot? Ticket);

    public sealed record QrInfo(
        long PaymentId,
        long Amount,
        string ReferenceCode,
        string QrImageUrl,
        string AccountNumber,
        string BankCode,
        string AccountName,
        string TicketCode,
        DateTime? ExpiresAt);

    public sealed record PaidInfo(long PaymentId, long Amount, string TicketCode, DateTime PaidAt);

    /// <summary>
    ///     Ticket snapshot shown alongside the QR — only populated in <see cref="Modes.Qr" /> mode, so the
    ///     customer display can render bill details while the customer scans. Trimmed subset of
    ///     <c>GetTicketDetails.Response</c> (Info + ItemDetails + Payment only — no order-batch/cart
    ///     breakdown, irrelevant to a customer-facing screen). Own record types per CLAUDE.md §2 — the
    ///     shape mirrors <c>GetTicketDetails</c> but is NOT the same type, and must be kept in sync by hand
    ///     if that use case's fields change.
    /// </summary>
    public sealed record TicketSnapshot(
        Info Info,
        IReadOnlyList<ItemDetail> ItemDetails,
        PaymentSection Payment);

    public sealed record Info(
        long TicketId,
        string TicketCode,
        int TableId,
        string TableCode,
        int AreaId,
        string AreaName,
        int CounterId,
        string CounterName,
        short GuestCount,
        int? WaiterStaffId,
        string? WaiterName,
        int? ManagerStaffId,
        string? ManagerName,
        string Status,
        DateTime OpenedAt,
        int DurationMinutes,
        decimal ServiceChargePercent,
        decimal ServiceChargeVatPercent,
        int? DiscountPolicyId,
        string? DiscountPolicyName,
        decimal DiscountPercent,
        string? DiscountReason,
        decimal Subtotal,
        decimal LineDiscountTotal,
        decimal TicketDiscountTotal,
        decimal DiscountAmount,
        decimal ServiceChargeAmount,
        decimal VatAmount,
        decimal TotalAmount,
        decimal RoundingAdjustment,
        decimal PaidAmount,
        decimal RemainingAmount,
        decimal RefundAmount,
        bool HasEInvoiceRequest,
        bool HasGuestQrToken,
        int Version,
        DateTime UpdatedAt);

    public sealed record ItemDetail(
        long TicketItemSumId,
        int ItemId,
        string ItemCode,
        string ItemName,
        string UomCode,
        string UomName,
        decimal UnitPrice,
        decimal ChoicePricePerUnit,
        decimal TotalQuantity,
        decimal VatPercent,
        decimal ServiceChargePercent,
        decimal ServiceChargeVatPercent,
        decimal LineDiscountPercent,
        decimal TicketDiscountPercent,
        decimal TotalLineSubtotal,
        decimal TotalDiscount,
        decimal TotalServiceCharge,
        decimal TotalVat,
        decimal TotalAmount,
        decimal DisplayPrice,
        decimal DisplayLineTotal);

    public sealed record PaymentSection(
        decimal TotalAmount,
        decimal PaidAmount,
        decimal RemainingAmount,
        decimal RefundAmount,
        bool IsFullyPaid,
        bool HasPendingPayment,
        IReadOnlyList<PaymentLine> Payments);

    public sealed record PaymentLine(
        long TicketPaymentDetailId,
        int PaymentMethodId,
        string PaymentMethodCode,
        string PaymentMethodName,
        decimal Amount,
        string Status,
        DateTime? ProcessedAt,
        int ProcessedByStaffId,
        string ProcessedByStaffName,
        string? TransactionRef,
        string? Notes,
        DateTime CreatedAt,
        DateTime UpdatedAt);

    public static class Modes
    {
        public const string Idle = "IDLE";
        public const string Qr = "QR";
        public const string Paid = "PAID";
    }

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.DeviceToken).NotEmpty().MaximumLength(64);
            RuleFor(x => x.ClientId).NotEmpty().MaximumLength(64);
        }
    }

    internal sealed class Handler(
        IDbContext db,
        IDateTimeProvider clock,
        IConfigValueService config,
        IQrPaymentGateway gateway,
        IVersionService versionService,
        IRoundingConfig rc) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            CustomerDisplay? display = await db.CustomerDisplays
                .FirstOrDefaultAsync(d => d.DeviceToken == request.DeviceToken && d.IsActive, ct);
            if (display is null) return Result.Failure<Response>(CustomerDisplayErrors.InvalidToken);

            if (display.ActivatedClientId is null || display.ActivatedClientId != request.ClientId.Trim())
                return Result.Failure<Response>(CustomerDisplayErrors.NotActivated);

            DateTime now = clock.UtcNow;
            display.LastSeenAt = now;
            display.UpdatedAt = now;

            // Counter is no longer bound to the terminal — derive it from the ticket currently on this
            // display (pending QR / just-paid). Empty when idle (no active ticket to attribute to).
            string counterName = "";

            async Task<Result<Response>> IdleAsync(bool bump)
            {
                string idle = display.IdleMediaUrl
                              ?? await config.GetStringAsync(ConfigCodes.CustomerDisplayIdleMediaUrl, "", ct);
                await db.SaveChangesAsync(ct);
                if (bump)
                    await versionService.BumpAsync(VersionScopes.FloorPlan, "CustomerDisplay.QrExpired", ct);
                return Result.Success(new Response(
                    Modes.Idle, display.Id, display.Name, display.PosTerminalId, counterName,
                    string.IsNullOrWhiteSpace(idle) ? null : idle, null, null, null));
            }

            TicketPaymentDetail? pending = await db.TicketPaymentDetails
                .Where(p => p.PosTerminalId == display.PosTerminalId
                            && p.Status == TicketPaymentStatus.Pending
                            && p.PaymentMethod.Code == PaymentMethodCodes.Qr)
                // ThenByDescending(Id): nhieu QR tao cung transaction se hoa CreatedAt,
                // khong co tie-breaker thi FirstOrDefault chon nhau dong bat ky.
                .OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id)
                .FirstOrDefaultAsync(ct);

            if (pending is not null && pending.ExpiresAt is { } exp && exp < now)
            {
                pending.Status = TicketPaymentStatus.Cancelled;
                pending.ProcessedAt = now;
                pending.UpdatedAt = now;
                db.AuditLogs.Add(new AuditLog
                {
                    EntityType = nameof(Ticket),
                    EntityId = pending.TicketId,
                    Action = "PAYMENT_QR_EXPIRED",
                    ActorStaffAccountId = null,
                    ActorFullName = "SYSTEM",
                    Timestamp = now,
                    Summary = $"QR chờ #{pending.Id} ({pending.Amount:N0}đ) hết hạn — tự huỷ",
                });
                return await IdleAsync(true);
            }

            // Only when a pending QR exists does the terminal's current screen matter — the cashier
            // must be on the Ticket screen for the customer display to show it; switching to Floor Plan
            // or Menu hides the QR (still pending) until the cashier comes back to Ticket.
            bool showQr = false;
            if (pending is not null && gateway.IsConfigured)
            {
                showQr = await db.PosTerminals
                    .Where(t => t.Id == display.PosTerminalId)
                    .Select(t => t.IsOnTicketScreen)
                    .FirstOrDefaultAsync(ct);
            }

            if (pending is null || !showQr)
            {
                // Không còn QR chờ → kiểm tra QR vừa SUCCESS gần đây để hiện "Thanh toán thành công".
                int splashSeconds = await config.GetIntAsync(ConfigCodes.CustomerDisplayPaidSplashSeconds, 5, ct);
                if (splashSeconds > 0)
                {
                    var paid = await db.TicketPaymentDetails
                        .Where(p => p.PosTerminalId == display.PosTerminalId
                                    && p.Status == TicketPaymentStatus.Success
                                    && p.PaymentMethod.Code == PaymentMethodCodes.Qr
                                    && p.ProcessedAt != null)
                        .OrderByDescending(p => p.ProcessedAt)
                        .Select(p => new
                        {
                            p.Id, p.Amount, p.ProcessedAt, TicketCode = p.Ticket.Code,
                            CounterName = p.Ticket.Counter.Name
                        })
                        .FirstOrDefaultAsync(ct);

                    if (paid?.ProcessedAt is { } paidAt && (now - paidAt).TotalSeconds <= splashSeconds)
                    {
                        await db.SaveChangesAsync(ct);
                        return Result.Success(new Response(
                            Modes.Paid, display.Id, display.Name, display.PosTerminalId, paid.CounterName,
                            null, null,
                            new PaidInfo(paid.Id, (long)paid.Amount, paid.TicketCode, paidAt),
                            null));
                    }
                }

                return await IdleAsync(false);
            }

            var ticket = await db.Tickets
                .Where(t => t.Id == pending.TicketId)
                .Select(t => new { t.Code, CounterName = t.Counter.Name })
                .FirstAsync(ct);
            counterName = ticket.CounterName;

            string reference = gateway.BuildReferenceCode(pending.Id);
            QrCodeDescriptor qr = gateway.BuildQrCode(reference, pending.Amount);

            TicketSnapshot snapshot = await BuildTicketSnapshotAsync(pending.TicketId, ct);

            await db.SaveChangesAsync(ct);

            return Result.Success(new Response(
                Modes.Qr, display.Id, display.Name, display.PosTerminalId, counterName, null,
                new QrInfo(
                    pending.Id, (long)pending.Amount, qr.ReferenceCode, qr.QrImageUrl,
                    qr.AccountNumber, qr.BankCode, qr.AccountName, ticket.Code, pending.ExpiresAt),
                null,
                snapshot));
        }

        /// <summary>
        ///     Info + ItemDetails + Payment for the given ticket — same shape/logic as
        ///     <c>GetTicketDetails</c>'s equivalent sections, trimmed to what the customer display needs
        ///     (no order-batch/cart breakdown). Kept local since it's only relevant to the QR-mode response.
        /// </summary>
        private async Task<TicketSnapshot> BuildTicketSnapshotAsync(long ticketId, CancellationToken ct)
        {
            var t = await db.Tickets
                .Where(x => x.Id == ticketId)
                .Select(x => new
                {
                    x.Id,
                    x.Code,
                    x.TableId,
                    TableCode = x.Table.Code,
                    x.AreaId,
                    AreaName = x.Area.Name,
                    x.CounterId,
                    CounterName = x.Counter.Name,
                    x.GuestCount,
                    x.WaiterStaffId,
                    WaiterName = x.WaiterStaff != null ? x.WaiterStaff.FullName : null,
                    x.ManagerStaffId,
                    ManagerName = x.ManagerStaff != null ? x.ManagerStaff.FullName : null,
                    x.Status,
                    x.OpenedAt,
                    x.ServiceChargePercent,
                    x.ServiceChargeVatPercent,
                    x.DiscountPolicyId,
                    DiscountPolicyName = x.DiscountPolicy != null ? x.DiscountPolicy.Name : null,
                    x.DiscountPercent,
                    x.Subtotal,
                    x.LineDiscountTotal,
                    x.TicketDiscountTotal,
                    x.DiscountAmount,
                    x.ServiceChargeAmount,
                    x.VatAmount,
                    x.TotalAmount,
                    x.RoundingAdjustment,
                    x.PaidAmount,
                    x.RefundAmount,
                    HasEInvoiceRequest = db.EInvoices.Any(e => e.TicketId == x.Id),
                    HasGuestQrToken = x.GuestQrToken != null,
                    x.Version,
                    x.UpdatedAt
                })
                .FirstAsync(ct);

            var info = new Info(
                t.Id, t.Code,
                t.TableId, t.TableCode, t.AreaId, t.AreaName,
                t.CounterId, t.CounterName,
                t.GuestCount,
                t.WaiterStaffId, t.WaiterName,
                t.ManagerStaffId, t.ManagerName,
                t.Status, t.OpenedAt, (int)(clock.UtcNow - t.OpenedAt).TotalMinutes,
                t.ServiceChargePercent, t.ServiceChargeVatPercent,
                t.DiscountPolicyId, t.DiscountPolicyName,
                t.DiscountPercent, null,
                t.Subtotal, t.LineDiscountTotal, t.TicketDiscountTotal,
                t.DiscountAmount, t.ServiceChargeAmount, t.VatAmount,
                t.TotalAmount, t.RoundingAdjustment,
                // Clamped, matching GetTicketDetails: an overpaid ticket owes nothing more, and the
                // excess belongs to RefundAmount.
                t.PaidAmount, Math.Max(0m, t.TotalAmount - t.PaidAmount), t.RefundAmount,
                t.HasEInvoiceRequest, t.HasGuestQrToken,
                t.Version, t.UpdatedAt);

            List<TicketItemSum> sums = await db.TicketItemSums
                .Where(s => s.TicketId == ticketId)
                .OrderBy(s => s.DisplayOrder)
                .ToListAsync(ct);
            List<ItemDetail> itemDetails = sums.Select(s =>
            {
                decimal display = Money.Round(
                    s.UnitPrice * (1 + s.VatPercent / 100m), rc, RoundingKeys.MenuDisplay);
                return new ItemDetail(
                    s.Id, s.ItemId, s.ItemCode, s.ItemName, s.UomCode, s.UomName,
                    s.UnitPrice, s.ChoicePricePerUnit, s.TotalQuantity,
                    s.VatPercent, s.ServiceChargePercent, s.ServiceChargeVatPercent,
                    s.LineDiscountPercent, s.TicketDiscountPercent,
                    s.TotalLineSubtotal, s.TotalDiscount, s.TotalServiceCharge,
                    s.TotalVat, s.TotalAmount,
                    display, s.TotalQuantity * display);
            }).ToList();

            List<PaymentLine> payments = await db.TicketPaymentDetails
                .Where(p => p.TicketId == ticketId)
                .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
                .Select(p => new PaymentLine(
                    p.Id, p.PaymentMethodId, p.PaymentMethod.Code, p.PaymentMethod.Name,
                    p.Amount, p.Status, p.ProcessedAt, p.ProcessedByStaffId,
                    p.ProcessedByStaff.FullName, p.TransactionRef, p.Notes, p.CreatedAt, p.UpdatedAt))
                .ToListAsync(ct);

            var paymentSection = new PaymentSection(
                info.TotalAmount, info.PaidAmount, info.RemainingAmount, info.RefundAmount,
                info.PaidAmount >= info.TotalAmount,
                payments.Any(p => p.Status == TicketPaymentStatus.Pending),
                payments);

            return new TicketSnapshot(info, itemDetails, paymentSection);
        }
    }
}
