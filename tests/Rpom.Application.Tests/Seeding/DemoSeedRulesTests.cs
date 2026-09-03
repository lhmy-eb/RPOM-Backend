using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Access;
using Rpom.Application.Configuration;
using Rpom.Application.Billing.DocumentProjection;
using Rpom.Domain.Inventory;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Sales;

namespace Rpom.Application.Tests.Seeding;

/// <summary>
///     Every business rule the DEMO data must satisfy. Seeders write straight to the DbContext and
///     therefore bypass FluentValidation, so nothing else enforces these — this class is the
///     guardrail. Rule ids match docs/superpowers/plans/2026-07-29-seed-data-separation-plan.md.
/// </summary>
public sealed class DemoSeedRulesTests(DemoSeedFixture fixture) : IClassFixture<DemoSeedFixture>
{
    private readonly SeedTestHost _host = fixture;

    [Fact]
    public async Task RestaurantDemo_DisablesMultipleOpenTicketsPerTable()
    {
        string? value = await _host.Db.ConfigValues
            .Where(x => x.Code == ConfigCodes.TicketAllowMultipleOpenTicketsPerTable)
            .Select(x => x.Value)
            .SingleAsync();

        value.Should().Be("false");
    }

    // ── R1: category tree ─────────────────────────────────────────────────────

    [Fact] // path must be "<parentPath><id>;" — a malformed path prefix-matches siblings and
           // silently resolves an area's menu to the entire catalog
    public async Task R1_CategoryPaths_AreWellFormed()
    {
        var cats = await _host.Db.Categories
            .Select(c => new { c.Id, c.Code, c.Path, c.Level, c.ParentId })
            .ToListAsync();
        cats.Should().NotBeEmpty();

        cats.Should().OnlyContain(c => c.Path.EndsWith($"{c.Id};"));

        var byId = cats.ToDictionary(c => c.Id);
        foreach (var c in cats.Where(x => x.ParentId != null))
        {
            var parent = byId[c.ParentId!.Value];
            c.Path.Should().Be($"{parent.Path}{c.Id};", $"category {c.Code} must extend its parent's path");
            c.Level.Should().Be((short)(parent.Level + 1));
        }

        cats.Where(c => c.ParentId == null).Should().OnlyContain(c => c.Level == 0);
    }

    [Fact]
    public async Task R1_CategoryCodes_AreUnique()
    {
        var codes = await _host.Db.Categories.Select(c => c.Code).ToListAsync();
        codes.Should().OnlyHaveUniqueItems();
    }

    [Fact] // both roots must exist — item classification depends on them
    public async Task R1_BothCategoryRoots_Exist()
    {
        var roots = await _host.Db.Categories
            .Where(c => c.ParentId == null)
            .Select(c => c.Code)
            .ToListAsync();

        roots.Should().Contain(CategoryCodes.HangBan);
        roots.Should().Contain(CategoryCodes.NguyenVatLieu);
    }

    // ── R2: items ─────────────────────────────────────────────────────────────

    [Fact] // sellable items reach the KDS, so the late-detection job needs a per-dish prep time
    public async Task R2_SellableItems_HavePrepMinutesInRange()
    {
        var offenders = await SellableItems()
            .Where(i => i.PrepMinutes == null || i.PrepMinutes < 1 || i.PrepMinutes > 600)
            .Select(i => i.Code)
            .ToListAsync();

        offenders.Should().BeEmpty("every sellable item needs PrepMinutes 1..600");
    }

    [Fact] // raw materials are never cooked, so a prep time is meaningless on them
    public async Task R2_RawMaterials_HaveNoPrepMinutes()
    {
        var offenders = await RawMaterialItems()
            .Where(i => i.PrepMinutes != null)
            .Select(i => i.Code)
            .ToListAsync();

        offenders.Should().BeEmpty("raw materials must leave PrepMinutes null");
    }

    [Fact]
    public async Task R2_Items_HaveValidVatAndBaseUom()
    {
        var items = await _host.Db.Items.Select(i => new { i.Code, i.VatPercent, i.BaseUomId }).ToListAsync();
        items.Should().NotBeEmpty();
        items.Should().OnlyContain(i => i.VatPercent >= 0m && i.VatPercent <= 100m);

        var uomIds = await _host.Db.Uoms.Select(u => u.Id).ToListAsync();
        items.Should().OnlyContain(i => uomIds.Contains(i.BaseUomId));
    }

