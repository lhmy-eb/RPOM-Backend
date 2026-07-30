using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;

namespace Rpom.Infrastructure.Database.Seeding.Demo;

/// <summary>
///     Extracts restaurant layout data from LookupSeeder into its own Demo seeder.
///     Covers: Counters, Areas, Tables, KitchenStations, Shifts, Uoms, CancellationReasons.
///     V3 FIX: Shifts trimmed to 3 non-overlapping shifts only (MORN, AFTER, NIGHT).
///     R12: Per-row idempotency via FirstOrDefaultAsync on natural key.
/// </summary>
public sealed class DemoRestaurantSeeder(IServiceScopeFactory serviceScopeFactory)
{
    public async Task SeedAsync(CancellationToken ct = default)
    {
        using IServiceScope scope = serviceScopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();
        DateTime now = clock.UtcNow;

        await SeedShiftsAsync(db, now, ct);
        await SeedShiftsAsync(db, now, ct);
        await SeedCountersAsync(db, now, ct);
        await SeedAreasAsync(db, now, ct);
        await SeedTablesAsync(db, now, ct);
        await SeedKitchenStationsAsync(db, now, ct);
        await SeedUomsAsync(db, now, ct);
        await SeedCancellationReasonsAsync(db, now, ct);
    }

    /// <summary>
    ///     3 non-overlapping shifts: MORN 06:00-14:00, AFTER 14:00-22:00, NIGHT 22:00-06:00 (next day).
    ///     V3 FIX: CA_SANG and CA_CHIEU removed — they overlapped with MORN/AFTER.
    /// </summary>
    private async Task SeedShiftsAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        var shifts = new (string Code, string Name, TimeOnly Begin, TimeOnly End, bool IsNextDay)[]
        {
            ("MORN", "Ca Sáng", new TimeOnly(6, 0), new TimeOnly(14, 0), false),
            ("AFTER", "Ca Chiều", new TimeOnly(14, 0), new TimeOnly(22, 0), false),
            ("NIGHT", "Ca Đêm", new TimeOnly(22, 0), new TimeOnly(6, 0), true)
        };

