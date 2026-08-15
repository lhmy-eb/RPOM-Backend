using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;

namespace Rpom.Infrastructure.Database.Seeding.Presentation;

/// <summary>Seeds create-once restaurant topology and operational lookup rows.</summary>
public sealed class PresentationRestaurantSeeder(
    ApplicationDbContext db,
    IDateTimeProvider clock)
{
    public async Task SeedAsync(CancellationToken ct = default)
    {
        DateTime now = clock.UtcNow;

        await SeedShiftsAsync(now, ct);
        await SeedUomsAsync(now, ct);
        await SeedStationsAsync(now, ct);
        await SeedCountersAreasAndTablesAsync(now, ct);
        await SeedCancellationReasonsAsync(now, ct);
        await SeedPosTerminalsAsync(now, ct);
    }

    private async Task SeedShiftsAsync(DateTime now, CancellationToken ct)
    {
        var specs = new (string Code, string Name, TimeOnly Begin, TimeOnly End, bool NextDay)[]
        {
            ("MORN", "Ca Sáng", new TimeOnly(6, 0), new TimeOnly(14, 0), false),
            ("AFTER", "Ca Chiều", new TimeOnly(14, 0), new TimeOnly(22, 0), false),
            ("NIGHT", "Ca Đêm", new TimeOnly(22, 0), new TimeOnly(6, 0), true)
        };

        foreach (var spec in specs)
        {
            Shift? row = await db.Shifts.SingleOrDefaultAsync(x => x.Code == spec.Code, ct);
            if (row is null)
            {
                db.Shifts.Add(new Shift
                {
                    Code = spec.Code,
                    Name = spec.Name,
                    BeginTime = spec.Begin,
                    EndTime = spec.End,
                    IsNextDay = spec.NextDay,
                    IsActive = true,
                    CreatedAt = now,
                    UpdatedAt = now
                });
                continue;
            }

            PresentationSeedGuard.Equal(row.Name, spec.Name, nameof(Shift), spec.Code, nameof(row.Name));
            PresentationSeedGuard.Equal(row.BeginTime, spec.Begin, nameof(Shift), spec.Code, nameof(row.BeginTime));
            PresentationSeedGuard.Equal(row.EndTime, spec.End, nameof(Shift), spec.Code, nameof(row.EndTime));
            PresentationSeedGuard.Equal(row.IsNextDay, spec.NextDay, nameof(Shift), spec.Code, nameof(row.IsNextDay));
            PresentationSeedGuard.Equal(row.IsActive, true, nameof(Shift), spec.Code, nameof(row.IsActive));
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task SeedUomsAsync(DateTime now, CancellationToken ct)
    {
        var specs = new (string Code, string Name, string Description)[]
        {
            ("phan", "Phần", "Đơn vị bán theo phần"),
            ("to", "Tô", "Đơn vị bán theo tô"),
            ("dia", "Đĩa", "Đơn vị bán theo đĩa"),
            ("chai", "Chai", "Đơn vị bán theo chai"),
            ("lon", "Lon", "Đơn vị bán theo lon"),
            ("ly", "Ly", "Đơn vị bán theo ly"),
            ("con", "Con", "Đơn vị bán theo con"),
            ("suat", "Suất", "Đơn vị bán theo suất"),
            ("qua", "Quả", "Đơn vị nguyên liệu theo quả"),
            ("kg", "Kilogam", "Đơn vị khối lượng cơ bản"),
            ("g", "Gam", "Đơn vị khối lượng quy đổi"),
            ("l", "Lít", "Đơn vị thể tích cơ bản"),
            ("ml", "Mililit", "Đơn vị thể tích quy đổi")
        };

        foreach (var spec in specs)
        {
            Uom? row = await db.Uoms.SingleOrDefaultAsync(x => x.Code == spec.Code, ct);
            if (row is null)
            {
                db.Uoms.Add(new Uom
                {
                    Code = spec.Code,
                    Name = spec.Name,
                    Description = spec.Description,
                    IsActive = true,
                    CreatedAt = now,
                    UpdatedAt = now
                });
                continue;
            }

            PresentationSeedGuard.Equal(row.Name, spec.Name, nameof(Uom), spec.Code, nameof(row.Name));
            PresentationSeedGuard.Equal(row.IsActive, true, nameof(Uom), spec.Code, nameof(row.IsActive));
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task SeedStationsAsync(DateTime now, CancellationToken ct)
    {
        foreach (PresentationSeedCatalog.StationSpec spec in PresentationSeedCatalog.Stations)
        {
            KitchenStation? row = await db.KitchenStations.SingleOrDefaultAsync(x => x.Code == spec.Code, ct);
            if (row is null)
            {
                db.KitchenStations.Add(new KitchenStation
                {
                    Code = spec.Code,
                    Name = spec.Name,
                    Description = spec.Description,
                    DisplayOrder = spec.DisplayOrder,
                    IsActive = true,
                    CreatedAt = now,
                    UpdatedAt = now
                });
                continue;
            }

            PresentationSeedGuard.Equal(row.Name, spec.Name, nameof(KitchenStation), spec.Code, nameof(row.Name));
            PresentationSeedGuard.Equal(row.Description, spec.Description, nameof(KitchenStation), spec.Code, nameof(row.Description));
            PresentationSeedGuard.Equal(row.DisplayOrder, spec.DisplayOrder, nameof(KitchenStation), spec.Code, nameof(row.DisplayOrder));
            PresentationSeedGuard.Equal(row.IsActive, true, nameof(KitchenStation), spec.Code, nameof(row.IsActive));
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task SeedCountersAreasAndTablesAsync(DateTime now, CancellationToken ct)
    {
        foreach (PresentationSeedCatalog.CounterSpec counterSpec in PresentationSeedCatalog.Counters)
        {
            Counter? counter = await db.Counters.SingleOrDefaultAsync(x => x.Name == counterSpec.Name, ct);
            if (counter is null)
            {
                counter = new Counter
                {
                    Name = counterSpec.Name,
                    Note = counterSpec.Note,
                    DisplayOrder = counterSpec.DisplayOrder,
                    IsActive = true,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                db.Counters.Add(counter);
                await db.SaveChangesAsync(ct);
            }
            else
            {
                PresentationSeedGuard.Equal(counter.Note, counterSpec.Note, nameof(Counter), counterSpec.Name, nameof(counter.Note));
                PresentationSeedGuard.Equal(counter.DisplayOrder, counterSpec.DisplayOrder, nameof(Counter), counterSpec.Name, nameof(counter.DisplayOrder));
                PresentationSeedGuard.Equal(counter.IsActive, true, nameof(Counter), counterSpec.Name, nameof(counter.IsActive));
            }

            foreach (PresentationSeedCatalog.AreaSpec areaSpec in counterSpec.Areas)
            {
                Area? area = await db.Areas.SingleOrDefaultAsync(
                    x => x.CounterId == counter.Id && x.Name == areaSpec.Name, ct);
                if (area is null)
                {
                    area = new Area
                    {
                        CounterId = counter.Id,
                        Name = areaSpec.Name,
                        Description = areaSpec.Description,
                        DisplayOrder = areaSpec.DisplayOrder,
                        ServiceChargePercent = areaSpec.ServiceChargePercent,
                        ServiceChargeVatPercent = areaSpec.ServiceChargeVatPercent,
                        IsActive = true,
                        CreatedAt = now,
                        UpdatedAt = now
                    };
                    db.Areas.Add(area);
                    await db.SaveChangesAsync(ct);
                }
                else
                {
                    string key = $"{counterSpec.Name}/{areaSpec.Name}";
                    PresentationSeedGuard.Equal(area.Description, areaSpec.Description, nameof(Area), key, nameof(area.Description));
                    PresentationSeedGuard.Equal(area.DisplayOrder, areaSpec.DisplayOrder, nameof(Area), key, nameof(area.DisplayOrder));
                    PresentationSeedGuard.Equal(area.ServiceChargePercent, areaSpec.ServiceChargePercent, nameof(Area), key, nameof(area.ServiceChargePercent));
                    PresentationSeedGuard.Equal(area.ServiceChargeVatPercent, areaSpec.ServiceChargeVatPercent, nameof(Area), key, nameof(area.ServiceChargeVatPercent));
                    PresentationSeedGuard.Equal(area.IsActive, true, nameof(Area), key, nameof(area.IsActive));
                }

                foreach (PresentationSeedCatalog.TableSpec tableSpec in areaSpec.Tables)
                {
                    Table? table = await db.Tables.SingleOrDefaultAsync(
                        x => x.AreaId == area.Id && x.Code == tableSpec.Code, ct);
                    if (table is null)
                    {
                        db.Tables.Add(new Table
                        {
                            AreaId = area.Id,
                            Code = tableSpec.Code,
                            SeatCount = tableSpec.SeatCount,
                            Status = TableStatus.Available,
                            IsActive = true,
                            CreatedAt = now,
                            UpdatedAt = now
                        });
                        continue;
                    }

                    string key = $"{counterSpec.Name}/{areaSpec.Name}/{tableSpec.Code}";
                    PresentationSeedGuard.Equal(table.SeatCount, tableSpec.SeatCount, nameof(Table), key, nameof(table.SeatCount));
                    PresentationSeedGuard.Equal(table.Status, TableStatus.Available, nameof(Table), key, nameof(table.Status));
                    PresentationSeedGuard.Equal(table.IsActive, true, nameof(Table), key, nameof(table.IsActive));
                }

                await db.SaveChangesAsync(ct);
            }
        }
    }

    private async Task SeedCancellationReasonsAsync(DateTime now, CancellationToken ct)
    {
        var specs = new (string Code, string Name, short Order)[]
        {
            ("CUS_CHANGE_MIND", "Khách thay đổi nhu cầu", 1),
            ("OUT_OF_STOCK", "Hết nguyên liệu", 2),
            ("WRONG_DISH", "Gọi nhầm món", 3),
            ("FOREIGN_OBJECT", "Món có dị vật", 4),
            ("QUALITY", "Chất lượng không đạt", 5),
            ("OTHER", "Lý do khác", 6),
            ("MERGE", "Hệ thống ghép phiếu", 7)
        };

        foreach (var spec in specs)
        {
            CancellationReason? row = await db.CancellationReasons
                .SingleOrDefaultAsync(x => x.Code == spec.Code, ct);
            if (row is null)
            {
                db.CancellationReasons.Add(new CancellationReason
                {
                    Code = spec.Code,
                    Name = spec.Name,
                    DisplayOrder = spec.Order,
                    IsActive = true,
                    CreatedAt = now,
                    UpdatedAt = now
                });
                continue;
            }

            PresentationSeedGuard.Equal(row.Name, spec.Name, nameof(CancellationReason), spec.Code, nameof(row.Name));
            PresentationSeedGuard.Equal(row.DisplayOrder, spec.Order, nameof(CancellationReason), spec.Code, nameof(row.DisplayOrder));
            PresentationSeedGuard.Equal(row.IsActive, true, nameof(CancellationReason), spec.Code, nameof(row.IsActive));
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task SeedPosTerminalsAsync(DateTime now, CancellationToken ct)
    {
        var specs = new (string Name, string Token)[]
        {
            ("POS-THU-NGAN-01", "rpom-pos-thu-ngan-01-2026"),
            ("POS-THU-NGAN-02", "rpom-pos-thu-ngan-02-2026")
        };

        foreach (var spec in specs)
        {
            PosTerminal? row = await db.PosTerminals.SingleOrDefaultAsync(x => x.Name == spec.Name, ct);
            if (row is null)
            {
                bool tokenOccupied = await db.PosTerminals.AnyAsync(x => x.DeviceToken == spec.Token, ct);
                if (tokenOccupied)
                {
                    throw PresentationSeedGuard.Conflict(
                        $"POS token '{spec.Token}' is already assigned to another terminal.");
                }

                db.PosTerminals.Add(new PosTerminal
                {
                    Name = spec.Name,
                    DeviceToken = spec.Token,
                    IsOnTicketScreen = true,
                    IsActive = true,
                    CreatedAt = now,
                    UpdatedAt = now
                });
                continue;
            }

            PresentationSeedGuard.Equal(row.DeviceToken, spec.Token, nameof(PosTerminal), spec.Name, nameof(row.DeviceToken));
            PresentationSeedGuard.Equal(row.IsActive, true, nameof(PosTerminal), spec.Name, nameof(row.IsActive));
        }

        await db.SaveChangesAsync(ct);
    }
}