    [Fact] // CreateItem requires at least one category with exactly one marked main
    public async Task R2_EveryItem_HasExactlyOneMainCategory()
    {
        var itemIds = await _host.Db.Items.Select(i => i.Id).ToListAsync();
        var mains = await _host.Db.ItemCategories
            .GroupBy(ic => ic.ItemId)
            .Select(g => new { ItemId = g.Key, Main = g.Count(x => x.IsMain) })
            .ToListAsync();

        mains.Select(m => m.ItemId).Should().BeEquivalentTo(itemIds, "every item needs categories");
        mains.Should().OnlyContain(m => m.Main == 1);
    }

    [Fact]
    public async Task R2_ItemCodes_AreUnique()
    {
        var codes = await _host.Db.Items.Select(i => i.Code).ToListAsync();
        codes.Should().OnlyHaveUniqueItems();
    }

    // ── R3: UoM conversion ────────────────────────────────────────────────────

    [Fact]
    public async Task R3_UomConversions_HavePositiveFactor()
    {
        var rows = await _host.Db.ItemUomConversions.Select(c => c.FactorToBase).ToListAsync();
        rows.Should().OnlyContain(f => f > 0m);
    }

    // ── R4: pricing ───────────────────────────────────────────────────────────

    [Fact] // DayMask is a 7-bit mask, Mon=bit0 … Sun=bit6
    public async Task R4_PriceVariants_UseAValidDayMask()
    {
        var masks = await _host.Db.PriceVariants.Select(v => v.DayMask).ToListAsync();
        masks.Should().OnlyContain(m => m == null || (m >= 1 && m <= 127));
    }

    [Fact] // an area-scoped variant with no areas can never resolve
    public async Task R4_AreaScopedVariants_ListTheirAreas()
    {
        var scoped = await _host.Db.PriceVariants
            .Where(v => !v.AppliesToAllAreas)
            .Select(v => new { v.Id, v.Code })
            .ToListAsync();

        foreach (var v in scoped)
        {
            (await _host.Db.PriceVariantAreas.CountAsync(a => a.PriceVariantId == v.Id))
                .Should().BeGreaterThan(0, $"variant {v.Code} is area-scoped");
        }
    }

    [Fact] // two always-on variants on one table make the resolved price ambiguous
    public async Task R4_AtMostOneUnboundedVariantPerPriceTable()
    {
        var groups = await _host.Db.PriceVariants
            .Where(v => v.IsActive && v.BeginTime == null && v.EndTime == null
                        && v.DayMask == null && v.AppliesToAllAreas)
            .GroupBy(v => v.PriceTableId)
            .Select(g => new { TableId = g.Key, Count = g.Count() })
            .ToListAsync();

        groups.Should().OnlyContain(g => g.Count <= 1);
    }

    [Fact]
    public async Task R4_PriceEntries_ArePositiveAndUniquePerVariantItem()
    {
        var entries = await _host.Db.PriceEntries
            .Select(e => new { e.PriceVariantId, e.ItemId, e.Price })
            .ToListAsync();

        entries.Should().NotBeEmpty();
        entries.Should().OnlyContain(e => e.Price > 0m);
        entries.Select(e => (e.PriceVariantId, e.ItemId)).Should().OnlyHaveUniqueItems();
    }

    [Fact] // a sellable item with no price cannot be ordered
    public async Task R4_EverySellableItem_HasAPrice()
    {
        var sellableIds = await SellableItems().Select(i => i.Id).ToListAsync();
        var pricedIds = await _host.Db.PriceEntries.Select(e => e.ItemId).Distinct().ToListAsync();

        sellableIds.Except(pricedIds).Should().BeEmpty("every sellable item needs a price entry");
    }

    // ── R5: discounts ─────────────────────────────────────────────────────────

