using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Common;
using Rpom.Domain.Inventory;
using Rpom.Domain.Menu;
using Rpom.Domain.Reservation;
using Rpom.Domain.Sales;

namespace Rpom.Infrastructure.Ai;

/// <summary>
///     Read-only tool belt behind the lock-suggestion advisor (spec §4). Every method is
///     defensive on empty/missing data — it returns an empty array/object shape, never throws,
///     so a partial demo DB never breaks the tool loop. Demand/sales queries read
///     <c>TicketItemSums</c> (billing truth) joined to <c>Ticket.OpenedAt</c>, never
///     <c>OrderItems</c> — the same lesson already baked into the OR pipeline
///     (RunLockSuggestionPipeline.cs) because OrderItems is empty on demo databases.
/// </summary>
internal sealed class LockSuggestionTools(IDbContext db, IDateTimeProvider clock) : ILockSuggestionTools
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public async Task<string> GetCurrentSituationAsync(CancellationToken ct)
    {
        DateTime now = clock.UtcNow;

        var shifts = await db.Shifts.Where(s => s.IsActive)
            .Select(s => new { s.Code, s.Name, s.BeginTime, s.EndTime, s.IsNextDay })
            .ToListAsync(ct);

        object? shiftInfo = null;
        double? hoursLeft = null;
        DateTime? shiftStart = null;
        // Shift.BeginTime/EndTime là giờ treo tường Việt Nam, nên phải so với giờ VN của `now`.
        // So thẳng với giờ UTC là lệch 7 tiếng và nhận sai ca gần như cả ngày.
        DateOnly localDate = VietnamTime.DateOf(now);
        var currentTime = VietnamTime.TimeOf(now);
        foreach (var s in shifts)
        {
            bool inShift = s.IsNextDay ? currentTime >= s.BeginTime || currentTime < s.EndTime
                                        : currentTime >= s.BeginTime && currentTime < s.EndTime;
            if (!inShift) continue;

            // Ca đêm (IsNextDay) có đuôi rơi sang ngày lịch SAU BeginTime, còn phần đầu (trước nửa
            // đêm) vẫn thuộc "hôm nay". Dựng theo ngày VN rồi mới đổi về mốc UTC để so với `now`
            // và để lọc dữ liệu (mọi timestamp trong DB đều là UTC).
            DateOnly startDate = localDate, endDate = localDate;
            if (s.IsNextDay)
            {
                if (currentTime < s.EndTime) startDate = startDate.AddDays(-1); // post-midnight tail
                else endDate = endDate.AddDays(1); // pre-midnight head
            }
            DateTime start = VietnamTime.ToUtc(startDate, s.BeginTime);
            DateTime end = VietnamTime.ToUtc(endDate, s.EndTime);

            shiftStart = start;
            hoursLeft = Math.Round((end - now).TotalHours, 2);
            shiftInfo = new
            {
                code = s.Code, name = s.Name,
                beginTime = s.BeginTime.ToString("HH:mm"), endTime = s.EndTime.ToString("HH:mm"),
                isNextDay = s.IsNextDay,
            };
            break;
        }

        // Today's pace since shift start (or midnight, if no active shift matched).
        DateTime windowStart = shiftStart ?? VietnamTime.StartOfDayUtc(localDate);
        TimeSpan elapsed = now - windowStart;

        var today = await db.TicketItemSums
            .Where(t => t.Ticket.OpenedAt >= windowStart && t.Ticket.OpenedAt <= now)
            .GroupBy(_ => 1)
            .Select(g => new { Revenue = g.Sum(x => x.TotalAmount), Orders = g.Select(x => x.TicketId).Distinct().Count() })
            .FirstOrDefaultAsync(ct);

        // Baseline: same weekday, same elapsed window, averaged over the prior 4 weeks.
        var baselineSamples = new List<(decimal Revenue, int Orders)>();
        for (int w = 1; w <= 4; w++)
        {
            DateTime baseStart = windowStart.AddDays(-7 * w);
            DateTime baseEnd = baseStart.Add(elapsed);
            var sample = await db.TicketItemSums
                .Where(t => t.Ticket.OpenedAt >= baseStart && t.Ticket.OpenedAt <= baseEnd)
                .GroupBy(_ => 1)
                .Select(g => new { Revenue = g.Sum(x => x.TotalAmount), Orders = g.Select(x => x.TicketId).Distinct().Count() })
                .FirstOrDefaultAsync(ct);
            baselineSamples.Add((sample?.Revenue ?? 0m, sample?.Orders ?? 0));
        }

        decimal baselineRevenue = baselineSamples.Count > 0 ? baselineSamples.Average(x => x.Revenue) : 0m;
        double baselineOrders = baselineSamples.Count > 0 ? baselineSamples.Average(x => x.Orders) : 0d;
        decimal? paceVsBaselinePercent = baselineRevenue > 0m
            ? Math.Round(((today?.Revenue ?? 0m) - baselineRevenue) / baselineRevenue * 100m, 1)
            : null;

        // Committed PENDING demand, expanded through BOM (production-only concept — 0 on demo).
        var pendingDemand = await db.OrderItems
            .Where(o => o.Status == OrderItemStatus.Pending)
            .Join(db.BomLines.Where(b => b.IsActive), o => o.ItemId, b => b.SellableItemId,
                (o, b) => new { b.MaterialItemId, Qty = o.Quantity * b.Quantity })
            .GroupBy(x => x.MaterialItemId)
            .Select(g => new { IngredientId = g.Key, Qty = g.Sum(x => x.Qty) })
            .ToListAsync(ct);

        var payload = new
        {
            now,
            shift = shiftInfo,
            hoursLeftInShift = hoursLeft,
            todayRevenue = today?.Revenue ?? 0m,
            todayOrderCount = today?.Orders ?? 0,
            baselineRevenue = Math.Round(baselineRevenue, 0),
            baselineOrderCount = Math.Round(baselineOrders, 1),
            paceVsBaselinePercent,
            pendingDemand = pendingDemand.Select(p => new { p.IngredientId, qty = Math.Round(p.Qty, 3) }),
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public async Task<string> GetRestaurantContextAsync(CancellationToken ct)
    {
        string? content = await db.AiRestaurantContexts
            .Where(c => c.IsActive)
            .OrderByDescending(c => c.UpdatedAt).ThenByDescending(c => c.Id)
            .Select(c => c.Content)
            .FirstOrDefaultAsync(ct);
        return JsonSerializer.Serialize(new { content }, JsonOptions);
    }

    public async Task<string> GetUpcomingReservationsAsync(int hours, CancellationToken ct)
    {
        DateTime now = clock.UtcNow;
        DateTime until = now.AddHours(Math.Max(hours, 0));

        var rows = await db.Reservations
            .Where(r => r.Status == ReservationStatus.Booked && r.TargetTime >= now && r.TargetTime <= until)
            .OrderBy(r => r.TargetTime)
            .Select(r => new
            {
                r.TargetTime,
                r.GuestCount,
                AreaNames = r.ReservationTables.Select(rt => rt.Table.Area.Name).Distinct().ToList(),
            })
            .ToListAsync(ct);

        var payload = rows.Select(r => new
        {
            targetTime = r.TargetTime,
            guestCount = r.GuestCount,
            areaNames = r.AreaNames,
        });
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public async Task<string> GetIngredientHistoryAsync(int ingredientId, int days, CancellationToken ct)
    {
        DateTime now = clock.UtcNow;
        DateTime since = now.AddDays(-Math.Max(days, 1));

        var movements = await db.StockMovements
            .Where(m => m.ItemId == ingredientId && m.MovementType == StockMovementType.Deduct && m.CreatedAt >= since)
            .Select(m => new { m.CreatedAt, Qty = -m.QtyInBase }) // DEDUCT is negative; report as positive usage
            .ToListAsync(ct);

        // Giờ và thứ ở đây là NHÃN đọc được, đi thẳng vào prompt của mô hình. Gom theo UTC thì "hour
        // 12" nghĩa là 19h tối giờ VN, và mô hình sẽ hiểu sai thành giữa trưa. Quy về giờ VN trước.
        var local = movements
            .Select(m => new { At = VietnamTime.Local(m.CreatedAt), m.Qty })
            .ToList();

        var byHour = local.GroupBy(m => m.At.Hour)
            .Select(g => new
            {
                hour = g.Key,
                avgQty = Math.Round(g.Sum(x => x.Qty) / g.Select(x => x.At.Date).Distinct().Count(), 3),
                sampleDays = g.Select(x => x.At.Date).Distinct().Count(),
            })
            .OrderBy(x => x.hour)
            .ToList();

        var byWeekday = local.GroupBy(m => m.At.DayOfWeek)
            .Select(g => new
            {
                weekday = g.Key.ToString(),
                avgQty = Math.Round(g.Sum(x => x.Qty) / g.Select(x => x.At.Date).Distinct().Count(), 3),
                sampleDays = g.Select(x => x.At.Date).Distinct().Count(),
            })
            .OrderBy(x => x.weekday)
            .ToList();

        int historyDaysAvailable = local.Select(m => m.At.Date).Distinct().Count();

        var stock = await db.ItemStocks
            .Where(s => s.ItemId == ingredientId)
            .Select(s => new { s.CurrentQty })
            .FirstOrDefaultAsync(ct);
        decimal? threshold = await db.Items.Where(i => i.Id == ingredientId)
            .Select(i => i.LowStockThreshold).FirstOrDefaultAsync(ct);
        decimal currentQty = stock?.CurrentQty ?? 0m;
        decimal usableQty = currentQty - (threshold ?? 0m);

        var payload = new
        {
            ingredientId,
            historyDaysAvailable,
            byHourOfDay = byHour,
            byWeekday,
            currentQty,
            threshold,
            usableQty,
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public async Task<string> GetDishDetailsAsync(IReadOnlyList<int> itemIds, CancellationToken ct)
    {
        if (itemIds.Count == 0) return JsonSerializer.Serialize(Array.Empty<object>(), JsonOptions);

        DateTime now = clock.UtcNow;
        var ids = itemIds.Distinct().ToList();

        var names = await db.Items.Where(i => ids.Contains(i.Id))
            .Select(i => new { i.Id, i.Name, i.Code }).ToListAsync(ct);

        var avgPrices = await db.TicketItemSums
            .Where(t => ids.Contains(t.ItemId) && t.Ticket.OpenedAt >= now.AddDays(-30) && t.UnitPrice > 0)
            .GroupBy(t => t.ItemId)
            .Select(g => new { g.Key, Avg = g.Average(t => t.UnitPrice) })
            .ToDictionaryAsync(x => x.Key, x => x.Avg, ct);

        var bomLines = await db.BomLines
            .Where(b => b.IsActive && ids.Contains(b.SellableItemId))
            .Select(b => new { b.SellableItemId, b.MaterialItemId, MaterialName = b.MaterialItem.Name, b.Quantity })
            .ToListAsync(ct);
        var bomByDish = bomLines.GroupBy(b => b.SellableItemId)
            .ToDictionary(g => g.Key, g => g.Select(b => new { b.MaterialItemId, b.MaterialName, qty = b.Quantity }).ToList());

        var setMenuLinks = await db.SetMenuDetails
            .Where(d => d.DetailType == SetMenuDetailType.Component && d.ComponentItemId != null
                        && ids.Contains(d.ComponentItemId.Value))
            .Select(d => new { ComponentItemId = d.ComponentItemId!.Value, d.SetMenuItemId, SetMenuName = d.SetMenu.Item.Name })
            .ToListAsync(ct);
        var setMenusByDish = setMenuLinks.GroupBy(l => l.ComponentItemId)
            .ToDictionary(g => g.Key, g => g.Select(l => new { l.SetMenuItemId, name = l.SetMenuName }).ToList());

        var lockedItemIds = (await db.ItemAreaLocks.Where(l => ids.Contains(l.ItemId))
            .Select(l => l.ItemId).ToListAsync(ct)).ToHashSet();

        var payload = names.Select(n => new
        {
            itemId = n.Id,
            code = n.Code,
            name = n.Name,
            avgPrice30d = avgPrices.GetValueOrDefault(n.Id, 0m),
            bom = bomByDish.GetValueOrDefault(n.Id, []),
            partOfSetMenus = setMenusByDish.GetValueOrDefault(n.Id, []),
            isCurrentlyLocked = lockedItemIds.Contains(n.Id),
        });
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public async Task<string> GetAlternativeDishesAsync(int ingredientId, CancellationToken ct)
    {
        DateTime now = clock.UtcNow;

        string? hbPath = await db.Categories
            .Where(c => c.Code == CategoryCodes.HangBan).Select(c => c.Path)
            .FirstOrDefaultAsync(ct);
        if (hbPath is null) return JsonSerializer.Serialize(Array.Empty<object>(), JsonOptions);

        var usesIngredient = db.BomLines.Where(b => b.IsActive && b.MaterialItemId == ingredientId)
            .Select(b => b.SellableItemId);

        var candidateIds = await db.Items
            .Where(i => i.IsActive
                        && i.ItemCategories.Any(ic => ic.IsMain && ic.Category.Path.StartsWith(hbPath))
                        && !usesIngredient.Contains(i.Id))
            .Select(i => i.Id)
            .ToListAsync(ct);
        if (candidateIds.Count == 0) return JsonSerializer.Serialize(Array.Empty<object>(), JsonOptions);

        var sales = await db.TicketItemSums
            .Where(t => candidateIds.Contains(t.ItemId) && t.Ticket.OpenedAt >= now.AddDays(-30))
            .GroupBy(t => new { t.ItemId, t.ItemName })
            .Select(g => new { g.Key.ItemId, g.Key.ItemName, Qty = g.Sum(x => x.TotalQuantity) })
            .Where(x => x.Qty > 0)
            .OrderByDescending(x => x.Qty)
            .Take(5)
            .ToListAsync(ct);

        var payload = sales.Select(s => new { itemId = s.ItemId, name = s.ItemName, sales30d = s.Qty });
        return JsonSerializer.Serialize(payload, JsonOptions);
    }
}
