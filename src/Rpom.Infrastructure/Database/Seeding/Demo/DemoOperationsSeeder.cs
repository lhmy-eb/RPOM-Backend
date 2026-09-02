using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;

namespace Rpom.Infrastructure.Database.Seeding.Demo;

/// <summary>
///     Extracts operational history (tickets, invoices, drawers, audit logs) from
///     ReportDemoSeeder into its own Demo seeder.
///     Creates 7 days of realistic ticket/invoice/payment/drawer/audit data.
///     <para>
///         Tables owned: Tickets, TicketInvoices, TicketInvoiceLines, TicketPaymentDetails,
///         CashDrawerSessions, AuditLogs, TicketItemSums.
///     </para>
///     <para>
///         Reads master data from DB (seeded by DemoRestaurantSeeder, DemoMenuSeeder,
///         DemoPricingSeeder, DemoStaffSeeder). Does NOT create master data.
///     </para>
///     <para>
///         V3 FIX: Uses only MORN/AFTER/NIGHT shifts (not CA_SANG/CA_CHIEU).
///         R11: Transactional lines snapshot ItemCode, ItemName, UomCode, UomName,
///         UnitPrice, VatPercent at write time.
///         R12: Per-row FirstOrDefaultAsync guard on natural key — never AnyAsync on whole table.
///     </para>
/// </summary>
public sealed class DemoOperationsSeeder(
    IServiceScopeFactory serviceScopeFactory,
    ILogger<DemoOperationsSeeder> logger)
{
    public async Task SeedAsync(CancellationToken ct = default)
    {
        using IServiceScope scope = serviceScopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        DateTime now = DateTime.UtcNow;

        // ── Load reference data from DB (seeded by other Demo seeders) ──────
        var counter = await db.Counters.FirstOrDefaultAsync(
            x => x.Name == "Quầy Trung Tâm", ct);
        if (counter is null)
        {
            logger.LogWarning("DemoOperationsSeeder: no counter found, skipping.");
            return;
        }

        // V3 FIX: Use MORN shift (06:00-14:00). Original ReportDemoSeeder used
        // CA_SANG (07:00-15:00) which overlapped with CA_CHIEU. DemoRestaurantSeeder
        // now provides only MORN/AFTER/NIGHT.
        var shift = await db.Shifts.FirstOrDefaultAsync(x => x.Code == "MORN", ct);
        if (shift is null)
        {
            logger.LogWarning("DemoOperationsSeeder: MORN shift not found, skipping.");
            return;
        }

        var items = await db.Items
            .Include(x => x.BaseUom)
            .Where(x => x.IsActive)
            .ToListAsync(ct);
        if (items.Count == 0)
        {
            logger.LogWarning("DemoOperationsSeeder: no active items found, skipping.");
            return;
        }

        var tablesByArea = (await db.Tables
                .Where(x => x.IsActive)
                .ToListAsync(ct))
            .GroupBy(t => t.AreaId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var payMethods = (await db.PaymentMethods
                .Where(x => x.IsActive)
                .ToListAsync(ct))
            .ToDictionary(pm => pm.Code, pm => pm);

        var cashier = await db.StaffAccounts.FirstOrDefaultAsync(
            x => x.Username == "thungan1", ct);
        if (cashier is null)
        {
            logger.LogWarning("DemoOperationsSeeder: thungan1 staff not found, skipping.");
            return;
        }

        var waiter = await db.StaffAccounts.FirstOrDefaultAsync(
            x => x.Username == "phucvu1", ct);

        var reasons = (await db.CancellationReasons
                .Where(x => x.IsActive)
                .ToListAsync(ct))
            .ToDictionary(r => r.Code, r => r);

        // ── Generate 7 days of operational data ─────────────────────────────
        var rng = new Random(42); // fixed seed for reproducibility

        for (int dayOffset = 6; dayOffset >= 0; dayOffset--)
        {
            DateTime day = now.Date.AddDays(-dayOffset);

            await SeedDayDataAsync(
                db, counter, shift, items, tablesByArea,
                payMethods, cashier, waiter, reasons,
                day, rng, now, ct);
        }

        logger.LogInformation("DemoOperationsSeeder finished.");
    }

    /// <summary>
    ///     Generate one day's operational data: cash drawer + N tickets with
    ///     invoices, payments, and audit logs.
    /// </summary>
    private static async Task SeedDayDataAsync(
        ApplicationDbContext db,
        Counter counter, Shift shift,
        List<Item> items, Dictionary<int, List<Table>> tablesByArea,
        Dictionary<string, PaymentMethod> payMethods,
        StaffAccount cashier, StaffAccount? waiter,
        Dictionary<string, CancellationReason> reasons,
        DateTime day, Random rng, DateTime now, CancellationToken ct)
    {
        var itemList = items;

        // --- Cash Drawer Session (one per day) ---
        // R12: Per-row guard on (CounterId, ShiftId, OpenedAt)
        DateTime drawerOpen = day.AddHours(7);
        var existingDrawer = await db.CashDrawerSessions.FirstOrDefaultAsync(
            x => x.CounterId == counter.Id
                 && x.ShiftId == shift.Id
                 && x.OpenedAt == drawerOpen, ct);

        if (existingDrawer is not null)
        {
            // Already seeded — skip this day entirely (all tickets were created
            // in the same run that created the drawer).
            return;
        }

        decimal openingCash = 2_000_000m;
        decimal actualClosing = openingCash + (decimal)(rng.NextDouble() * 5_000_000 + 3_000_000);
        decimal expectedClosing = openingCash + (decimal)(rng.NextDouble() * 5_000_000 + 3_000_000);

        var drawer = new CashDrawerSession
        {
            CounterId = counter.Id,
            ShiftId = shift.Id,
            OpenedByStaffAccountId = cashier.Id,
            OpenedAt = drawerOpen,
            OpeningCash = openingCash,
            Status = CashDrawerStatus.Closed,
            ClosedByStaffAccountId = cashier.Id,
            ClosedAt = day.AddHours(15),
            ActualClosingCash = actualClosing,
            ExpectedClosingCash = expectedClosing,
            Variance = actualClosing - expectedClosing,
            CreatedAt = now,
            UpdatedAt = now
        };
        _ = db.CashDrawerSessions.Add(drawer);
        await db.SaveChangesAsync(ct);

        // --- Tickets for this day ---
        int billCount = rng.Next(4, 9); // 4-8 bills per day
        var areas = tablesByArea.Keys.ToList();

        for (int b = 0; b < billCount; b++)
        {
            // R12: Per-row guard on TicketCode (natural key)
            string ticketCode = $"T-{day:yyyyMMdd}-{counter.Name.Replace(" ", "")}-{b + 1:D2}";
            var existingTicket = await db.Tickets.FirstOrDefaultAsync(
                x => x.Code == ticketCode, ct);
            if (existingTicket is not null)
            {
                continue;
            }

            short guests = (short)rng.Next(1, 5);
            int areaId = areas[rng.Next(areas.Count)];
            var tableList = tablesByArea.GetValueOrDefault(areaId) ?? [];
            var table = tableList.Count > 0
                ? tableList[rng.Next(tableList.Count)]
                : null;
            int? waiterId = waiter?.Id;

            DateTime openTime = day.AddHours(7 + rng.NextDouble() * 7);  // 7:00-14:00
            DateTime closeTime = openTime.AddMinutes(30 + rng.NextDouble() * 60); // +30-90 min

            var ticket = new Ticket
            {
                Code = ticketCode,
                CounterId = counter.Id,
                AreaId = areaId,
                TableId = table?.Id ?? 0,
                CashDrawerSessionId = drawer.Id,
                ShiftId = shift.Id,
                Status = TicketStatus.Closed,
                GuestCount = guests,
                WaiterStaffId = waiterId,
                OpenedAt = openTime,
                ClosedAt = closeTime,
                CreatedAt = now,
                UpdatedAt = now
            };

            // Generate 1-5 order lines per ticket
            int itemCount = rng.Next(1, 6);
            decimal subtotal = 0m;
            var ticketLines = new List<(Item Item, int Qty, decimal Price)>();

            // TicketItemSum is a BUCKET table: its unique index covers
            // (ticket, item, uom, unit_price, choice_price, discounts, vat, sc). Two lines for the
            // same dish at the same price collapse into one bucket with the quantities summed —
            // which is what the real TicketRecomputeService does. Picking the same item twice here
            // would therefore violate ux_ticket_item_sum_bucket, so each ticket gets DISTINCT items
            // and expresses repetition through Qty instead.
            var pickedItemIds = new HashSet<int>();
            for (int i = 0; i < itemCount; i++)
            {
                var item = itemList[rng.Next(itemList.Count)];
                if (!pickedItemIds.Add(item.Id))
                {
                    continue; // already on this ticket — its quantity already covers the repeat
                }

                int qty = rng.Next(1, 4);
                decimal price = item.Code switch
                {
                    "PHO_BO" => 100_000m,
                    "COM_GA" => 50_000m,
                    "BUN_CHA" => 70_000m,
                    "NEM_RAN" => 40_000m,
                    "TRA_DA" => 10_000m,
                    "COCA" => 25_000m,
                    "BIA_SAIGON" => 30_000m,
                    "CHE_BA_MAU" => 20_000m,
                    _ => 50_000m
                };
                ticketLines.Add((item, qty, price));
                subtotal += price * qty;
            }

            bool hasDiscount = rng.NextDouble() < 0.15; // 15% chance
            decimal scPercent = 5m;
            var pricedLines = ticketLines.Select(line =>
            {
                decimal lineSubtotal = line.Price * line.Qty;
                decimal lineDiscount = hasDiscount
                    ? Math.Round(lineSubtotal * 0.1m / 1000) * 1000
                    : 0m;
                decimal lineServiceCharge =
                    Math.Round(lineSubtotal * scPercent / 100 / 1000) * 1000;
                decimal lineVatItem = Math.Round(
                    (lineSubtotal - lineDiscount) * 0.08m,
                    0,
                    MidpointRounding.AwayFromZero);
                decimal lineTotal =
                    lineSubtotal - lineDiscount + lineServiceCharge + lineVatItem;
                return (
                    line.Item,
                    line.Qty,
                    line.Price,
                    LineSubtotal: lineSubtotal,
                    LineDiscount: lineDiscount,
                    LineServiceCharge: lineServiceCharge,
                    LineVatItem: lineVatItem,
                    LineTotal: lineTotal);
            }).ToList();

            decimal discountAmount = pricedLines.Sum(x => x.LineDiscount);
            decimal scAmount = pricedLines.Sum(x => x.LineServiceCharge);
            decimal vatAmount = pricedLines.Sum(x => x.LineVatItem);
            decimal total = pricedLines.Sum(x => x.LineTotal);

            ticket.Subtotal = subtotal;
            ticket.DiscountAmount = discountAmount;
            ticket.DiscountPercent = subtotal > 0 ? discountAmount / subtotal : 0m;
            ticket.ServiceChargePercent = scPercent;
            ticket.ServiceChargeAmount = scAmount;
            ticket.VatAmount = vatAmount;
            ticket.TotalAmount = total;
            ticket.PaidAmount = total;
            _ = db.Tickets.Add(ticket);
            await db.SaveChangesAsync(ct);

            // ── TicketItemSum + TicketInvoiceLine (R11: full snapshots) ──────
            int displayOrder = 0;
            var invoiceLines = new List<TicketInvoiceLine>();

            foreach (var pricedLine in pricedLines)
            {
                displayOrder++;
                Item item = pricedLine.Item;
                int qty = pricedLine.Qty;
                decimal price = pricedLine.Price;
                decimal lineSub = pricedLine.LineSubtotal;
                decimal lineDisc = pricedLine.LineDiscount;
                decimal lineSc = pricedLine.LineServiceCharge;
                decimal lineVat = pricedLine.LineVatItem;
                decimal lineTotal = pricedLine.LineTotal;

                string uomCode = item.BaseUom?.Code ?? "EA";
                string uomName = item.BaseUom?.Name ?? "Each";

                // R11: TicketItemSum — snapshot all denorm fields
                _ = db.TicketItemSums.Add(new TicketItemSum
                {
                    TicketId = ticket.Id,
                    ItemId = item.Id,
                    ItemCode = item.Code,
                    ItemName = item.Name,
                    UomId = item.BaseUomId,
                    UomCode = uomCode,
                    UomName = uomName,
                    UnitPrice = price,
                    LineDiscountPercent = hasDiscount ? 10m : 0m,
                    TicketDiscountPercent = ticket.DiscountPercent,
                    ChoicePricePerUnit = 0m,
                    VatPercent = 8m,
                    ServiceChargePercent = scPercent,
                    ServiceChargeVatPercent = 0m,
                    TotalQuantity = qty,
                    TotalLineSubtotal = lineSub,
                    TotalDiscount = lineDisc,
                    TotalServiceCharge = lineSc,
                    TotalVatItem = lineVat,
                    TotalVatSc = 0m,
                    TotalVat = lineVat,
                    TotalAmount = lineTotal,
                    MaxOrderItemId = 0,
                    DisplayOrder = displayOrder,
                    CreatedAt = now,
                    UpdatedAt = now
                });

                // R11: TicketInvoiceLine — snapshot all denorm fields
                invoiceLines.Add(new TicketInvoiceLine
                {
                    ItemId = item.Id,
                    ItemCode = item.Code,
                    ItemName = item.Name,
                    UomCode = uomCode,
                    UomName = uomName,
                    UnitPrice = price,
                    ChoicePricePerUnit = 0m,
                    Quantity = qty,
                    VatPercent = 8m,
                    ServiceChargePercent = scPercent,
                    ServiceChargeVatPercent = 0m,
                    LineDiscountPercent = hasDiscount ? 10m : 0m,
                    TicketDiscountPercent = ticket.DiscountPercent,
                    LineSubtotal = lineSub,
                    TotalDiscount = lineDisc,
                    ServiceChargeAmount = lineSc,
                    VatItemAmount = lineVat,
                    VatScAmount = 0m,
                    VatAmount = lineVat,
                    TotalAmount = lineTotal,
                    DisplayOrder = displayOrder,
                    CreatedAt = now
                });
            }

            // ── TicketInvoice (immutable snapshot at close time) ─────────────
            // R12: Per-row guard on TicketCode (1:1 with Ticket)
            var existingInvoice = await db.TicketInvoices.FirstOrDefaultAsync(
                x => x.TicketCode == ticketCode, ct);
            if (existingInvoice is null)
            {
                _ = db.TicketInvoices.Add(new TicketInvoice
                {
                    TicketId = ticket.Id,
                    TicketCode = ticket.Code,
                    CounterId = counter.Id,
                    AreaId = areaId,
                    ShiftId = shift.Id,
                    TableId = table?.Id ?? 0,
                    TableCode = table?.Code ?? "",
                    GuestCount = guests,
                    WaiterStaffId = waiterId,
                    WaiterName = waiter?.FullName,
                    ClosedByStaffId = cashier.Id,
                    ClosedByName = cashier.FullName,
                    Subtotal = subtotal,
                    DiscountAmount = discountAmount,
                    DiscountPercent = ticket.DiscountPercent,
                    ServiceChargeAmount = scAmount,
                    ServiceChargePercent = scPercent,
                    ServiceChargeVatPercent = 0m,
                    VatAmount = vatAmount,
                    TotalAmount = total,
                    PaidAmount = total,
                    OpenedAt = openTime,
                    ClosedAt = closeTime,
                    CreatedAt = now,
                    Lines = invoiceLines,
                    Tables =
                    [
                        new TicketInvoiceTable
                        {
                            TableId = table?.Id ?? 0,
                            TableCode = table?.Code ?? string.Empty,
                            IsPrimary = true
                        }
                    ]
                });
            }

            // ── TicketPaymentDetails (mix cash + QR) ─────────────────────────
            bool useBoth = total > 300_000 && payMethods.ContainsKey("CASH")
                           && payMethods.ContainsKey("QR") && rng.NextDouble() < 0.3;

            if (useBoth)
            {
                decimal cashAmt = Math.Round(total * 0.6m / 1000) * 1000;

                _ = db.TicketPaymentDetails.Add(new TicketPaymentDetail
                {
                    TicketId = ticket.Id,
                    PaymentMethodId = payMethods["CASH"].Id,
                    Amount = cashAmt,
                    Status = TicketPaymentStatus.Success,
                    ProcessedByStaffId = cashier.Id,
                    ProcessedAt = closeTime,
                    CreatedAt = now,
                    UpdatedAt = now
                });

                _ = db.TicketPaymentDetails.Add(new TicketPaymentDetail
                {
                    TicketId = ticket.Id,
                    PaymentMethodId = payMethods["QR"].Id,
                    Amount = total - cashAmt,
                    Status = TicketPaymentStatus.Success,
                    ProcessedByStaffId = cashier.Id,
                    ProcessedAt = closeTime,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }
            else
            {
                // Single payment method — prefer CASH (60%), fallback to QR
                string methodKey = payMethods.ContainsKey("CASH") && rng.NextDouble() < 0.6
                    ? "CASH"
                    : payMethods.ContainsKey("QR") ? "QR" : payMethods.Keys.First();

                _ = db.TicketPaymentDetails.Add(new TicketPaymentDetail
                {
                    TicketId = ticket.Id,
                    PaymentMethodId = payMethods[methodKey].Id,
                    Amount = total,
                    Status = TicketPaymentStatus.Success,
                    ProcessedByStaffId = cashier.Id,
                    ProcessedAt = closeTime,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }

            // ── Audit log (append-only) ─────────────────────────────────────
            _ = db.AuditLogs.Add(new AuditLog
            {
                EntityType = "Ticket",
                EntityId = ticket.Id,
                Action = "CLOSE",
                ActorStaffAccountId = cashier.Id,
                ActorFullName = cashier.FullName,
                Timestamp = closeTime,
                Summary = $"Đóng phiếu {ticket.Code} — {total:N0}đ"
            });
        }

        await db.SaveChangesAsync(ct);
    }
}