    [Fact] // condition fields must match the parent policy's type
    public async Task R5_DiscountConditions_MatchTheirDiscriminator()
    {
        var policies = await _host.Db.DiscountPolicies
            .Select(p => new { p.Id, p.Code, p.DiscountType })
            .ToListAsync();
        policies.Should().NotBeEmpty();

        foreach (var p in policies)
        {
            var conds = await _host.Db.DiscountPolicyConditions
                .Where(c => c.DiscountPolicyId == p.Id)
                .Select(c => new { c.ThresholdAmount, c.ItemId, c.QuantityThreshold, c.ApplyType, c.DiscountValue, c.AreaId })
                .ToListAsync();

            conds.Should().NotBeEmpty($"policy {p.Code} needs at least one condition");

            foreach (var c in conds)
            {
                if (p.DiscountType == DiscountType.TicketThreshold)
                {
                    c.ThresholdAmount.Should().HaveValue();
                    c.ThresholdAmount!.Value.Should().BeGreaterThan(0m);
                    c.ItemId.Should().BeNull($"{p.Code} is TICKET_THRESHOLD");
                    c.QuantityThreshold.Should().BeNull($"{p.Code} is TICKET_THRESHOLD");
                }
                else
                {
                    c.ItemId.Should().HaveValue($"{p.Code} is QUANTITY_ITEM");
                    c.QuantityThreshold.Should().HaveValue();
                    c.QuantityThreshold!.Value.Should().BeGreaterThan(0m);
                    c.ThresholdAmount.Should().BeNull($"{p.Code} is QUANTITY_ITEM");
                }

                c.DiscountValue.Should().BeGreaterThanOrEqualTo(0m);
                if (c.ApplyType == DiscountApplyType.Percent)
                {
                    c.DiscountValue.Should().BeLessThanOrEqualTo(100m);
                }
            }

            conds.Select(c => (c.ThresholdAmount, c.ItemId, c.QuantityThreshold, c.AreaId))
                 .Should().OnlyHaveUniqueItems($"policy {p.Code} has ambiguous duplicate triggers");
        }
    }

    [Fact] // a condition pointing at a missing item or area can never fire
    public async Task R5_DiscountConditions_ReferenceExistingRows()
    {
        var itemIds = await _host.Db.Items.Select(i => i.Id).ToListAsync();
        var areaIds = await _host.Db.Areas.Select(a => a.Id).ToListAsync();

        var conds = await _host.Db.DiscountPolicyConditions
            .Select(c => new { c.ItemId, c.AreaId }).ToListAsync();

        // Negative form: OnlyContain fails on an empty set, and a policy set with no area-scoped
        // condition is perfectly valid.
        conds.Should().NotContain(c => c.ItemId != null && !itemIds.Contains(c.ItemId!.Value),
            "a condition must not point at a missing item");
        conds.Should().NotContain(c => c.AreaId != null && !areaIds.Contains(c.AreaId!.Value),
            "a condition must not point at a missing area");
    }

    // ── R6: choice categories & modifiers ─────────────────────────────────────

    [Fact] // bounds must leave the choice actually satisfiable
    public async Task R6_ModifierBounds_AreSatisfiable()
    {
        var ccs = await _host.Db.ChoiceCategories
            .Select(c => new { c.Id, c.Name, c.MinChoice, c.MaxChoice })
            .ToListAsync();

        foreach (var cc in ccs)
        {
            if (cc.MaxChoice != null)
            {
                cc.MinChoice.Should().BeLessThanOrEqualTo(cc.MaxChoice!.Value,
                    $"choice '{cc.Name}' has MinChoice > MaxChoice");
            }

            var mods = await _host.Db.Modifiers
                .Where(m => m.ChoiceCategoryId == cc.Id)
                .Select(m => new { m.MinPerModifier, m.MaxPerModifier })
                .ToListAsync();
            if (mods.Count == 0) continue;

            mods.Should().OnlyContain(m => m.MinPerModifier >= 0);
            mods.Should().OnlyContain(m => m.MaxPerModifier >= 1);
            mods.Should().OnlyContain(m => m.MinPerModifier <= m.MaxPerModifier);

            if (cc.MaxChoice != null)
            {
                mods.Should().OnlyContain(m => m.MaxPerModifier <= cc.MaxChoice!.Value);
                mods.Sum(m => m.MinPerModifier).Should().BeLessThanOrEqualTo(cc.MaxChoice!.Value,
                    $"choice '{cc.Name}': the minimums alone exceed MaxChoice");
            }
        }
    }

