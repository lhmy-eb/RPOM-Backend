using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Reports;
using Rpom.Domain.Common;
using Rpom.Domain.Documents;
using Rpom.Domain.Sales;

using Rpom.Application.Common;

namespace Rpom.Application.Reports.RevenueReport;

public static class RevenueReport
{
    public sealed record Query(ReportFilter Filter, string? GroupBy = "day") : IQuery<Response>;

    public sealed record Response(
        // A. Revenue
        decimal TotalRevenue, decimal TotalSubtotal, decimal TotalDiscount,
        decimal TotalServiceCharge, decimal TotalVat, decimal TotalRoundingAdjustment,
        decimal AverageBill, decimal RevenuePerGuest, decimal RevenuePerHour,
        // B. Volume
        int BillCount, int TotalGuests, decimal TotalItemsSold,
        decimal AverageItemsPerBill, decimal AverageGuestsPerBill,
        // C. Discount
        int DiscountedBillCount, decimal DiscountRate,
        decimal AverageDiscountPerDiscountedBill, decimal TotalDiscountPercent,
        // D. Payment
        decimal CashAmount, decimal QrAmount, decimal CashRate, decimal QrRate,
        decimal TotalPaidAmount, decimal AveragePaymentCountPerBill,
        decimal PaidVsRevenueDelta,
        // E. Operational
        double AverageServiceDurationMinutes, int CancelledItemCount,
        decimal CancellationRate, decimal RefundAmount,
        int OpenTicketCount, int CancelledTicketCount,
        // F. Comparison
        decimal PrevPeriodRevenue, decimal PrevPeriodChangePct,
        decimal SameDowLastWeekRevenue, decimal SameDowChangePct,
        decimal ThirtyDayAvgRevenue, decimal VsThirtyDayAvgPct,
        // G. Vouchers (phiếu thu / phiếu chi)
        decimal TotalReceive, decimal TotalPayment,
        // Breakdown
        IReadOnlyList<BreakdownRow> Breakdown,
        // Daily current-vs-previous trend for the 2-line chart
        IReadOnlyList<TrendPoint> RevenueTrend);

    public sealed record BreakdownRow(
        string Label,
        decimal TotalRevenue, decimal TotalSubtotal, decimal TotalDiscount,
        decimal TotalServiceCharge, decimal TotalVat,
        decimal AverageBill, int BillCount, int TotalGuests,
        decimal CashAmount, decimal QrAmount, decimal TotalPaidAmount,
        decimal AverageServiceDurationMinutes);

    /// <summary>
    ///     One day-slot for the revenue trend chart. <see cref="Label" /> is the real
    ///     date as dd/MM, so slots stay unique when the range spans months.
    ///     <see cref="PreviousRevenue" /> is the revenue of the
    ///     day at the same offset in the immediately-preceding period of equal length,
    ///     so the two series align 1-to-1 by position on the X axis.
    /// </summary>
    public sealed record TrendPoint(string Label, decimal CurrentRevenue, decimal PreviousRevenue);

    /// <summary>
    ///     Flattened payment row. Payment method Code is projected via an explicit
    ///     join (no lazy-loading, no Include) so a request-scoped DbContext that has
    ///     never tracked the PaymentMethod cannot leave the navigation null.
    /// </summary>
    private sealed record PaymentInfo(long TicketId, string Code, decimal Amount);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query q, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var from = q.Filter.ResolveFrom(now);
            var to = q.Filter.ResolveTo(now);

            // Reusable filtered invoice query — the SAME counter/area/shift filter is
            // applied to the base period AND every comparison period (prev / same-DoW /
            // 30-day) so a filtered request is never compared against an unfiltered baseline.
            IQueryable<TicketInvoice> FilteredInvoices(DateTime f, DateTime t)
            {
                var query = db.TicketInvoices.Where(i => i.ClosedAt >= f && i.ClosedAt <= t);
                if (q.Filter.CounterId.HasValue)
                    query = query.Where(i => i.CounterId == q.Filter.CounterId.Value);
                if (q.Filter.AreaId.HasValue)
                    query = query.Where(i => i.AreaId == q.Filter.AreaId.Value);
                if (q.Filter.ShiftId.HasValue)
                    query = query.Where(i => i.ShiftId == q.Filter.ShiftId.Value);
                return query;
            }

            var invoices = await FilteredInvoices(from, to).ToListAsync(ct);

