# Print Line VAT and Discount Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Extend `GET /api/print/data` with authoritative per-line discount and VAT fields for provisional and final receipts, preserve no-money print types, document the contract, and provide a copy-ready Windows Print Service handoff prompt.

**Architecture:** Keep the existing endpoint and flat `GetPrintData.ItemLine` response. Add five non-null decimal properties and project them from live `TicketItemSum` rows for `TAM_TINH`, immutable `TicketInvoiceLine` rows for `KET_THUC`, and explicit zeroes for `BEP`/`KIEM_MON`. No serializer, database, queue, or endpoint changes are required.

**Tech Stack:** ASP.NET Core 10, C# records, MediatR CQRS, EF Core, PostgreSQL Testcontainers, xUnit, FluentAssertions, Markdown documentation.

## Global Constraints

- Follow `CLAUDE.md`: code and identifiers in English, one response contract nested in the use-case file, and no `Dto`/`Model`/`ViewModel` suffixes.
- Keep `GET /api/print/data` and its response envelope unchanged; the contract extension must be additive.
- Add exactly these non-null decimal properties to `ItemLine`: `DiscountAmount`, `LineDiscountPercent`, `TicketDiscountPercent`, `VatPercent`, and `VatAmount`.
- `TAM_TINH` must read live `TicketItemSum`; `KET_THUC` must read immutable `TicketInvoiceLine` snapshots.
- `BEP` and `KIEM_MON` must return zero for all five new properties.
- Do not add a migration or change any entity, queue, closing, payment, or pricing behavior.
- Print Service consumers must bind backend values and must not recompute discount or VAT.
- Preserve unrelated worktree changes, especially `src/Rpom.Application/CashDrawers/GetCashDrawerSummary/GetCashDrawerSummary.cs`, `database.dbml`, and unrelated files in the separate `docs` repository.

---

### Task 1: Extend and verify the print item-line contract

**Files:**
- Modify: `tests/Rpom.Application.Tests/Operations/GetPrintDataTests.cs:180-461`
- Modify: `src/Rpom.Application/Printing/GetPrintData/GetPrintData.cs:28-30`
- Modify: `src/Rpom.Application/Printing/GetPrintData/GetPrintData.cs:108-167`
- Modify: `src/Rpom.Application/Printing/GetPrintData/GetPrintData.cs:220-229`
- Modify: `src/Rpom.Application/Printing/GetPrintData/GetPrintData.cs:278-287`
- Modify: `src/Rpom.Application/Printing/GetPrintData/GetPrintData.cs:342-351`

**Interfaces:**
- Consumes: `TicketItemSum.TotalDiscount`, `LineDiscountPercent`, `TicketDiscountPercent`, `VatPercent`, `TotalVat`; `TicketInvoiceLine.TotalDiscount`, `LineDiscountPercent`, `TicketDiscountPercent`, `VatPercent`, `VatAmount`.
- Produces: `GetPrintData.ItemLine(..., decimal DiscountAmount, decimal LineDiscountPercent, decimal TicketDiscountPercent, decimal VatPercent, decimal VatAmount, ...)` serialized as `discountAmount`, `lineDiscountPercent`, `ticketDiscountPercent`, `vatPercent`, and `vatAmount` by the existing API JSON policy.

- [ ] **Step 1: Write failing assertions for all four print-type mappings**

In `SeedMinimalGraphAsync`, give the live `TicketItemSum` an item VAT rate and a ticket-level discount percentage:

```csharp
            LineDiscountPercent = 0m,
            TicketDiscountPercent = 3.333333m,
            VatPercent = 10m,
```

Keep the existing `TotalDiscount = 5000m` and `TotalVat = 14220m`. In `TamTinh_returns_ticket_header_and_items`, add:

```csharp
        line.DiscountAmount.Should().Be(5000m);
        line.LineDiscountPercent.Should().Be(0m);
        line.TicketDiscountPercent.Should().Be(3.333333m);
        line.VatPercent.Should().Be(10m);
        line.VatAmount.Should().Be(14220m);
```

In `Bep_order_item_returns_shop_order_and_item`, assert that the kitchen slip exposes no monetary breakdown:

```csharp
        line.DiscountAmount.Should().Be(0m);
        line.LineDiscountPercent.Should().Be(0m);
        line.TicketDiscountPercent.Should().Be(0m);
        line.VatPercent.Should().Be(0m);
        line.VatAmount.Should().Be(0m);
```

