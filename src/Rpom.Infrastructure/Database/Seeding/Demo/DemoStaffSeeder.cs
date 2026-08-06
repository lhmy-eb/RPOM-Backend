using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rpom.Application.Access;
using Rpom.Domain.Access;

namespace Rpom.Infrastructure.Database.Seeding.Demo;

/// <summary>
///     Idempotent seeder for demo staff accounts. Creates a realistic staffing roster
///     with appropriate roles, permissions, and page-access grants.
///     <para>
///         Roster: cashier01–10, order01–10, kitchen01–10, manager01–03, owner01 (password "123").
///         Fixture accounts: manager, thungan1, phucvu1, phucvu2 (placeholder hash — cannot log in).
///     </para>
///     <para>
///         Reads roles from DB (seeded by AccessSeeder). Does NOT create roles or the bootstrap Owner.
///     </para>
/// </summary>
public sealed class DemoStaffSeeder(IServiceScopeFactory serviceScopeFactory)
{
    /// <summary>BCrypt work factor matching the production PasswordHasher.</summary>
    private const int BcryptWorkFactor = 12;

    /// <summary>
    ///     Seed demo staff accounts with roles, permissions, and page-access.
    ///     Safe to run repeatedly — per-row idempotency by username.
    /// </summary>
    public async Task SeedAsync(CancellationToken ct = default)
    {
        using IServiceScope scope = serviceScopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        DateTime now = DateTime.UtcNow;
        // ── 1. Load existing usernames for idempotency ──────────────────────
        var existingUsernames = (await db.StaffAccounts
                .Select(x => x.Username)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Dictionary<string, int> roleIds = await db.Roles
            .ToDictionaryAsync(r => r.Code, r => r.Id, ct);

        // ── 2. Build the roster ─────────────────────────────────────────────
        // Login-capable accounts with password "123".
        var accounts = new List<(string Username, string Password, string FullName, string Role)>();
        void AddBatch(string prefix, int count, string fullNamePrefix, string role)
        {
            for (int i = 1; i <= count; i++)
            {
                accounts.Add(($"{prefix}{i:D2}", "123", $"{fullNamePrefix} {i:D2}", role));
            }
        }

        AddBatch("cashier", 10, "Thu ngân", Roles.Cashier);
        AddBatch("order", 10, "Phục vụ", Roles.OrderStaff);
        AddBatch("kitchen", 10, "Đầu bếp", Roles.KitchenStaff);
        AddBatch("manager", 3, "Quản lý", Roles.Manager);
        accounts.Add(("owner01", "123", "Chủ nhà hàng", Roles.Owner));

        // Fixture accounts from ReportDemoSeeder — placeholder hash, cannot log in.
        // Attached to cash-drawer sessions and audit history in DemoOperationsSeeder.
        var fixtures = new (string Username, string FullName, string Role)[]
        {
            ("manager", "Nguyễn Quản Lý", Roles.Manager),
            ("thungan1", "Trần Thu Ngân", Roles.Cashier),
            ("phucvu1", "Lê Phục Vụ", Roles.OrderStaff),
            ("phucvu2", "Phạm Văn Bếp", Roles.KitchenStaff),
        };

        // ── 3. Insert missing accounts ──────────────────────────────────────
        foreach ((string username, string password, string fullName, string role) in accounts)
        {
            if (existingUsernames.Contains(username)) continue;
            if (!roleIds.TryGetValue(role, out int roleId)) continue;

            db.StaffAccounts.Add(new StaffAccount
            {
                Username = username,
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(password, BcryptWorkFactor),
                FullName = fullName,
                RoleId = roleId,
                IsActive = true,
                IsLocked = false,
                CreatedAt = now,
                UpdatedAt = now,
            });
        }

        const string placeholderHash = "$2a$11$dummyhashfordemoseederonly";
        foreach ((string username, string fullName, string role) in fixtures)
        {
            if (existingUsernames.Contains(username)) continue;
            if (!roleIds.TryGetValue(role, out int roleId)) continue;

            db.StaffAccounts.Add(new StaffAccount
            {
                Username = username,
                PasswordHash = placeholderHash,
                FullName = fullName,
                RoleId = roleId,
                IsActive = true,
                IsLocked = false,
                CreatedAt = now,
                UpdatedAt = now,
            });
        }

        await db.SaveChangesAsync(ct);

        // ── 4. Grant permissions per role ───────────────────────────────────
        // Backfill grants on ALL roster accounts (not just newly inserted ones)
        // so re-runs pick up accounts that already existed.
        var allRosterUsernames = accounts.Select(a => a.Username)
            .Concat(fixtures.Select(f => f.Username))
            .ToList();

        var staffAccounts = await db.StaffAccounts
            .Where(x => allRosterUsernames.Contains(x.Username))
            .Include(x => x.Role)
            .ToListAsync(ct);

        var allPermissions = await db.Permissions.ToListAsync(ct);
        var permByCode = allPermissions.ToDictionary(p => p.Code);

        var rolePermissions = BuildRolePermissionMap(allPermissions);

        foreach (StaffAccount staff in staffAccounts)
        {
            if (!rolePermissions.TryGetValue(staff.Role.Code, out string[]? permCodes)) continue;

            foreach (string code in permCodes)
            {
                if (!permByCode.TryGetValue(code, out Permission? perm)) continue;

                bool alreadyGranted = await db.StaffAccountPermissions
                    .AnyAsync(x => x.StaffAccountId == staff.Id && x.PermissionId == perm.Id, ct);
                if (alreadyGranted) continue;

                db.StaffAccountPermissions.Add(new StaffAccountPermission
                {
                    StaffAccountId = staff.Id,
                    PermissionId = perm.Id,
                    CreatedAt = now,
                });
            }
        }

        await db.SaveChangesAsync(ct);

        // ── 5. Grant page-access per role ───────────────────────────────────
        var allPages = await db.Pages.ToListAsync(ct);
        var pageByCode = allPages.ToDictionary(p => p.Code);

        foreach (StaffAccount staff in staffAccounts)
        {
            IReadOnlyList<string> pageCodes = staff.Role.Code == Roles.Owner
                ? allPages.Select(p => p.Code).ToList()
                : RolePageDefaults.ForRole(staff.Role.Code);

            foreach (string code in pageCodes)
            {
                if (!pageByCode.TryGetValue(code, out Page? page)) continue;

                bool alreadyGranted = await db.StaffAccountPageAccesses
                    .AnyAsync(x => x.StaffAccountId == staff.Id && x.PageId == page.Id, ct);
                if (alreadyGranted) continue;

                db.StaffAccountPageAccesses.Add(new StaffAccountPageAccess
                {
                    StaffAccountId = staff.Id,
                    PageId = page.Id,
                    CreatedAt = now,
                });
            }
        }

        await db.SaveChangesAsync(ct);
    }

    // ─── Role → permission mapping ────────────────────────────────────────────

    private static Dictionary<string, string[]> BuildRolePermissionMap(
        List<Permission> allPermissions)
    {
        return new Dictionary<string, string[]>
        {
            [Roles.Cashier] =
            [
                Permissions.StaffLogin,
                // Floor plan & ticket
                Permissions.CashierFloorPlan,
                Permissions.CashierViewTicket,
                Permissions.CashierViewMenu,
                Permissions.TicketOpen,
                Permissions.TicketViewDetail,
                Permissions.TicketTransfer,
                Permissions.TicketMerge,
                Permissions.TicketSplit,
                Permissions.TicketCancel,
                Permissions.TicketList,
                Permissions.TicketAuditLog,
                // Ordering
                Permissions.OrderAddItems,
                Permissions.OrderSendKitchen,
                Permissions.OrderItemCancelPending,
                Permissions.OrderItemRefundLine,
                Permissions.OrderItemMarkDone,
                // Discount
                Permissions.TicketApplyDiscount,
                // Cash drawer
                Permissions.CashDrawerOpen,
                Permissions.CashDrawerClose,
                // Payment
                Permissions.PaymentCash,
                Permissions.PaymentQr,
                Permissions.PaymentCancelPending,
                Permissions.PaymentDeleteRecord,
                // Cash documents
                Permissions.CashDocumentView,
                Permissions.CashDocumentCreateReceive,
                Permissions.CashDocumentCreatePayment,
                Permissions.CashDocumentVoid,
                // Reservation
                Permissions.ReservationView,
                Permissions.ReservationCreate,
                Permissions.ReservationSeat,
                Permissions.ReservationCancel,
                // Print
                Permissions.PrintTrigger,
                Permissions.PrintConfigManage,
                Permissions.TicketClose,
                // E-Invoice
                Permissions.EInvoiceIssue,
                Permissions.EInvoiceView,
                Permissions.EInvoiceUpdateBuyer,
                Permissions.EInvoicePublish,
                Permissions.EInvoiceCancel,
                // Notifications
                Permissions.NotificationView,
            ],
            [Roles.OrderStaff] =
            [
                Permissions.StaffLogin,
                // Floor plan & ticket
                Permissions.CashierFloorPlan,
                Permissions.CashierViewTicket,
                Permissions.CashierViewMenu,
                Permissions.TicketOpen,
                Permissions.TicketViewDetail,
                Permissions.TicketTransfer,
                Permissions.TicketMerge,
                Permissions.TicketSplit,
                Permissions.TicketCancel,
                Permissions.TicketList,
                Permissions.TicketAuditLog,
                // Ordering
                Permissions.OrderAddItems,
                Permissions.OrderSendKitchen,
                Permissions.OrderItemCancelPending,
                Permissions.OrderItemRefundLine,
                Permissions.OrderItemMarkDone,
                // Discount
                Permissions.TicketApplyDiscount,
                // Reservation
                Permissions.ReservationView,
                Permissions.ReservationCreate,
                Permissions.ReservationSeat,
                Permissions.ReservationCancel,
                // Notifications
                Permissions.NotificationView,
                // Schedule
                Permissions.ScheduleViewOwn,
                Permissions.SwapRequest,
            ],
            [Roles.KitchenStaff] =
            [
                Permissions.StaffLogin,
                // KDS
                Permissions.KdsView,
                Permissions.OrderItemStartCooking,
                Permissions.OrderItemMarkReady,
                Permissions.OrderItemMarkDone,
                Permissions.OrderItemProcessReturn,
                // Item availability toggle
                Permissions.ItemToggleAvailability,
                // Printing — pick the station's BEP printer from the KDS
                Permissions.PrintConfigManage,
                // AI lock suggestion
                Permissions.AiLockSuggestionView,
                Permissions.AiLockSuggestionReview,
                // Notifications
                Permissions.NotificationView,
                // Schedule
                Permissions.ScheduleViewOwn,
                Permissions.SwapRequest,
            ],
            [Roles.Manager] =
            [
                Permissions.StaffLogin,
                // Master data
                Permissions.MasterDataView,
                Permissions.MasterDataManage,
                // Floor plan & ticket
                Permissions.CashierFloorPlan,
                Permissions.CashierViewTicket,
                Permissions.CashierViewMenu,
                Permissions.TicketOpen,
                Permissions.TicketViewDetail,
                Permissions.TicketTransfer,
                Permissions.TicketMerge,
                Permissions.TicketSplit,
                Permissions.TicketCancel,
                Permissions.TicketList,
                Permissions.TicketAuditLog,
                // Ordering
                Permissions.OrderAddItems,
                Permissions.OrderSendKitchen,
                Permissions.OrderItemCancelPending,
                Permissions.OrderItemRefundLine,
                Permissions.OrderItemMarkDone,
                // Discount
                Permissions.TicketApplyDiscount,
                // Cash drawer & payment
                Permissions.CashDrawerOpen,
                Permissions.CashDrawerClose,
                Permissions.PaymentCash,
                Permissions.PaymentQr,
                Permissions.PaymentCancelPending,
                Permissions.PaymentDeleteRecord,
                // Cash documents
                Permissions.CashDocumentView,
                Permissions.CashDocumentCreateReceive,
                Permissions.CashDocumentCreatePayment,
                Permissions.CashDocumentVoid,
                // E-Invoice
                Permissions.EInvoiceIssue,
                Permissions.EInvoiceView,
                Permissions.EInvoiceUpdateBuyer,
                Permissions.EInvoicePublish,
                Permissions.EInvoiceCancel,
                // Reservation
                Permissions.ReservationView,
                Permissions.ReservationCreate,
                Permissions.ReservationSeat,
                Permissions.ReservationCancel,
                // Reports
                Permissions.ReportRevenue,
                Permissions.ReportShift,
                Permissions.ReportItemConsumption,
                Permissions.ReportExportExcel,
                // Config
                Permissions.ConfigView,
                Permissions.ConfigManage,
                Permissions.UpdateRoundingConfig,
                // Staff account
                Permissions.StaffAccountManage,
                Permissions.RoleManage,
                Permissions.PermissionAssign,
                Permissions.PageAccessAssign,
                // Notifications
                Permissions.NotificationView,
                // AI lock suggestion
                Permissions.AiLockSuggestionView,
                Permissions.AiLockSuggestionManage,
                // Print
                Permissions.PrintTrigger,
                Permissions.PrintConfigManage,
                Permissions.PrintTemplateManage,
                // Schedule
                Permissions.ScheduleTemplateManage,
                Permissions.ScheduleManage,
                Permissions.ScheduleView,
                Permissions.ScheduleViewOwn,
                Permissions.SwapRequest,
                Permissions.SwapApprove,
            ],
            // Owner gets the full permission catalog.
            [Roles.Owner] = allPermissions.Select(p => p.Code).ToArray(),
        };
    }
}