    [Fact] // a modifier IS an item — it must resolve
    public async Task R6_Modifiers_PointAtRealItems()
    {
        var itemIds = await _host.Db.Items.Select(i => i.Id).ToListAsync();
        var modItemIds = await _host.Db.Modifiers.Select(m => m.ItemId).Distinct().ToListAsync();
        modItemIds.Should().OnlyContain(id => itemIds.Contains(id));
    }

    // ── R7: shifts ────────────────────────────────────────────────────────────

    [Fact] // CreateShift rejects overlaps, so seeded shifts must not overlap either
    public async Task R7_Shifts_DoNotOverlap()
    {
        var shifts = await _host.Db.Shifts
            .Select(s => new { s.Code, s.BeginTime, s.EndTime, s.IsNextDay })
            .ToListAsync();
        shifts.Should().NotBeEmpty();

        for (int i = 0; i < shifts.Count; i++)
        {
            for (int j = i + 1; j < shifts.Count; j++)
            {
                var a = shifts[i];
                var b = shifts[j];
                ShiftSchedule.Overlaps(a.BeginTime, a.EndTime, a.IsNextDay,
                                       b.BeginTime, b.EndTime, b.IsNextDay)
                    .Should().BeFalse($"shift {a.Code} overlaps {b.Code}");
            }
        }
    }

    [Fact] // a shift ending before it starts wraps midnight and must say so
    public async Task R7_Shifts_FlagNextDayWhenTheyWrap()
    {
        var shifts = await _host.Db.Shifts
            .Select(s => new { s.Code, s.BeginTime, s.EndTime, s.IsNextDay })
            .ToListAsync();

        shifts.Should().OnlyContain(s => s.EndTime >= s.BeginTime || s.IsNextDay);
    }

    // ── R8: restaurant layout ─────────────────────────────────────────────────

    [Fact]
    public async Task R8_Areas_HaveServiceChargeInRangeAndARealCounter()
    {
        var areas = await _host.Db.Areas
            .Select(a => new { a.Name, a.CounterId, a.ServiceChargePercent, a.ServiceChargeVatPercent })
            .ToListAsync();
        areas.Should().NotBeEmpty();
        areas.Should().OnlyContain(a => a.ServiceChargePercent >= 0m && a.ServiceChargePercent <= 100m);
        areas.Should().OnlyContain(a => a.ServiceChargeVatPercent >= 0m && a.ServiceChargeVatPercent <= 100m);

        var counterIds = await _host.Db.Counters.Select(c => c.Id).ToListAsync();
        areas.Should().OnlyContain(a => counterIds.Contains(a.CounterId));
    }

    [Fact]
    public async Task R8_Tables_AreWellFormed()
    {
        var tables = await _host.Db.Tables
            .Select(t => new { t.Code, t.SeatCount, t.AreaId })
            .ToListAsync();
        tables.Should().NotBeEmpty();
        tables.Should().OnlyContain(t => t.SeatCount > 0);
        tables.Select(t => t.Code).Should().OnlyHaveUniqueItems();

        var areaIds = await _host.Db.Areas.Select(a => a.Id).ToListAsync();
        tables.Should().OnlyContain(t => areaIds.Contains(t.AreaId));
    }

    [Fact] // an area with no category mapping serves an empty menu — the demo looks broken
    public async Task R8_EveryArea_ResolvesANonEmptyMenu()
    {
        var areas = await _host.Db.Areas.Select(a => new { a.Id, a.Name }).ToListAsync();

        foreach (var area in areas)
        {
            var paths = await _host.Db.AreaMenuCategories
                .Where(m => m.AreaId == area.Id)
                .Select(m => m.Category.Path)
                .ToListAsync();

            paths.Should().NotBeEmpty($"area '{area.Name}' has no menu mapping");

            int reachable = await _host.Db.ItemCategories
                .CountAsync(ic => paths.Any(p => ic.Category.Path.StartsWith(p)));
            reachable.Should().BeGreaterThan(0, $"area '{area.Name}' resolves no items");
        }
    }