            // --- Payment aggregation ---
            var ticketIds = invoices.Select(i => i.TicketId).ToList();
            var payments = ticketIds.Count > 0
                ? await db.TicketPaymentDetails
                    .Where(p => ticketIds.Contains(p.TicketId) && p.Status == TicketPaymentStatus.Success)
                    .Join(db.PaymentMethods, p => p.PaymentMethodId, m => m.Id,
                        (p, m) => new PaymentInfo(p.TicketId, m.Code, p.Amount))
                    .ToListAsync(ct)
                : [];

            // --- Item count from lines ---
            var invoiceIds = invoices.Select(i => i.Id).ToList();
            decimal totalItemsSold = invoiceIds.Count > 0
                ? await db.TicketInvoiceLines
                    .Where(l => invoiceIds.Contains(l.TicketInvoiceId))
                    .SumAsync(l => l.Quantity, ct)
                : 0;

            // --- Cancelled items in period ---
            var cancelledItems = ticketIds.Count > 0
                ? await db.OrderItems
                    .Where(oi => ticketIds.Contains(oi.TicketId) && oi.Status == OrderItemStatus.Cancelled)
                    .ToListAsync(ct)
                : [];

            // --- Open tickets ---
            var openQuery = db.Tickets.Where(t => t.Status == TicketStatus.Open);
            if (q.Filter.CounterId.HasValue)
                openQuery = openQuery.Where(t => t.CounterId == q.Filter.CounterId.Value);
            int openTicketCount = await openQuery.CountAsync(ct);

            // --- Cancelled tickets in period ---
            var cancelledQuery = db.Tickets.Where(t => t.Status == TicketStatus.Cancelled
                && t.CancelledAt >= from && t.CancelledAt <= to);
            if (q.Filter.CounterId.HasValue)
                cancelledQuery = cancelledQuery.Where(t => t.CounterId == q.Filter.CounterId.Value);
            int cancelledTicketCount = await cancelledQuery.CountAsync(ct);

            // --- Compute metrics ---
            int billCount = invoices.Count;
            decimal totalRevenue = invoices.Sum(i => i.TotalAmount);
            decimal totalSubtotal = invoices.Sum(i => i.Subtotal);
            decimal totalDiscount = invoices.Sum(i => i.DiscountAmount);
            decimal totalSc = invoices.Sum(i => i.ServiceChargeAmount);
            decimal totalVat = invoices.Sum(i => i.VatAmount);
            decimal totalRounding = invoices.Sum(i => i.RoundingAdjustment);
            int totalGuests = invoices.Sum(i => (int)i.GuestCount);
            decimal avgBill = billCount > 0 ? totalRevenue / billCount : 0;
            decimal revPerGuest = totalGuests > 0 ? totalRevenue / totalGuests : 0;
            double totalHours = (to - from).TotalHours;
            decimal revPerHour = totalHours > 0 ? (decimal)((double)totalRevenue / totalHours) : 0;

            decimal avgItemsPerBill = billCount > 0 ? totalItemsSold / billCount : 0;
            decimal avgGuestsPerBill = billCount > 0 ? (decimal)totalGuests / billCount : 0;

            int discountedBillCount = invoices.Count(i => i.DiscountAmount > 0);
            decimal discountRate = billCount > 0 ? (decimal)discountedBillCount / billCount * 100 : 0;
            decimal avgDiscountPerDiscounted = discountedBillCount > 0
                ? totalDiscount / discountedBillCount : 0;
            decimal totalDiscountPct = totalSubtotal > 0 ? totalDiscount / totalSubtotal * 100 : 0;

            decimal cashAmount = payments.Where(p => p.Code == PaymentMethodCodes.Cash).Sum(p => p.Amount);
            decimal qrAmount = payments.Where(p => p.Code == PaymentMethodCodes.Qr).Sum(p => p.Amount);
            decimal totalPaid = payments.Sum(p => p.Amount);
            decimal cashRate = totalPaid > 0 ? cashAmount / totalPaid * 100 : 0;
            decimal qrRate = totalPaid > 0 ? qrAmount / totalPaid * 100 : 0;
            decimal avgPaymentCountPerBill = billCount > 0 ? (decimal)payments.Count / billCount : 0;
            decimal paidVsDelta = totalPaid - totalRevenue;