In `KiemMon_returns_items_and_quantities_without_money`, add the same explicit zero assertions:

```csharp
        line.DiscountAmount.Should().Be(0m);
        line.LineDiscountPercent.Should().Be(0m);
        line.TicketDiscountPercent.Should().Be(0m);
        line.VatPercent.Should().Be(0m);
        line.VatAmount.Should().Be(0m);
```

Make the final snapshot internally consistent and distinct from the live row. In `KetThuc_reads_the_invoice_snapshot_not_the_live_rows`, use these invoice header amounts:

```csharp
            DiscountAmount = 6500m,
            DiscountPercent = 5m,
            ServiceChargeAmount = 6500m,
            ServiceChargePercent = 5m,
            VatAmount = 9880m,
            TotalAmount = 139880m,
            PaidAmount = 150000m,
            ChangeAmount = 10120m,
```

Populate its `TicketInvoiceLine` breakdown:

```csharp
            ChoicePricePerUnit = 0m,
            VatPercent = 8m,
            ServiceChargePercent = 5m,
            ServiceChargeVatPercent = 0m,
            LineDiscountPercent = 5m,
            TicketDiscountPercent = 0m,
            LineSubtotal = 130000m,
            TotalDiscount = 6500m,
            ServiceChargeAmount = 6500m,
            VatAmount = 9880m,
            TotalAmount = 139880m,
```

Update the header expectations to `139880m` and `10120m`, then add:

```csharp
        GetPrintData.ItemLine finalLine = payload.Items!.Single();
        finalLine.DiscountAmount.Should().Be(6500m);
        finalLine.LineDiscountPercent.Should().Be(5m);
        finalLine.TicketDiscountPercent.Should().Be(0m);
        finalLine.VatPercent.Should().Be(8m);
        finalLine.VatAmount.Should().Be(9880m);
```

- [ ] **Step 2: Run the targeted tests and verify RED**

Run:

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter FullyQualifiedName~GetPrintDataTests
```

Expected: compilation fails with `CS1061` because `GetPrintData.ItemLine` does not yet define `DiscountAmount` (and the other four new properties). This is the expected feature-missing failure, not a fixture or environment failure.

- [ ] **Step 3: Add the five fields to the nested response record**

Replace the existing `ItemLine` declaration in `GetPrintData.cs` with:

```csharp
    public sealed record ItemLine(string ItemName, decimal Quantity, string? UomCode,
        decimal UnitPrice, decimal TotalAmount, decimal DiscountAmount,
        decimal LineDiscountPercent, decimal TicketDiscountPercent,
        decimal VatPercent, decimal VatAmount, int DisplayOrder, string? SetMenuName,
        string? Notes);
```

- [ ] **Step 4: Keep both `BEP` projections explicitly money-free**

In the `ORDER_ITEM` projection, insert the five named arguments between `TotalAmount` and `DisplayOrder`:

```csharp
                        DiscountAmount: 0m,
                        LineDiscountPercent: 0m,
                        TicketDiscountPercent: 0m,
                        VatPercent: 0m,
                        VatAmount: 0m,
```

In the `ORDER_ITEM_DETAIL` projection, independently insert the same explicit arguments:

```csharp
                        DiscountAmount: 0m,
                        LineDiscountPercent: 0m,
                        TicketDiscountPercent: 0m,
                        VatPercent: 0m,
                        VatAmount: 0m,
```

- [ ] **Step 5: Keep the `KIEM_MON` projection explicitly money-free**

Add these arguments to the `TicketItemSum` projection in `HandleKiemMonAsync`:

```csharp
                    DiscountAmount: 0m,
                    LineDiscountPercent: 0m,
                    TicketDiscountPercent: 0m,
                    VatPercent: 0m,
                    VatAmount: 0m,
```

- [ ] **Step 6: Map the live `TAM_TINH` breakdown**

Add these arguments to the `TicketItemSum` projection in `HandleProvisionalBillAsync`:

```csharp
                    DiscountAmount: s.TotalDiscount,
                    LineDiscountPercent: s.LineDiscountPercent,
                    TicketDiscountPercent: s.TicketDiscountPercent,
                    VatPercent: s.VatPercent,
                    VatAmount: s.TotalVat,
```

- [ ] **Step 7: Map the immutable `KET_THUC` breakdown**

Add these arguments to the `TicketInvoiceLine` projection in `HandleFinalBillAsync`:

```csharp
                    DiscountAmount: l.TotalDiscount,
                    LineDiscountPercent: l.LineDiscountPercent,
                    TicketDiscountPercent: l.TicketDiscountPercent,
                    VatPercent: l.VatPercent,
                    VatAmount: l.VatAmount,