    // ── R9: staff ─────────────────────────────────────────────────────────────

    [Fact] // seeding a waiter as MANAGER puts them in the managers lookup — this shipped once
    public async Task R9_DemoAccounts_CarryTheRoleTheirNameImplies()
    {
        var expected = new Dictionary<string, string>
        {
            ["owner01"] = "OWNER",
            ["manager01"] = "MANAGER",
            ["cashier01"] = "CASHIER",
            ["order01"] = "ORDER_STAFF",
            ["kitchen01"] = "KITCHEN_STAFF",
        };

        foreach (var (username, roleCode) in expected)
        {
            var actual = await _host.Db.StaffAccounts
                .Where(s => s.Username == username)
                .Select(s => s.Role.Code)
                .FirstOrDefaultAsync();

            actual.Should().Be(roleCode, $"{username} must be seeded as {roleCode}");
        }
    }

    [Fact] // accounts meant for the demo must actually be able to log in
    public async Task R9_DemoLoginAccounts_HaveWorkingPasswords()
    {
        string[] logins = ["owner01", "manager01", "cashier01", "order01", "kitchen01"];

        foreach (string username in logins)
        {
            string? hash = await _host.Db.StaffAccounts
                .Where(s => s.Username == username)
                .Select(s => s.PasswordHash)
                .FirstOrDefaultAsync();

            hash.Should().NotBeNull($"{username} must exist");
            BCrypt.Net.BCrypt.Verify("123", hash!).Should().BeTrue($"{username} must accept its demo password");
        }
    }

    [Fact]
    public async Task R9_Usernames_AreUnique()
    {
        var names = await _host.Db.StaffAccounts.Select(s => s.Username).ToListAsync();
        names.Should().OnlyHaveUniqueItems();
    }

    [Fact] // a grant pointing at a deleted permission would silently do nothing
    public async Task R9_PermissionGrants_ResolveToRealPermissions()
    {
        int orphaned = await _host.Db.StaffAccountPermissions
            .CountAsync(sap => !_host.Db.Permissions.Any(p => p.Id == sap.PermissionId));

        orphaned.Should().Be(0);
    }

    [Fact]
    public async Task R9_DemoSeeder_DoesNotBackfillExistingBootstrapAccounts()
    {
        var expectedRoles = new Dictionary<string, string>
        {
            ["manager01"] = Roles.Manager,
            ["manager02"] = Roles.Manager,
            ["cashier01"] = Roles.Cashier,
            ["cashier02"] = Roles.Cashier,
            ["order01"] = Roles.OrderStaff,
            ["order02"] = Roles.OrderStaff,
            ["kitchen01"] = Roles.KitchenStaff,
            ["kitchen02"] = Roles.KitchenStaff
        };

        foreach ((string username, string role) in expectedRoles)
        {
            int accountId = await _host.Db.StaffAccounts
                .Where(x => x.Username == username)
                .Select(x => x.Id)
                .SingleAsync();
            var permissions = await _host.Db.StaffAccountPermissions
                .Where(x => x.StaffAccountId == accountId)
                .Select(x => x.Permission.Code)
                .ToListAsync();
            var pages = await _host.Db.StaffAccountPageAccesses
                .Where(x => x.StaffAccountId == accountId)
                .Select(x => x.Page.Code)
                .ToListAsync();

            permissions.Should().BeEquivalentTo(RolePermissionDefaults.ForRole(role), username);
            pages.Should().BeEquivalentTo(RolePageDefaults.ForRole(role), username);
        }
    }

    // ── R11: operational history ──────────────────────────────────────────────

    [Fact] // TicketItemSum is a bucket — duplicates violate ux_ticket_item_sum_bucket and abort seeding
    public async Task R11_TicketItemSums_HaveNoDuplicateBuckets()
    {
        var dupes = await _host.Db.TicketItemSums
            .GroupBy(s => new
            {
                s.TicketId, s.ItemId, s.UomId, s.UnitPrice, s.ChoicePricePerUnit,
                s.LineDiscountPercent, s.TicketDiscountPercent, s.VatPercent,
                s.ServiceChargePercent, s.ServiceChargeVatPercent
            })
            .Where(g => g.Count() > 1)
            .CountAsync();

        dupes.Should().Be(0);
    }

