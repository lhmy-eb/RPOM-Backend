using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Domain.Documents;
using Rpom.Domain.Sales;

namespace Rpom.Infrastructure.Database.Seeding.Essential;

/// <summary>
///     Seeds system-level lookup tables required for basic POS operation:
///     - PaymentMethods (CASH, QR)
///     - Denominations (VND notes/coins for cash drawer counting)
///     - DocumentTypes (cash voucher types: receive + payment)
///     Idempotent per-row using natural-key lookup (R12).
/// </summary>
public sealed class SystemLookupSeeder(IServiceScopeFactory serviceScopeFactory)
{
    public async Task SeedAsync(CancellationToken ct = default)
    {
        using IServiceScope scope = serviceScopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();
        DateTime now = clock.UtcNow;

        await SeedPaymentMethodsAsync(db, now, ct);
        await SeedDenominationsAsync(db, now, ct);
        await SeedDocumentTypesAsync(db, now, ct);
    }

    private async Task SeedPaymentMethodsAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        var methods = new (string Code, string Name, string Description, short Order)[]
        {
            (PaymentMethodCodes.Cash, "Tiền mặt", "Thanh toán bằng tiền mặt tại quầy", 0),
            (PaymentMethodCodes.Qr, "QR - SePay", "Thanh toán chuyển khoản QR qua SePay", 1),
        };

        foreach (var m in methods)
        {
            PaymentMethod? existing = await db.PaymentMethods
                .FirstOrDefaultAsync(x => x.Code == m.Code, ct);
            if (existing is not null)
            {
                continue;
            }

            db.PaymentMethods.Add(new PaymentMethod
            {
                Code = m.Code,
                Name = m.Name,
                Description = m.Description,
                DisplayOrder = m.Order,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now,
            });
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task SeedDenominationsAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        var denoms = new (decimal Face, string Name)[]
        {
            (500_000m, "500.000đ"),
            (200_000m, "200.000đ"),
            (100_000m, "100.000đ"),
            (50_000m, "50.000đ"),
            (20_000m, "20.000đ"),
            (10_000m, "10.000đ"),
            (5_000m, "5.000đ"),
            (2_000m, "2.000đ"),
            (1_000m, "1.000đ"),
        };

        short order = 0;
        foreach ((decimal Face, string Name) d in denoms)
        {
            Denomination? existing = await db.Denominations
                .FirstOrDefaultAsync(x => x.FaceValue == d.Face, ct);
            if (existing is not null)
            {
                order++;
                continue;
            }

            db.Denominations.Add(new Denomination
            {
                FaceValue = d.Face,
                Name = d.Name,
                DisplayOrder = order++,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now,
            });
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task SeedDocumentTypesAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        var types = new (string Code, string Name, string Direction)[]
        {
            ("RECEIVE_FLOAT", "Góp quỹ / nạp thêm tiền lẻ", DocumentDirection.Receive),
            ("RECEIVE_OTHER", "Thu khác", DocumentDirection.Receive),
            ("PAY_SUPPLIER", "Trả nhà cung cấp", DocumentDirection.Payment),
            ("PAY_STAFF_ADVANCE", "Tạm ứng nhân viên", DocumentDirection.Payment),
            ("PAY_PETTY", "Chi mua lặt vặt", DocumentDirection.Payment),
            ("PAY_OTHER", "Chi khác", DocumentDirection.Payment),
        };

        foreach ((string Code, string Name, string Direction) t in types)
        {
            DocumentType? existing = await db.DocumentTypes
                .FirstOrDefaultAsync(x => x.Code == t.Code, ct);
            if (existing is not null)
            {
                continue;
            }

            db.DocumentTypes.Add(new DocumentType
            {
                Code = t.Code,
                Name = t.Name,
                Direction = t.Direction,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now,
            });
        }

        await db.SaveChangesAsync(ct);
    }
}