        foreach (var s in shifts)
        {
            var existing = await db.Shifts.FirstOrDefaultAsync(x => x.Code == s.Code, ct);
            if (existing is not null)
            {
                continue;
            }

            db.Shifts.Add(new Shift
            {
                Code = s.Code,
                Name = s.Name,
                BeginTime = s.Begin,
                EndTime = s.End,
                IsNextDay = s.IsNextDay,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    ///     Single counter: "Quầy Trung Tâm".
    /// </summary>
    private async Task SeedCountersAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        var existing = await db.Counters.FirstOrDefaultAsync(x => x.Name == "Quầy Trung Tâm", ct);
        if (existing is not null)
        {
            return;
        }

        db.Counters.Add(new Counter
        {
            Name = "Quầy Trung Tâm",
            Note = "Quầy mặc định seed bởi DemoRestaurantSeeder",
            DisplayOrder = 0,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        });

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    ///     2 areas under the central counter. VIP area has 5% service charge + 8% VAT on SC.
    ///     ServiceChargePercent / ServiceChargeVatPercent in [0, 100].
    /// </summary>
    private async Task SeedAreasAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        var counter = await db.Counters.FirstOrDefaultAsync(x => x.Name == "Quầy Trung Tâm", ct);
        if (counter is null)
        {
            return;
        }

        var areas = new (string Name, string? Desc, short Order, decimal SC, decimal SCVat)[]
        {
            ("Sảnh chính", "Khu vực bàn thường ở tầng 1", 1, 0m, 0m),
            ("Khu VIP", "Phụ thu 5% phục vụ + 8% VAT trên phí", 2, 5m, 8m)
        };

        foreach (var a in areas)
        {
            var existing = await db.Areas.FirstOrDefaultAsync(
                x => x.CounterId == counter.Id && x.Name == a.Name, ct);
            if (existing is not null)
            {
                continue;
            }

            db.Areas.Add(new Area
            {
                CounterId = counter.Id,
                Name = a.Name,
                Description = a.Desc,
                DisplayOrder = a.Order,
                ServiceChargePercent = a.SC,
                ServiceChargeVatPercent = a.SCVat,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    ///     5 tables: T01-T03 in Sảnh chính, VIP1-VIP2 in Khu VIP.
    ///     Natural key: (AreaId, Code) — Code is unique within an Area.
    /// </summary>
    private async Task SeedTablesAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        var areas = await db.Areas.OrderBy(x => x.DisplayOrder).ToListAsync(ct);
        if (areas.Count == 0)
        {
            return;
        }

        var sanh = areas[0];
        var vip = areas.Count > 1 ? areas[1] : areas[0];

        var tables = new (int AreaId, string Code, int Seats, string? Desc)[]
        {
            (sanh.Id, "T01", 4, "Bàn cạnh cửa sổ"),
            (sanh.Id, "T02", 4, null),
            (sanh.Id, "T03", 6, "Bàn dài 6 chỗ"),
            (vip.Id, "VIP1", 8, "VIP cửa kính"),
            (vip.Id, "VIP2", 10, null)
        };

        foreach (var t in tables)
        {
            var existing = await db.Tables.FirstOrDefaultAsync(
                x => x.AreaId == t.AreaId && x.Code == t.Code, ct);
            if (existing is not null)
            {
                continue;
            }

            db.Tables.Add(new Table
            {
                AreaId = t.AreaId,
                Code = t.Code,
                SeatCount = t.Seats,
                Description = t.Desc,
                Status = TableStatus.Available,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    ///     2 kitchen stations: Bếp Nóng (BN), Bếp Lạnh (BL).
    /// </summary>
    private async Task SeedKitchenStationsAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        var stations = new (string Code, string Name, short Order)[]
        {
            ("BN", "Bếp Nóng", 0),
            ("BL", "Bếp Lạnh", 1)
        };

        foreach (var s in stations)
        {
            var existing = await db.KitchenStations.FirstOrDefaultAsync(x => x.Code == s.Code, ct);
            if (existing is not null)
            {
                continue;
            }

            db.KitchenStations.Add(new KitchenStation
            {
                Code = s.Code,
                Name = s.Name,
                DisplayOrder = s.Order,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    ///     12 Vietnamese restaurant UoMs (phan, to, dia, chai, lon, ly, con, suat, kg, g, l, ml).
    /// </summary>
    private async Task SeedUomsAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        var rows = new (string Code, string Name, string? Description)[]
        {
            ("phan", "Phần", "Đơn vị bán theo phần (1 phần cơm, 1 phần combo)"),
            ("to", "Tô", "Đơn vị bán theo tô / bát"),
            ("dia", "Đĩa", "Đơn vị bán theo đĩa"),
            ("chai", "Chai", "Đơn vị bán theo chai (nước ngọt, rượu, ...)"),
            ("lon", "Lon", "Đơn vị bán theo lon"),
            ("ly", "Ly", "Đơn vị bán theo ly / cốc"),
            ("con", "Con", "Đơn vị bán theo con (cua, ghẹ, cá nguyên con)"),
            ("suat", "Suất", "Đơn vị bán theo suất (combo, set menu)"),
            ("kg", "Kilogam", "Đơn vị khối lượng — gạo, thịt, hải sản tươi"),
            ("g", "Gam", "Đơn vị khối lượng nhỏ — gia vị, rau"),
            ("l", "Lít", "Đơn vị thể tích — bia hơi, nước"),
            ("ml", "Mililit", "Đơn vị thể tích nhỏ — gia vị nước, rượu hộp")
        };

        foreach (var u in rows)
        {
            var existing = await db.Uoms.FirstOrDefaultAsync(
                x => x.Code.ToLower() == u.Code.ToLower(), ct);
            if (existing is not null)
            {
                continue;
            }

            db.Uoms.Add(new Uom
            {
                Code = u.Code,
                Name = u.Name,
                Description = u.Description,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    ///     7 cancellation reasons shared across OrderItem cancel/refund and Ticket cancel.
    /// </summary>
    private async Task SeedCancellationReasonsAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        var reasons = new (string Code, string Name, short Order)[]
        {
            ("CUS_CHANGE_MIND", "Khách đổi ý", 1),
            ("OUT_OF_STOCK", "Hết hàng", 2),
            ("WRONG_DISH", "Lên sai món", 3),
            ("FOREIGN_OBJECT", "Có dị vật", 4),
            ("QUALITY", "Chất lượng không đạt", 5),
            ("OTHER", "Lý do khác", 6),
            ("MERGE", "Gộp hoá đơn", 7)
        };

        foreach (var r in reasons)
        {
            var existing = await db.CancellationReasons.FirstOrDefaultAsync(x => x.Code == r.Code, ct);
            if (existing is not null)
            {
                continue;
            }

            db.CancellationReasons.Add(new CancellationReason
            {
                Code = r.Code,
                Name = r.Name,
                DisplayOrder = r.Order,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        await db.SaveChangesAsync(ct);
    }
}