    [Fact] // reports need closed tickets with invoices
    public async Task R11_History_HasClosedTicketsWithInvoices()
    {
        (await _host.Db.Tickets.CountAsync()).Should().BeGreaterThan(0);
        (await _host.Db.TicketInvoices.CountAsync()).Should().BeGreaterThan(0);
        (await _host.Db.CashDrawerSessions.CountAsync()).Should().BeGreaterThan(0);

        var invoiceTableCounts = await _host.Db.TicketInvoices
            .Select(invoice => new
            {
                Total = invoice.Tables.Count,
                Primary = invoice.Tables.Count(table => table.IsPrimary)
            })
            .ToListAsync();
        invoiceTableCounts.Should().OnlyContain(x => x.Total >= 1 && x.Primary == 1);
    }

    [Fact] // seeded history must not leave the floor in a locked or half-open state
    public async Task R11_History_LeavesNoOpenTicketsOrLocks()
    {
        (await _host.Db.Tickets.CountAsync(t => t.Status == "OPEN")).Should().Be(0);
        (await _host.Db.TableLocks.CountAsync()).Should().Be(0);
    }

    [Fact] // R11 — lines snapshot their master data so old bills still render correctly
    public async Task R11_TicketItemSums_CarrySnapshotFields()
    {
        var rows = await _host.Db.TicketItemSums
            .Select(s => new { s.ItemCode, s.ItemName, s.UomCode, s.UnitPrice, s.VatPercent })
            .ToListAsync();

        if (rows.Count == 0) return;

        rows.Should().OnlyContain(r => !string.IsNullOrWhiteSpace(r.ItemCode));
        rows.Should().OnlyContain(r => !string.IsNullOrWhiteSpace(r.ItemName));
        rows.Should().OnlyContain(r => !string.IsNullOrWhiteSpace(r.UomCode));
        rows.Should().OnlyContain(r => r.UnitPrice >= 0m);
        rows.Should().OnlyContain(r => r.VatPercent >= 0m && r.VatPercent <= 100m);
    }

    [Fact]
    public async Task R11_InvoiceSnapshotsCanBeProjectedWithoutLosingDocumentTotals()
    {
        List<TicketInvoice> invoices = await _host.Db.TicketInvoices
            .AsNoTracking()
            .Include(x => x.Lines)
            .ToListAsync();

        invoices.Should().NotBeEmpty();
        foreach (TicketInvoice invoice in invoices)
        {
            var result = BillingDocumentProjector.Project(
                BillingDocumentSourceFactory.FromInvoice(invoice, invoice.Lines.ToList()));

            result.IsSuccess.Should().BeTrue($"demo invoice {invoice.TicketCode} must be document-safe");
            result.Value.Lines.Sum(x => x.TotalAmount).Should().Be(invoice.TotalAmount);
        }
    }

    [Fact] // a drawer session must belong to a real cashier and a real shift
    public async Task R11_CashDrawerSessions_ReferenceRealStaffAndShift()
    {
        var staffIds = await _host.Db.StaffAccounts.Select(s => s.Id).ToListAsync();
        var shiftIds = await _host.Db.Shifts.Select(s => s.Id).ToListAsync();

        var sessions = await _host.Db.CashDrawerSessions
            .Select(d => new { d.OpenedByStaffAccountId, d.ShiftId })
            .ToListAsync();

        sessions.Should().OnlyContain(s => staffIds.Contains(s.OpenedByStaffAccountId));
        sessions.Should().OnlyContain(s => shiftIds.Contains(s.ShiftId));
    }

    // ── R12: idempotency ──────────────────────────────────────────────────────

    [Fact] // a second run must not duplicate master data
    public async Task R12_SeedingTwice_DoesNotDuplicateMasterData()
    {
        int items = await _host.Db.Items.CountAsync();
        int cats = await _host.Db.Categories.CountAsync();
        int areas = await _host.Db.Areas.CountAsync();
        int tables = await _host.Db.Tables.CountAsync();
        int staff = await _host.Db.StaffAccounts.CountAsync();
        int shifts = await _host.Db.Shifts.CountAsync();

        await _host.SeedAgainAsync(withDemo: true);

        (await _host.Db.Items.CountAsync()).Should().Be(items);
        (await _host.Db.Categories.CountAsync()).Should().Be(cats);
        (await _host.Db.Areas.CountAsync()).Should().Be(areas);
        (await _host.Db.Tables.CountAsync()).Should().Be(tables);
        (await _host.Db.StaffAccounts.CountAsync()).Should().Be(staff);
        (await _host.Db.Shifts.CountAsync()).Should().Be(shifts);
    }