```

- [ ] **Step 8: Run the targeted tests and verify GREEN**

Run:

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter FullyQualifiedName~GetPrintDataTests
```

Expected: all `GetPrintDataTests` pass, including live provisional mapping, immutable final mapping, and zero-value kitchen/item-check mappings.

- [ ] **Step 9: Build the solution**

Run:

```bash
dotnet build Rpom.slnx --no-restore
```

Expected: exit code `0` with no compile errors.

- [ ] **Step 10: Review and commit only the API/test changes**

Run:

```bash
git diff --check -- src/Rpom.Application/Printing/GetPrintData/GetPrintData.cs tests/Rpom.Application.Tests/Operations/GetPrintDataTests.cs
git diff -- src/Rpom.Application/Printing/GetPrintData/GetPrintData.cs tests/Rpom.Application.Tests/Operations/GetPrintDataTests.cs
git add src/Rpom.Application/Printing/GetPrintData/GetPrintData.cs tests/Rpom.Application.Tests/Operations/GetPrintDataTests.cs
git commit -m "feat(print): expose line VAT and discount data"
```

The commit must not include the user's cash-drawer or `database.dbml` changes.

---

### Task 2: Document the contract and prepare the Print Service handoff

**Files:**
- Modify: `CHANGES.md:5`
- Modify: `../docs/07-features/12-printing-devices.md:3`
- Modify: `../docs/07-features/12-printing-devices.md:450-495`

**Interfaces:**
- Consumes: the implemented `GetPrintData.ItemLine` JSON contract from Task 1.
- Produces: backend changelog entry, source-of-truth printing feature documentation, and a copy-ready prompt for the separate Windows Print Service repository.

- [ ] **Step 1: Add the backend changelog entry**

Insert this section below the changelog header:

```markdown
## Print payload exposes line VAT and discount details (2026-08-24)

`GET /api/print/data` now adds `discountAmount`, `lineDiscountPercent`,
`ticketDiscountPercent`, `vatPercent`, and `vatAmount` to every item line. `TAM_TINH`
maps the live values from `TicketItemSum`; `KET_THUC` maps the immutable close-time
values from `TicketInvoiceLine`, so final-bill reprints remain snapshot-correct.

`BEP` and `KIEM_MON` explicitly return zero for all five fields and keep their
no-money contract. The additive response enables receipt templates to render separate
`Giảm` and `VAT` columns without recalculating pricing in the Windows Print Service.

---
```

- [ ] **Step 2: Update the source-of-truth printing feature document**

Change its verification date to:

```markdown
> **Source-code verified**: 2026-08-24
```

In §6.3.2 after the print-type table, add:

```markdown
Every `Items` element uses the flat `GetPrintData.ItemLine` contract. In addition to item name,
quantity, UOM, unit price, total amount, display order, set-menu name and notes, each line exposes:

| JSON field | Meaning | `TAM_TINH` source | `KET_THUC` source |
|---|---|---|---|
| `discountAmount` | Total line + ticket discount amount allocated to the bucket | `TicketItemSum.TotalDiscount` | `TicketInvoiceLine.TotalDiscount` |
| `lineDiscountPercent` | Effective line discount percentage | `TicketItemSum.LineDiscountPercent` | `TicketInvoiceLine.LineDiscountPercent` |
| `ticketDiscountPercent` | Effective ticket discount percentage | `TicketItemSum.TicketDiscountPercent` | `TicketInvoiceLine.TicketDiscountPercent` |
| `vatPercent` | Snapshotted item VAT rate; receipt `VAT` column source | `TicketItemSum.VatPercent` | `TicketInvoiceLine.VatPercent` |
| `vatAmount` | Total line VAT, including any VAT on service charge | `TicketItemSum.TotalVat` | `TicketInvoiceLine.VatAmount` |

All five fields are non-null decimals. `BEP` and `KIEM_MON` return explicit zeroes. Receipt templates
must bind these values directly: item VAT is calculated after discount by the backend, while VAT on
service charge is calculated separately and included in `vatAmount`.
```

Replace the three item-description bullets with these exact statements:

