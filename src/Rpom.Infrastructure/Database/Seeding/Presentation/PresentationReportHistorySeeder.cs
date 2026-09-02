using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Rpom.Application.Common;
using Rpom.Domain.Inventory;
using Rpom.Domain.Menu;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;

namespace Rpom.Infrastructure.Database.Seeding.Presentation;

/// <summary>
///     Creates deterministic July 2026 report snapshots without creating Order/OrderItem rows.
///     Consequently this history can drive revenue, item and ingredient reports but can never enter
///     either KDS queue or the ATC estimator. The five operational BN2 dishes are the only sellable
///     items used.
/// </summary>
public sealed class PresentationReportHistorySeeder(
    ApplicationDbContext db,
    ILogger<PresentationReportHistorySeeder> logger)
{
    private const string TicketPrefix = "RPT-202607-";
    private const string MovementMarker = "[PRESENTATION_REPORT_JULY_2026]";
    private const long AdvisoryLockKey = 2026081502L;

    private static readonly string[] OperationalItemCodes =
    [
        "KV_CHIEN_013", "KV_CHIEN_017", "MC_COM_037", "MC_PHO_057", "MC_PHO_063"
    ];

    public async Task SeedAsync(CancellationToken ct = default)
    {
        IExecutionStrategy strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);
            try
            {
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({AdvisoryLockKey})", ct);

                int existing = await db.Tickets.CountAsync(x => x.Code.StartsWith(TicketPrefix), ct);
                if (existing > 0)
                {
                    if (existing != 62)
                    {
                        throw new InvalidOperationException(
                            $"Presentation July report history is incomplete: expected 62 tickets, found {existing}.");
                    }

                    await transaction.CommitAsync(ct);
                    logger.LogInformation("Presentation July 2026 report history already exists; skipping.");
                    return;
                }

                var counter = await db.Counters.SingleOrDefaultAsync(x => x.Name == "Quầy Trung Tâm", ct)
                    ?? throw Missing("counter 'Quầy Trung Tâm'");
                var area = await db.Areas.SingleOrDefaultAsync(
                    x => x.CounterId == counter.Id && x.Name == "Sảnh chính", ct)
                    ?? throw Missing("area 'Sảnh chính'");
                var tables = await db.Tables
                    .Where(x => x.AreaId == area.Id && (x.Code == "T03" || x.Code == "T06"))
                    .OrderBy(x => x.Code)
                    .ToListAsync(ct);
                if (tables.Count != 2) throw Missing("tables T03 and T06");

                var shift = await db.Shifts.SingleOrDefaultAsync(x => x.Code == "MORN", ct)
                    ?? throw Missing("shift MORN");
                var cashier = await db.StaffAccounts.SingleOrDefaultAsync(x => x.Username == "cashier01", ct)
                    ?? throw Missing("staff cashier01");
                var waiter = await db.StaffAccounts.SingleOrDefaultAsync(x => x.Username == "order01", ct)
                    ?? throw Missing("staff order01");
                var paymentMethods = await db.PaymentMethods
                    .Where(x => x.IsActive && (x.Code == PaymentMethodCodes.Cash || x.Code == PaymentMethodCodes.Qr))
                    .ToDictionaryAsync(x => x.Code, ct);
                if (!paymentMethods.ContainsKey(PaymentMethodCodes.Cash)
                    || !paymentMethods.ContainsKey(PaymentMethodCodes.Qr))
                    throw Missing("active CASH and QR payment methods");

                var items = await db.Items
                    .Include(x => x.BaseUom)
                    .Include(x => x.KitchenStation)
                    .Where(x => OperationalItemCodes.Contains(x.Code))
                    .ToDictionaryAsync(x => x.Code, ct);
                if (items.Count != OperationalItemCodes.Length)
                    throw Missing("all five operational report items");
                if (items.Values.Any(x => x.KitchenStation?.Code != "BN2"
                                          || PresentationSeedCatalog.AtcItemIds.Contains(x.Id)))
                    throw new InvalidOperationException(
                        "Presentation July report history may use only non-ATC operational items routed to BN2.");

                var soldQuantities = OperationalItemCodes.ToDictionary(x => x, _ => 0m);
                for (int day = 1; day <= 31; day++)
                {
                    DateTime date = new(2026, 7, day, 0, 0, 0, DateTimeKind.Utc);
                    var drawer = new CashDrawerSession
                    {
                        CounterId = counter.Id,
                        ShiftId = shift.Id,
                        OpenedByStaffAccountId = cashier.Id,
                        OpenedAt = date.AddHours(6),
                        OpeningCash = 1_000_000m,
                        Status = CashDrawerStatus.Closed,
                        ClosedByStaffAccountId = cashier.Id,
                        ClosedAt = date.AddHours(14),
                        ActualClosingCash = 1_000_000m,
                        ExpectedClosingCash = 1_000_000m,
                        Variance = 0m,
                        Notes = $"{MovementMarker} ca báo cáo ngày {day:00}/07/2026",
                        CreatedAt = date.AddHours(6),
                        UpdatedAt = date.AddHours(14)
                    };
                    db.CashDrawerSessions.Add(drawer);
                    await db.SaveChangesAsync(ct);

                    decimal cashRevenue = 0m;
                    cashRevenue += await AddTicketAsync(
                        drawer, counter.Id, area.Id, tables[0], shift.Id, cashier, waiter,
                        day, 1,
                        [
                            (items["MC_PHO_057"], 1m + day % 3),
                            (items["KV_CHIEN_013"], 1m + day % 2)
                        ],
                        discounted: day % 5 == 0,
                        paymentMethods[day % 2 == 0 ? PaymentMethodCodes.Qr : PaymentMethodCodes.Cash],
                        soldQuantities, ct);

                    cashRevenue += await AddTicketAsync(
                        drawer, counter.Id, area.Id, tables[1], shift.Id, cashier, waiter,
                        day, 2,
                        [
                            (items["MC_COM_037"], 1m + day % 2),
                            (items["MC_PHO_063"], 1m),
                            (items["KV_CHIEN_017"], day % 3 == 0 ? 1m : 0m)
                        ],
                        discounted: day % 7 == 0,
                        paymentMethods[day % 2 == 0 ? PaymentMethodCodes.Cash : PaymentMethodCodes.Qr],
                        soldQuantities, ct);

                    drawer.ExpectedClosingCash += cashRevenue;
                    drawer.ActualClosingCash += cashRevenue;
                    await db.SaveChangesAsync(ct);
                }

                await AddNeutralIngredientHistoryAsync(items, soldQuantities, cashier.Id, ct);
                await transaction.CommitAsync(ct);
            }
            catch
            {
                await transaction.RollbackAsync(ct);
                throw;
            }
        });

        logger.LogInformation("Presentation July 2026 report history seeded: 31 days, 62 tickets.");
    }

    private async Task<decimal> AddTicketAsync(
        CashDrawerSession drawer,
        int counterId,
        int areaId,
        Domain.Restaurant.Table table,
        int shiftId,
        Domain.Access.StaffAccount cashier,
        Domain.Access.StaffAccount waiter,
        int day,
        int sequence,
        IReadOnlyList<(Item Item, decimal Quantity)> requestedLines,
        bool discounted,
        PaymentMethod paymentMethod,
        IDictionary<string, decimal> soldQuantities,
        CancellationToken ct)
    {
        var lines = requestedLines.Where(x => x.Quantity > 0).ToList();
        DateTime openedAt = new DateTime(2026, 7, day, 10 + sequence, 10, 0, DateTimeKind.Utc);
        DateTime closedAt = openedAt.AddMinutes(25 + day % 20);
        decimal discountPercent = discounted ? 10m : 0m;
        decimal subtotal = lines.Sum(x => Price(x.Item.Code) * x.Quantity);
        decimal discount = subtotal * discountPercent / 100m;
        decimal vat = (subtotal - discount) * 8m / 100m;
        decimal total = subtotal - discount + vat;
        string code = $"{TicketPrefix}{day:00}-{sequence:00}";

        var ticket = new Ticket
        {
            Code = code,
            TableId = table.Id,
            AreaId = areaId,
            CounterId = counterId,
            CashDrawerSessionId = drawer.Id,
            ShiftId = shiftId,
            GuestCount = (short)(sequence + 1 + day % 3),
            WaiterStaffId = waiter.Id,
            Status = TicketStatus.Closed,
            OpenedAt = openedAt,
            ClosedAt = closedAt,
            Subtotal = subtotal,
            DiscountPercent = discountPercent,
            DiscountAmount = discount,
            TicketDiscountTotal = discount,
            VatPercent = 8m,
            VatAmount = vat,
            TotalAmount = total,
            PaidAmount = total,
            Notes = $"{MovementMarker} dữ liệu báo cáo cố định",
            CreatedAt = openedAt,
            UpdatedAt = closedAt
        };
        db.Tickets.Add(ticket);
        await db.SaveChangesAsync(ct);

        var invoice = new TicketInvoice
        {
            TicketId = ticket.Id,
            TicketCode = ticket.Code,
            CounterId = counterId,
            AreaId = areaId,
            ShiftId = shiftId,
            TableId = table.Id,
            TableCode = table.Code,
            GuestCount = ticket.GuestCount,
            WaiterStaffId = waiter.Id,
            WaiterName = waiter.FullName,
            ClosedByStaffId = cashier.Id,
            ClosedByName = cashier.FullName,
            Subtotal = subtotal,
            DiscountAmount = discount,
            DiscountPercent = discountPercent,
            VatAmount = vat,
            TotalAmount = total,
            PaidAmount = total,
            OpenedAt = openedAt,
            ClosedAt = closedAt,
            CreatedAt = closedAt
        };
        invoice.Tables.Add(new TicketInvoiceTable
        {
            TableId = table.Id,
            TableCode = table.Code,
            IsPrimary = true
        });

        int displayOrder = 0;
        foreach ((Item item, decimal quantity) in lines)
        {
            displayOrder++;
            decimal unitPrice = Price(item.Code);
            decimal lineSubtotal = unitPrice * quantity;
            decimal lineDiscount = lineSubtotal * discountPercent / 100m;
            decimal lineVat = (lineSubtotal - lineDiscount) * 8m / 100m;
            decimal lineTotal = lineSubtotal - lineDiscount + lineVat;

            db.TicketItemSums.Add(new TicketItemSum
            {
                TicketId = ticket.Id,
                ItemId = item.Id,
                ItemCode = item.Code,
                ItemName = item.Name,
                UomId = item.BaseUomId,
                UomCode = item.BaseUom.Code,
                UomName = item.BaseUom.Name,
                UnitPrice = unitPrice,
                TicketDiscountPercent = discountPercent,
                VatPercent = 8m,
                TotalQuantity = quantity,
                TotalLineSubtotal = lineSubtotal,
                TotalDiscount = lineDiscount,
                TotalVatItem = lineVat,
                TotalVat = lineVat,
                TotalAmount = lineTotal,
                DisplayOrder = displayOrder,
                CreatedAt = closedAt,
                UpdatedAt = closedAt
            });

            invoice.Lines.Add(new TicketInvoiceLine
            {
                ItemId = item.Id,
                ItemCode = item.Code,
                ItemName = item.Name,
                UomCode = item.BaseUom.Code,
                UomName = item.BaseUom.Name,
                UnitPrice = unitPrice,
                Quantity = quantity,
                VatPercent = 8m,
                TicketDiscountPercent = discountPercent,
                LineSubtotal = lineSubtotal,
                TotalDiscount = lineDiscount,
                VatItemAmount = lineVat,
                VatAmount = lineVat,
                TotalAmount = lineTotal,
                DisplayOrder = displayOrder,
                CreatedAt = closedAt
            });
            soldQuantities[item.Code] += quantity;
        }

        db.TicketInvoices.Add(invoice);
        db.TicketPaymentDetails.Add(new TicketPaymentDetail
        {
            TicketId = ticket.Id,
            PaymentMethodId = paymentMethod.Id,
            Amount = total,
            Status = TicketPaymentStatus.Success,
            ProcessedAt = closedAt,
            ProcessedByStaffId = cashier.Id,
            TransactionRef = paymentMethod.Code == PaymentMethodCodes.Qr ? $"RPTQR-202607-{day:00}-{sequence:00}" : null,
            Notes = MovementMarker,
            CreatedAt = closedAt,
            UpdatedAt = closedAt
        });
        await db.SaveChangesAsync(ct);

        return paymentMethod.Code == PaymentMethodCodes.Cash ? total : 0m;
    }

    private async Task AddNeutralIngredientHistoryAsync(
        IReadOnlyDictionary<string, Item> items,
        IReadOnlyDictionary<string, decimal> soldQuantities,
        int staffId,
        CancellationToken ct)
    {
        int[] sellableIds = items.Values.Select(x => x.Id).ToArray();
        var bomLines = await db.BomLines
            .Include(x => x.MaterialItem)
            .Where(x => sellableIds.Contains(x.SellableItemId) && x.IsActive)
            .ToListAsync(ct);
        var conversions = await db.ItemUomConversions
            .Where(x => bomLines.Select(b => b.MaterialItemId).Contains(x.ItemId))
            .ToDictionaryAsync(x => (x.ItemId, x.UomId), x => x.FactorToBase, ct);
        var codeById = items.Values.ToDictionary(x => x.Id, x => x.Code);
        var consumption = new Dictionary<int, decimal>();

        foreach (var line in bomLines)
        {
            decimal factor = line.UomId == line.MaterialItem.BaseUomId
                ? 1m
                : conversions.GetValueOrDefault((line.MaterialItemId, line.UomId), 0m);
            if (factor <= 0m)
                throw new InvalidOperationException(
                    $"Missing UOM conversion for report BOM material {line.MaterialItemId}, UOM {line.UomId}.");
            decimal sold = soldQuantities[codeById[line.SellableItemId]];
            consumption[line.MaterialItemId] = consumption.GetValueOrDefault(line.MaterialItemId)
                                                  + sold * line.Quantity * factor;
        }

        int[] materialIds = consumption.Keys.ToArray();
        var currentStocks = await db.ItemStocks
            .Where(x => materialIds.Contains(x.ItemId))
            .ToDictionaryAsync(x => x.ItemId, x => x.CurrentQty, ct);
        if (currentStocks.Count != materialIds.Length)
            throw Missing("current stock for every July report ingredient");

        foreach ((int itemId, decimal consumed) in consumption.OrderBy(x => x.Key))
        {
            decimal current = currentStocks[itemId];
            db.StockMovements.Add(new StockMovement
            {
                ItemId = itemId,
                MovementType = StockMovementType.StockIn,
                QtyInBase = consumed,
                BalanceAfter = current + consumed,
                ReferenceType = StockMovementReferenceType.Manual,
                Reason = $"{MovementMarker} nhập kho phục vụ tháng 07/2026",
                CreatedByStaffId = staffId,
                // Giờ Việt Nam: báo cáo gom theo ngày VN, nên mốc phải là 12:00 trưa 01/07 tại quán.
                CreatedAt = VietnamTime.ToUtc(new DateOnly(2026, 7, 1), new TimeOnly(12, 0))
            });
        }
        await db.SaveChangesAsync(ct);

        foreach ((int itemId, decimal consumed) in consumption.OrderBy(x => x.Key))
        {
            db.StockMovements.Add(new StockMovement
            {
                ItemId = itemId,
                MovementType = StockMovementType.Deduct,
                QtyInBase = -consumed,
                BalanceAfter = currentStocks[itemId],
                ReferenceType = StockMovementReferenceType.Manual,
                Reason = $"{MovementMarker} tiêu hao theo 62 phiếu tháng 07/2026",
                CreatedByStaffId = staffId,
                // 21:00 tối 31/07 GIỜ VIỆT NAM. Để nguyên 21:00 UTC là 04:00 sáng 01/08 tại quán,
                // tức đã rơi ra ngoài tháng 7 khi báo cáo gom theo ngày VN.
                CreatedAt = VietnamTime.ToUtc(new DateOnly(2026, 7, 31), new TimeOnly(21, 0))
            });
        }
        await db.SaveChangesAsync(ct);
    }

    private static decimal Price(string itemCode) =>
        PresentationSeedCatalog.SellableItems.Single(x => x.Code == itemCode).Price;

    private static InvalidOperationException Missing(string value) =>
        new($"Presentation July report history requires {value}. Run PresentationBaseline first.");
}