    // ── R13: inventory demo data ──────────────────────────────────────────────

    [Fact] // every HasRecipe dish must have at least one BOM line (232 fake flags shipped once)
    public async Task R13_EveryRecipeDish_HasBomLines()
    {
        var recipeIds = await _host.Db.Items.Where(i => i.HasRecipe).Select(i => i.Id).ToListAsync();
        var withBom = await _host.Db.BomLines.Select(b => b.SellableItemId).Distinct().ToListAsync();
        recipeIds.Except(withBom).Should().BeEmpty("HasRecipe=true without BOM is a lie the AI would trip on");
    }

    [Fact] // BOM must reference stockable materials, positive qty, in the material's base uom
    public async Task R13_BomLines_AreWellFormed()
    {
        var rows = await _host.Db.BomLines
            .Select(b => new { b.Quantity, b.UomId, MatStockable = b.MaterialItem.IsStockable, MatBase = b.MaterialItem.BaseUomId })
            .ToListAsync();
        rows.Should().NotBeEmpty();
        rows.Should().OnlyContain(r => r.Quantity > 0m, "BOM quantity must be positive");
        rows.Should().OnlyContain(r => r.MatStockable, "BOM references only stockable materials");
        rows.Should().OnlyContain(r => r.UomId == r.MatBase, "BOM must use material's base UOM");
    }

    [Fact] // ItemStock must equal the movement ledger's last balance — it is DERIVED
    public async Task R13_ItemStock_MatchesLedgerBalance()
    {
        var stocks = await _host.Db.ItemStocks.Select(s => new { s.ItemId, s.CurrentQty }).ToListAsync();
        stocks.Should().NotBeEmpty();
        foreach (var s in stocks)
        {
            decimal ledger = await _host.Db.StockMovements
                .Where(m => m.ItemId == s.ItemId).SumAsync(m => m.QtyInBase);
            s.CurrentQty.Should().Be(ledger, $"item {s.ItemId} stock must be the ledger sum");
        }
    }

    [Fact] // DEDUCT history exists on multiple days — the forecaster needs a curve, not a point
    public async Task R13_DeductHistory_SpansMultipleDays()
    {
        var days = await _host.Db.StockMovements
            .Where(m => m.MovementType == StockMovementType.Deduct)
            .Select(m => m.CreatedAt.Date).Distinct().CountAsync();
        days.Should().BeGreaterThanOrEqualTo(5);
    }

    [Fact] // no material may already sit below its block floor — demo must start healthy-but-tight
    public async Task R13_NoMaterial_StartsBelowItsFloor()
    {
        var rows = await _host.Db.ItemStocks
            .Join(_host.Db.Items, s => s.ItemId, i => i.Id,
                (s, i) => new { i.Code, s.CurrentQty, Floor = i.LowStockThreshold ?? 0m })
            .ToListAsync();
        rows.Should().NotBeEmpty();
        rows.Should().OnlyContain(r => r.CurrentQty >= r.Floor);
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private IQueryable<Item> SellableItems() => ItemsUnderRoot(CategoryCodes.HangBan);
    private IQueryable<Item> RawMaterialItems() => ItemsUnderRoot(CategoryCodes.NguyenVatLieu);

    /// <summary>Items whose MAIN category descends from the given root, matched by Path prefix.</summary>
    private IQueryable<Item> ItemsUnderRoot(string rootCode) =>
        from i in _host.Db.Items
        join ic in _host.Db.ItemCategories on i.Id equals ic.ItemId
        where ic.IsMain
        join c in _host.Db.Categories on ic.CategoryId equals c.Id
        from root in _host.Db.Categories.Where(r => r.Code == rootCode)
        where c.Path.StartsWith(root.Path)
        select i;
}