```markdown
- `Items` — from `TicketItemSum` ordered by DisplayOrder; `UnitPrice`, `TotalAmount`,
  `discountAmount`, `lineDiscountPercent`, `ticketDiscountPercent`, `vatPercent`, and `vatAmount`
  are all zeroed
```

```markdown
- `Items` — from live `TicketItemSum` rows ordered by DisplayOrder, including real prices and the
  five per-line discount/VAT fields documented above
```

```markdown
- `Items` — from immutable `TicketInvoiceLine` rows ordered by DisplayOrder, including the five
  close-time discount/VAT snapshot fields documented above
```

- [ ] **Step 3: Verify and commit the backend documentation**

Run:

```bash
git diff --check -- CHANGES.md
git diff -- CHANGES.md
git add CHANGES.md
git commit -m "docs(print): document line VAT and discount payload"
```

- [ ] **Step 4: Verify and commit only the central printing feature document**

Run from `../docs`:

```bash
git diff --check -- 07-features/12-printing-devices.md
git diff -- 07-features/12-printing-devices.md
git add 07-features/12-printing-devices.md
git commit -m "docs(print): describe line VAT and discount fields"
```

Do not stage any other modified or untracked file in the central docs repository.

- [ ] **Step 5: Run final verification against the completed backend**

Run from `Rpom-backend`:

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter FullyQualifiedName~GetPrintDataTests
dotnet build Rpom.slnx --no-restore
git status --short
```

Expected: all `GetPrintDataTests` pass; build exits `0`; `git status --short` shows only the user's pre-existing unrelated changes.

- [ ] **Step 6: Deliver this copy-ready Print Service prompt**

```text
Update the Windows Print Service and its DevExpress `.repx` receipt templates to consume the
additive per-line VAT/discount contract returned by RPOM:

GET /api/print/data?type=TAM_TINH|KET_THUC&entityType=TICKET&entityId={ticketId}

Each `data.items[]` element now includes these non-null numeric JSON properties:
- `discountAmount`: total discount amount allocated to the line
- `lineDiscountPercent`: effective line-level discount percentage
- `ticketDiscountPercent`: effective ticket-level discount percentage
- `vatPercent`: item VAT percentage to display on the receipt
- `vatAmount`: total VAT amount allocated to the line, including VAT on service charge

Required implementation:
1. Inspect the existing Print Service solution, its print payload/item model, JSON options,
   payload parsing tests, report data binding, and the `TAM_TINH`/`KET_THUC` `.repx` templates.
2. Add all five properties to the existing item-line model using the repository's current numeric
   type and JSON naming conventions. Keep them non-null with numeric zero as the default for older
   cached/test payloads if the current serializer requires an explicit default.
3. Update or add deserialization tests using a full payload and assert exact values for all five
   properties. Do not calculate any of them in the Print Service.
4. Update both provisional and final receipt templates. The item table column order must be:
   `Món | SL | Đơn giá | Giảm | VAT | Thành tiền`.
5. Bind `Giảm` directly to `discountAmount`, format it as VND with thousands separators and no
   currency suffix inside the cell, and display zero as `0`.
6. Bind `VAT` directly to `vatPercent`, format it as a percentage such as `10%`, and display zero
   as `0%`. VAT must appear after the `Giảm` column.
7. Keep the existing ticket-level discount and VAT summary rows unchanged. Keep `BEP` and
   `KIEM_MON` templates unchanged.
8. Do not derive discount/VAT from unit price, quantity, or total amount. RPOM already applies item
   VAT after discount and calculates service-charge VAT separately; backend values are authoritative.
9. Rebalance widths for the service's supported paper size without clipping item names or totals.
   Preserve existing fonts, alignment, wrapping, copy count, printer selection, and spool behavior.
10. Add or update rendering/report tests for non-zero discount + VAT, zero discount + zero VAT,
    long item names, multi-digit quantities, and large VND amounts. Verify both `TAM_TINH` and
    `KET_THUC` use the same two new columns and values.
11. Run the repository's targeted tests, full test suite, and build. Report the exact files changed,
    test/build commands, and results. Do not modify backend API code in the Print Service repository.

Acceptance criteria:
- Both provisional and final receipts show separate `Giảm` and `VAT` columns.
- `Giảm` displays the backend line discount amount; `VAT` displays the backend item VAT percent.
- VAT is positioned after discount.
- Ticket totals and summary rows remain unchanged.
- Kitchen and item-check slips remain unchanged.
- No client-side pricing recomputation is introduced.
- Existing payloads with zero/missing additive values do not crash report binding.
```