            double avgServiceDuration = invoices.Count > 0
                ? invoices.Average(i => (i.ClosedAt - i.OpenedAt).TotalMinutes) : 0;
            int cancelledItemCount = cancelledItems.Count;
            // Cancellation rate compares quantities to quantities (both numerator and
            // denominator in item units) — not "number of cancelled rows" vs "sold quantity".
            decimal cancelledQty = cancelledItems.Sum(oi => oi.Quantity);
            decimal cancelRate = totalItemsSold + cancelledQty > 0
                ? cancelledQty / (totalItemsSold + cancelledQty) * 100 : 0;
            // Real refunds are recorded on the immutable invoice (CLAUDE.md §24 — cancelling a
            // PENDING item removes it from the bill via recompute, it does NOT refund money).
            decimal refundAmount = invoices.Sum(i => i.RefundAmount);

            // --- Comparison metrics ---
            // Previous period must have the SAME length as the current one (full span, not half),
            // otherwise the comparison compares a full period against a half period.
            var span = to - from;
            var prevFrom = from - span;
            var prevTo = from.AddTicks(-1);
            decimal prevPeriodRevenue = await FilteredInvoices(prevFrom, prevTo).SumAsync(i => i.TotalAmount, ct);
            decimal prevChangePct = prevPeriodRevenue > 0
                ? (totalRevenue - prevPeriodRevenue) / prevPeriodRevenue * 100 : 0;

            var sameDowFrom = from.AddDays(-7);
            var sameDowTo = to.AddDays(-7);
            decimal sameDowRevenue = await FilteredInvoices(sameDowFrom, sameDowTo).SumAsync(i => i.TotalAmount, ct);
            decimal sameDowChangePct = sameDowRevenue > 0
                ? (totalRevenue - sameDowRevenue) / sameDowRevenue * 100 : 0;

            var thirtyFrom = now.AddDays(-30);
            var thirtyTo = now;
            decimal thirtyDayRevenue = await FilteredInvoices(thirtyFrom, thirtyTo).SumAsync(i => i.TotalAmount, ct);
            int thirtyDayBills = await FilteredInvoices(thirtyFrom, thirtyTo).CountAsync(ct);
            decimal thirtyDayAvgRevenue = thirtyDayBills > 0 ? thirtyDayRevenue / thirtyDayBills * billCount : 0;
            decimal vsThirtyDayPct = thirtyDayAvgRevenue > 0
                ? (totalRevenue - thirtyDayAvgRevenue) / thirtyDayAvgRevenue * 100 : 0;

            // --- Vouchers: total cash-in (Receive) / cash-out (Payment) in the period ---
            // Filtered by the voucher's DocumentDate; only ACTIVE documents count.
            // Counter filter applies (vouchers carry CounterId); Area/Shift do not apply.
            DateOnly docFrom = q.Filter.ResolveFromDate(now);
            DateOnly docTo = q.Filter.ResolveToDate(now);

            var receiveQuery = db.Receives.Where(r => r.Document.Status == DocumentStatus.Active
                && r.Document.DocumentDate >= docFrom && r.Document.DocumentDate <= docTo);
            if (q.Filter.CounterId.HasValue)
                receiveQuery = receiveQuery.Where(r => r.CounterId == q.Filter.CounterId.Value);
            decimal totalReceive = await receiveQuery.SumAsync(r => (decimal?)r.Amount, ct) ?? 0m;

            var paymentQuery = db.Payments.Where(p => p.Document.Status == DocumentStatus.Active
                && p.Document.DocumentDate >= docFrom && p.Document.DocumentDate <= docTo);
            if (q.Filter.CounterId.HasValue)
                paymentQuery = paymentQuery.Where(p => p.CounterId == q.Filter.CounterId.Value);
            decimal totalPayment = await paymentQuery.SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;

            // --- Breakdown ---
            var breakdown = BuildBreakdown(q.GroupBy ?? "day", invoices, payments);

            // --- Daily trend: current period vs the immediately-preceding period of
            //     equal length, one slot per calendar day, aligned by offset. ---
            int dayCount = docTo.DayNumber - docFrom.DayNumber + 1;
            var trendPrevFrom = VietnamTime.StartOfDayUtc(docFrom.AddDays(-dayCount));
            var trendPrevTo = from.AddTicks(-1);
            // Gom theo NGÀY VIỆT NAM nên phải kéo về bộ nhớ: VietnamTime không dịch sang SQL được.
            // Khoảng đã bị filter chặn nên số dòng có giới hạn.
            var prevDailyRevenue = (await FilteredInvoices(trendPrevFrom, trendPrevTo)
                    .Select(i => new { i.ClosedAt, i.TotalAmount })
                    .ToListAsync(ct))
                .GroupBy(i => VietnamTime.DateOf(i.ClosedAt))
                .ToDictionary(g => g.Key, g => g.Sum(i => i.TotalAmount));
            var curDailyRevenue = invoices
                .GroupBy(i => VietnamTime.DateOf(i.ClosedAt))
                .ToDictionary(g => g.Key, g => g.Sum(i => i.TotalAmount));

            var revenueTrend = new List<TrendPoint>(dayCount);
            for (int d = 0; d < dayCount; d++)
            {
                DateOnly curDay = docFrom.AddDays(d);
                DateOnly prevDay = curDay.AddDays(-dayCount);
                revenueTrend.Add(new TrendPoint(
                    curDay.ToString("dd/MM"),                     // real date from the filter — unique even across months
                    curDailyRevenue.GetValueOrDefault(curDay, 0m),
                    prevDailyRevenue.GetValueOrDefault(prevDay, 0m)));
            }

            return Result.Success(new Response(
                totalRevenue, totalSubtotal, totalDiscount, totalSc, totalVat, totalRounding,
                avgBill, revPerGuest, revPerHour,
                billCount, totalGuests, totalItemsSold, avgItemsPerBill, avgGuestsPerBill,
                discountedBillCount, discountRate, avgDiscountPerDiscounted, totalDiscountPct,
                cashAmount, qrAmount, cashRate, qrRate, totalPaid, avgPaymentCountPerBill, paidVsDelta,
                avgServiceDuration, cancelledItemCount, cancelRate, refundAmount,
                openTicketCount, cancelledTicketCount,
                prevPeriodRevenue, prevChangePct, sameDowRevenue, sameDowChangePct,
                thirtyDayAvgRevenue, vsThirtyDayPct,
                totalReceive, totalPayment,
                breakdown, revenueTrend));
        }

        private static IReadOnlyList<BreakdownRow> BuildBreakdown(
            string groupBy, List<TicketInvoice> invoices, List<PaymentInfo> payments)
        {
            var payByTicket = payments.GroupBy(p => p.TicketId)
                .ToDictionary(g => g.Key, g => g.ToList());

            return groupBy switch
            {
                "hour" => invoices.GroupBy(i => VietnamTime.Local(i.ClosedAt).Hour).OrderBy(g => g.Key)
                    .Select(g => MakeRow($"{g.Key:D2}:00", g.ToList(), payByTicket)).ToList(),
                "counter" => invoices.GroupBy(i => i.CounterId)
                    .Select(g => MakeRow($"Counter #{g.Key}", g.ToList(), payByTicket)).ToList(),
                "area" => invoices.GroupBy(i => i.AreaId)
                    .Select(g => MakeRow($"Area #{g.Key}", g.ToList(), payByTicket)).ToList(),
                "shift" => invoices.GroupBy(i => i.ShiftId)
                    .Select(g => MakeRow($"Shift #{g.Key}", g.ToList(), payByTicket)).ToList(),
                _ => invoices.GroupBy(i => VietnamTime.DateOf(i.ClosedAt)).OrderBy(g => g.Key)
                    .Select(g => MakeRow(g.Key.ToString("yyyy-MM-dd"), g.ToList(), payByTicket)).ToList()
            };
        }

        private static BreakdownRow MakeRow(string label, List<TicketInvoice> invs,
            Dictionary<long, List<PaymentInfo>> payByTicket)
        {
            int count = invs.Count;
            decimal rev = invs.Sum(i => i.TotalAmount);
            decimal sub = invs.Sum(i => i.Subtotal);
            decimal disc = invs.Sum(i => i.DiscountAmount);
            decimal sc = invs.Sum(i => i.ServiceChargeAmount);
            decimal vat = invs.Sum(i => i.VatAmount);
            int guests = invs.Sum(i => (int)i.GuestCount);
            var tids = invs.Select(i => i.TicketId).ToList();
            var pays = tids.SelectMany(tid => payByTicket.GetValueOrDefault(tid, [])).ToList();
            decimal cash = pays.Where(p => p.Code == PaymentMethodCodes.Cash).Sum(p => p.Amount);
            decimal qr = pays.Where(p => p.Code == PaymentMethodCodes.Qr).Sum(p => p.Amount);
            double avgDur = count > 0
                ? invs.Average(i => (i.ClosedAt - i.OpenedAt).TotalMinutes) : 0;
            return new BreakdownRow(label, rev, sub, disc, sc, vat,
                count > 0 ? rev / count : 0, count, guests, cash, qr,
                pays.Sum(p => p.Amount), (decimal)avgDur);
        }
    }
}
