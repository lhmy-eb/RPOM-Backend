# Cashier Invoice Screens — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Give the cashier a "Danh sách phiếu" screen and a "Danh sách hóa đơn" screen, plus a shared invoice modal that can look a tax code up, save the buyer, publish the e-invoice manually, and view the issued PDF.

**Architecture:** Backend adds 3 read endpoints (`ListEInvoices`, `GetEInvoiceDetail`, `GetEInvoicePdf`) and extends `ListTickets` with the invoice columns. Frontend (Vite + React, Operations-Management-System-FE) adds one service module, two pages under the cashier layout, and one shared modal component. Both grids are server-paged via the existing `Page<T>` wrapper.

**Tech Stack:** ASP.NET Core 10 + EF Core + Postgres (CQRS/MediatR, xUnit + Testcontainers); React + TypeScript + Vite (axios-style `api` wrapper, `BaseResponse<T>` envelope).

**Spec:** `docs/superpowers/specs/2026-07-14-cashier-invoice-screens-design.md`

**Two repos:**
- BE: `/Users/tuyetlangsa/CapstoneProject/Rpom-backend` (branch `feature/cashier-pricing`)
- FE: `/Users/tuyetlangsa/CapstoneProject/Operations-Management-System-FE`

Commit style (both): author already configured, NO `Co-Authored-By` line, imperative title ≤70 chars.

---

## Shared contracts (authoritative names — later tasks depend on these)

BE responses (camelCase over the wire):
- `ListTickets.Response` gains: `eInvoiceNumber`, `eInvoiceSeries`, `eInvoiceStatus`, `eInvoiceTaxCode`, `subtotal`, `discountAmount`, `discountPercent`, `vatAmount`, `vatPercent`, `serviceChargeAmount`, `serviceChargePercent`, `notes`, `closedByName`.
- `ListEInvoices.Response`: `ticketId`, `invoiceDate`, `invoiceNumber`, `ticketCode`, `taxCode`, `companyName`, `address`, `amountWithoutVat`, `vatAmount`, `totalAmount`, `mcqt`, `invoiceSeries`, `customerName`, `lookupCode`, `status`, `notes`.
- `GetEInvoiceDetail.Response`: `Header header` + `IReadOnlyList<Line> lines`.
- `EInvoiceErrors.NotPublished` (new domain error).

FE:
- `src/services/einvoiceService.ts` — all e-invoice calls.
- `src/pages/TicketListPage/` and `src/pages/EInvoiceListPage/`.
- `src/components/EInvoiceModal/` — shared modal.
- Routes `ROUTES.CASHIER_TICKET_LIST = '/danh-sach-phieu'`, `ROUTES.CASHIER_EINVOICE_LIST = '/danh-sach-hoa-don'`.

## File map

| File | Responsibility |
|---|---|
| `src/Rpom.Domain/Sales/EInvoiceErrors.cs` | + `NotPublished` |
| `src/Rpom.Application/Tickets/ListTickets/ListTickets.cs` | + invoice & money columns |
| `src/Rpom.Application/EInvoicing/ListEInvoices/ListEInvoices.cs` | invoice grid query |
| `src/Rpom.Application/EInvoicing/GetEInvoiceDetail/GetEInvoiceDetail.cs` | modal data (header + lines) |
| `src/Rpom.Application/EInvoicing/GetEInvoicePdf/GetEInvoicePdf.cs` | PDF bytes via gateway |
| `src/Rpom.Api/Endpoints/Cashier/EInvoicing/{ListEInvoices,GetEInvoiceDetail,GetEInvoicePdf}Endpoint.cs` | HTTP |
| FE `src/services/einvoiceService.ts` | typed calls + types |
| FE `src/pages/TicketListPage/*` | ticket grid + filters + bottom tabs |
| FE `src/pages/EInvoiceListPage/*` | invoice grid + filters |
| FE `src/components/EInvoiceModal/*` | shared modal (2 tabs + PDF viewer) |
| FE `src/constants/routes.ts`, `src/config/router.tsx`, `src/utils/routePageAccess.ts` | wiring |

---

# PART A — BACKEND

## Task A1: `EInvoiceErrors.NotPublished`

**Files:**
- Modify: `src/Rpom.Domain/Sales/EInvoiceErrors.cs`

- [ ] **Step 1: Add the error**

Append inside the `EInvoiceErrors` class (match the existing `Error.Conflict(...)` style already used there — the file uses Vietnamese descriptions):

```csharp
    public static readonly Error NotPublished = Error.Conflict(
        "EInvoice.NotPublished",
        "Hóa đơn chưa được phát hành — chưa có bản PDF để xem.");
```

- [ ] **Step 2: Build**

Run: `dotnet build`
Expected: 0 errors.

- [ ] **Step 3: Commit**

```bash
git add src/Rpom.Domain/Sales/EInvoiceErrors.cs
git commit -m "feat(einvoice): add NotPublished error"
```

---

## Task A2: Extend `ListTickets` with invoice + money columns

**Files:**
- Modify: `src/Rpom.Application/Tickets/ListTickets/ListTickets.cs`
- Test: `tests/Rpom.Application.Tests/Tickets/ListTicketsEInvoiceTests.cs`

Context: the handler today projects into an anonymous type then maps to `Response`. It `Include`s Table/Area/Counter/WaiterStaff. `EInvoice` is 1:1 with Ticket (PK=FK=TicketId) and may be absent. `TicketInvoice` (close-time snapshot) holds `ClosedByName`.

- [ ] **Step 1: Write the failing test**

```csharp
// tests/Rpom.Application.Tests/Tickets/ListTicketsEInvoiceTests.cs
using FluentAssertions;
using Rpom.Application.Tickets.ListTickets;
using Rpom.Domain.Sales;
using Xunit;

namespace Rpom.Application.Tests.Tickets;

public sealed class ListTicketsEInvoiceTests : IAsyncLifetime
{
    // Use the Testcontainers + ApplicationDbContext harness exactly as in
    // tests/Rpom.Application.Tests/EInvoicing/EInvoicePublishServiceTests.cs
    // (PostgreSqlBuilder -> DbContextOptionsBuilder -> MigrateAsync), and its seed helper that
    // creates Counter -> Area -> Table -> Shift, Role -> StaffAccount, CashDrawerSession, Ticket.
    // Reuse that pattern; do not invent a new harness.

    [Fact]
    public async Task Ticket_with_einvoice_exposes_invoice_columns()
    {
        // Arrange: seed a CLOSED ticket + an EInvoice for it
        //   EInvoice { TicketId = ticket.Id, CustomerName = "Cty ABC", TaxCode = "0106026495",
        //              Status = EInvoiceStatus.Published, InvoiceNumber = 118,
        //              InvoiceSeries = "1C26MDT", BuyerType = EInvoiceBuyerType.Company }
        // Act
        var handler = new ListTickets.Handler(_ctx);
        var result = await handler.Handle(new ListTickets.Query(null, null, null, null, null, null, null), default);

        // Assert
        var row = result.Value.Items.Single(r => r.TicketId == _ticketId);
        row.EInvoiceNumber.Should().Be(118);
        row.EInvoiceSeries.Should().Be("1C26MDT");
        row.EInvoiceStatus.Should().Be(EInvoiceStatus.Published);
        row.EInvoiceTaxCode.Should().Be("0106026495");
    }

    [Fact]
    public async Task Ticket_without_einvoice_has_null_invoice_columns()
    {
        var handler = new ListTickets.Handler(_ctx);
        var result = await handler.Handle(new ListTickets.Query(null, null, null, null, null, null, null), default);

        var row = result.Value.Items.Single(r => r.TicketId == _ticketWithoutInvoiceId);
        row.EInvoiceNumber.Should().BeNull();
        row.EInvoiceStatus.Should().BeNull();
    }

    [Fact]
    public async Task Money_columns_are_projected()
    {
        var handler = new ListTickets.Handler(_ctx);
        var result = await handler.Handle(new ListTickets.Query(null, null, null, null, null, null, null), default);

        var row = result.Value.Items.Single(r => r.TicketId == _ticketId);
        row.Subtotal.Should().Be(100000m);
        row.VatAmount.Should().Be(8000m);
        row.ServiceChargeAmount.Should().Be(5000m);
    }
}
```

> The seeded ticket must have `Subtotal = 100000`, `VatAmount = 8000`, `ServiceChargeAmount = 5000`,
> `Status = TicketStatus.Closed`, and a `TicketInvoice` with `ClosedByName = "Thu Ngân A"`.
> The `ListTickets.Query` positional args are `(Status, FromDate, ToDate, CounterId, AreaId, ShiftId, Search, PageNumber=1, PageSize=50)`.

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Rpom.Application.Tests --filter ListTicketsEInvoiceTests`
Expected: FAIL — `EInvoiceNumber` etc. not defined on `Response`.

- [ ] **Step 3: Extend the Response record**

In `ListTickets.cs`, replace the `Response` record with (keep every existing member, append the new ones):

```csharp
    public sealed record Response(
        long TicketId,
        string TicketCode,
        int TableId,
        string TableCode,
        int AreaId,
        string AreaName,
        int CounterId,
        string CounterName,
        string Status,
        short GuestCount,
        string? WaiterName,
        DateTime OpenedAt,
        DateTime? ClosedAt,
        decimal TotalAmount,
        decimal PaidAmount,
        decimal RemainingAmount,
        string PaymentMethods,
        int OrderItemCount,
        // --- money breakdown (for the cashier ticket grid) ---
        decimal Subtotal,
        decimal DiscountAmount,
        decimal DiscountPercent,
        decimal VatAmount,
        decimal VatPercent,
        decimal ServiceChargeAmount,
        decimal ServiceChargePercent,
        string? Notes,
        string? ClosedByName,
        // --- e-invoice columns (LEFT JOIN; all null when no invoice was requested) ---
        int? EInvoiceNumber,
        string? EInvoiceSeries,
        string? EInvoiceStatus,
        string? EInvoiceTaxCode);
```

- [ ] **Step 4: Project the new columns**

In the handler's `.Select(t => new { ... })` anonymous projection, add these members (keep the existing ones):

```csharp
                    t.Subtotal, t.DiscountAmount, t.DiscountPercent,
                    t.VatAmount, t.VatPercent,
                    t.ServiceChargeAmount, t.ServiceChargePercent,
                    t.Notes,
                    ClosedByName = db.TicketInvoices
                        .Where(ti => ti.TicketId == t.Id)
                        .Select(ti => ti.ClosedByName)
                        .FirstOrDefault(),
                    EInvoiceNumber = db.EInvoices
                        .Where(e => e.TicketId == t.Id)
                        .Select(e => e.InvoiceNumber)
                        .FirstOrDefault(),
                    EInvoiceSeries = db.EInvoices
                        .Where(e => e.TicketId == t.Id)
                        .Select(e => e.InvoiceSeries)
                        .FirstOrDefault(),
                    EInvoiceStatus = db.EInvoices
                        .Where(e => e.TicketId == t.Id)
                        .Select(e => e.Status)
                        .FirstOrDefault(),
                    EInvoiceTaxCode = db.EInvoices
                        .Where(e => e.TicketId == t.Id)
                        .Select(e => e.TaxCode)
                        .FirstOrDefault()
```

Then pass them through where the anonymous type is mapped into `new Response(...)` — append the new
arguments in the same order as the record declaration.

- [ ] **Step 5: Run tests**

Run: `dotnet test tests/Rpom.Application.Tests --filter ListTickets`
Expected: PASS (new + any pre-existing ListTickets tests).
Then `dotnet build` → 0 errors.

- [ ] **Step 6: Commit**

```bash
git add src/Rpom.Application/Tickets/ListTickets/ListTickets.cs \
        tests/Rpom.Application.Tests/Tickets/ListTicketsEInvoiceTests.cs
git commit -m "feat(tickets): expose e-invoice and money columns in ticket list"
```

---

## Task A3: `ListEInvoices` query + endpoint

**Files:**
- Create: `src/Rpom.Application/EInvoicing/ListEInvoices/ListEInvoices.cs`
- Create: `src/Rpom.Api/Endpoints/Cashier/EInvoicing/ListEInvoicesEndpoint.cs`
- Test: `tests/Rpom.Application.Tests/EInvoicing/ListEInvoicesTests.cs`

- [ ] **Step 1: Write the failing test**

```csharp
// tests/Rpom.Application.Tests/EInvoicing/ListEInvoicesTests.cs
using FluentAssertions;
using Rpom.Application.EInvoicing.ListEInvoices;
using Rpom.Domain.Sales;
using Xunit;

namespace Rpom.Application.Tests.EInvoicing;

public sealed class ListEInvoicesTests : IAsyncLifetime
{
    // Testcontainers harness + FK-chain seed: copy from
    // tests/Rpom.Application.Tests/EInvoicing/EInvoicePublishServiceTests.cs.
    // Seed two closed tickets, each with a TicketInvoice (Subtotal=100000, DiscountAmount=0,
    // ServiceChargeAmount=5000, VatAmount=8400, TotalAmount=113400) and an EInvoice:
    //   A: Status=PUBLISHED, InvoiceNumber=118, Mcqt="M1-26-RV1DV-20000000420",
    //      TaxCode="0106026495", CustomerName="Cty ABC", BuyerType=COMPANY
    //   B: Status=PENDING, no InvoiceNumber/Mcqt, CustomerName="Khách lẻ", BuyerType=INDIVIDUAL

    [Fact]
    public async Task Returns_all_invoices_with_money_and_mcqt()
    {
        var handler = new ListEInvoices.Handler(_ctx);
        var result = await handler.Handle(new ListEInvoices.Query(null, null, null, null), default);

        result.Value.TotalCount.Should().Be(2);
        var a = result.Value.Items.Single(x => x.Status == EInvoiceStatus.Published);
        a.InvoiceNumber.Should().Be(118);
        a.Mcqt.Should().Be("M1-26-RV1DV-20000000420");
        a.AmountWithoutVat.Should().Be(105000m);   // 100000 - 0 + 5000 (service charge included)
        a.VatAmount.Should().Be(8400m);
        a.TotalAmount.Should().Be(113400m);
    }

    [Fact]
    public async Task Filters_by_status()
    {
        var handler = new ListEInvoices.Handler(_ctx);
        var result = await handler.Handle(
            new ListEInvoices.Query(null, null, null, EInvoiceStatus.Pending), default);

        result.Value.Items.Should().OnlyContain(x => x.Status == EInvoiceStatus.Pending);
        result.Value.TotalCount.Should().Be(1);
    }

    [Fact]
    public async Task Search_matches_tax_code()
    {
        var handler = new ListEInvoices.Handler(_ctx);
        var result = await handler.Handle(
            new ListEInvoices.Query(null, null, "0106026495", null), default);

        result.Value.Items.Should().ContainSingle();
        result.Value.Items[0].TaxCode.Should().Be("0106026495");
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Rpom.Application.Tests --filter ListEInvoicesTests`
Expected: FAIL — `ListEInvoices` not defined.

- [ ] **Step 3: Implement the query**

```csharp
// src/Rpom.Application/EInvoicing/ListEInvoices/ListEInvoices.cs
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoicing.ListEInvoices;

public static class ListEInvoices
{
    public sealed record Query(
        DateTime? FromDate,
        DateTime? ToDate,
        string? Search,
        string? Status,
        int PageNumber = 1,
        int PageSize = 50) : IQuery<Page<Response>>;

    public sealed record Response(
        long TicketId,
        DateTime InvoiceDate,
        int? InvoiceNumber,
        string TicketCode,
        string? TaxCode,
        string? CompanyName,
        string? Address,
        decimal AmountWithoutVat,
        decimal VatAmount,
        decimal TotalAmount,
        string? Mcqt,
        string? InvoiceSeries,
        string CustomerName,
        string? LookupCode,
        string Status,
        string? Notes);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Page<Response>>
    {
        public async Task<Result<Page<Response>>> Handle(Query q, CancellationToken ct)
        {
            IQueryable<EInvoice> query = db.EInvoices;

            if (!string.IsNullOrWhiteSpace(q.Status))
                query = query.Where(e => e.Status == q.Status);

            if (q.FromDate.HasValue)
                query = query.Where(e => e.CreatedAt >= q.FromDate.Value);
            if (q.ToDate.HasValue)
                query = query.Where(e => e.CreatedAt <= q.ToDate.Value);

            if (!string.IsNullOrWhiteSpace(q.Search))
            {
                string s = q.Search.Trim().ToLower();
                query = query.Where(e =>
                    e.Ticket.Code.ToLower().Contains(s)
                    || (e.TaxCode != null && e.TaxCode.ToLower().Contains(s))
                    || e.CustomerName.ToLower().Contains(s)
                    || (e.InvoiceNumber != null && e.InvoiceNumber.ToString()!.Contains(s)));
            }

            int totalCount = await query.CountAsync(ct);

            var rows = await query
                .OrderByDescending(e => e.CreatedAt)
                .Skip((q.PageNumber - 1) * q.PageSize)
                .Take(q.PageSize)
                .Select(e => new
                {
                    e.TicketId,
                    InvoiceDate = e.PublishedAt ?? e.CreatedAt,
                    e.InvoiceNumber,
                    TicketCode = e.Ticket.Code,
                    e.TaxCode,
                    e.CustomerName,
                    e.BuyerType,
                    e.Address,
                    e.Mcqt,
                    e.InvoiceSeries,
                    e.LookupCode,
                    e.Status,
                    e.Notes,
                    Snap = db.TicketInvoices
                        .Where(ti => ti.TicketId == e.TicketId)
                        .Select(ti => new
                        {
                            ti.Subtotal,
                            ti.DiscountAmount,
                            ti.ServiceChargeAmount,
                            ti.VatAmount,
                            ti.TotalAmount,
                        })
                        .FirstOrDefault(),
                })
                .ToListAsync(ct);

            var items = rows
                .Select(r => new Response(
                    TicketId: r.TicketId,
                    InvoiceDate: r.InvoiceDate,
                    InvoiceNumber: r.InvoiceNumber,
                    TicketCode: r.TicketCode,
                    TaxCode: r.TaxCode,
                    // The company name is the buyer name only when the buyer IS a company.
                    CompanyName: r.BuyerType == EInvoiceBuyerType.Company ? r.CustomerName : null,
                    Address: r.Address,
                    // Same taxable base the VAN receives: Subtotal − Discount + ServiceCharge.
                    AmountWithoutVat: r.Snap == null
                        ? 0m
                        : r.Snap.Subtotal - r.Snap.DiscountAmount + r.Snap.ServiceChargeAmount,
                    VatAmount: r.Snap?.VatAmount ?? 0m,
                    TotalAmount: r.Snap?.TotalAmount ?? 0m,
                    Mcqt: r.Mcqt,
                    InvoiceSeries: r.InvoiceSeries,
                    CustomerName: r.CustomerName,
                    LookupCode: r.LookupCode,
                    Status: r.Status,
                    Notes: r.Notes))
                .ToList();

            return Result.Success(new Page<Response>(items, q.PageNumber, q.PageSize, totalCount));
        }
    }
}
```

> NOTE: `Page<T>`'s constructor lives at `src/Rpom.Domain/Common/Page.cs`. Open it and match the real
> parameter order/names — if it differs from `(items, pageNumber, pageSize, totalCount)`, use the real
> one (`ListTickets.Handler` already constructs a `Page<T>`; copy that call shape).
> `EInvoice.Ticket` navigation exists (`EInvoiceConfiguration` maps `HasOne(x => x.Ticket)`).

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests/Rpom.Application.Tests --filter ListEInvoicesTests`
Expected: PASS (3 tests).

- [ ] **Step 5: Endpoint**

```csharp
// src/Rpom.Api/Endpoints/Cashier/EInvoicing/ListEInvoicesEndpoint.cs
using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.EInvoicing.ListEInvoices;

namespace Rpom.Api.Endpoints.Cashier.EInvoicing;

internal sealed class ListEInvoicesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cashier/einvoices",
                async (DateTime? fromDate, DateTime? toDate, string? search, string? status,
                    int pageNumber, int pageSize, ISender sender, CancellationToken ct) =>
                {
                    var query = new ListEInvoices.Query(
                        fromDate, toDate, search, status,
                        pageNumber < 1 ? 1 : pageNumber,
                        pageSize < 1 ? 50 : pageSize);
                    var result = await sender.Send(query, ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.EInvoiceView)
            .WithTags("EInvoice")
            .WithName("ListEInvoices")
            .Produces<ApiResult<Domain.Common.Page<ListEInvoices.Response>>>()
            .WithSummary("Danh sách hóa đơn điện tử (filter ngày / trạng thái / tìm kiếm)");
    }
}
```

- [ ] **Step 6: Build + commit**

```bash
dotnet build
git add src/Rpom.Application/EInvoicing/ListEInvoices/ \
        src/Rpom.Api/Endpoints/Cashier/EInvoicing/ListEInvoicesEndpoint.cs \
        tests/Rpom.Application.Tests/EInvoicing/ListEInvoicesTests.cs
git commit -m "feat(einvoice): list e-invoices endpoint with filters"
```

---

## Task A4: `GetEInvoiceDetail` query + endpoint

**Files:**
- Create: `src/Rpom.Application/EInvoicing/GetEInvoiceDetail/GetEInvoiceDetail.cs`
- Create: `src/Rpom.Api/Endpoints/Cashier/EInvoicing/GetEInvoiceDetailEndpoint.cs`
- Test: `tests/Rpom.Application.Tests/EInvoicing/GetEInvoiceDetailTests.cs`

- [ ] **Step 1: Write the failing test**

```csharp
// tests/Rpom.Application.Tests/EInvoicing/GetEInvoiceDetailTests.cs
using FluentAssertions;
using Rpom.Application.EInvoicing.GetEInvoiceDetail;
using Rpom.Domain.Sales;
using Xunit;

namespace Rpom.Application.Tests.EInvoicing;

public sealed class GetEInvoiceDetailTests : IAsyncLifetime
{
    // Same Testcontainers harness + FK seed as EInvoicePublishServiceTests.
    // Seed: closed ticket (Code "T-001", TableCode "B1", TotalAmount 113400),
    //       TicketInvoice + ONE TicketInvoiceLine
    //         { ItemCode="HH001", ItemName="Phở", UomName="Phần", Quantity=1, UnitPrice=100000,
    //           LineSubtotal=100000, TotalDiscount=0, ServiceChargeAmount=5000,
    //           VatPercent=8, VatAmount=8400, TotalAmount=113400, DisplayOrder=1 },
    //       EInvoice { Status=PUBLISHED, InvoiceNumber=118, Mcqt="M1-26-...", LookupCode="B983...",
    //                  CustomerName="Cty ABC", TaxCode="0106026495", BuyerType=COMPANY }

    [Fact]
    public async Task Returns_header_and_lines()
    {
        var handler = new GetEInvoiceDetail.Handler(_ctx);
        var result = await handler.Handle(new GetEInvoiceDetail.Query(_ticketId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Header.TicketCode.Should().Be("T-001");
        result.Value.Header.TableCode.Should().Be("B1");
        result.Value.Header.Mcqt.Should().Be("M1-26-...");
        result.Value.Header.Status.Should().Be(EInvoiceStatus.Published);
        result.Value.Header.AmountWithoutVat.Should().Be(105000m);

        result.Value.Lines.Should().ContainSingle();
        result.Value.Lines[0].ItemName.Should().Be("Phở");
        result.Value.Lines[0].AmountWithoutVat.Should().Be(105000m); // 100000 - 0 + 5000
        result.Value.Lines[0].VatPercent.Should().Be(8m);
    }

    [Fact]
    public async Task Ticket_without_einvoice_returns_NotFound()
    {
        var handler = new GetEInvoiceDetail.Handler(_ctx);
        var result = await handler.Handle(new GetEInvoiceDetail.Query(_ticketWithoutInvoiceId), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(EInvoiceErrors.NotFound);
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Rpom.Application.Tests --filter GetEInvoiceDetailTests`
Expected: FAIL — type not defined.

- [ ] **Step 3: Implement**

```csharp
// src/Rpom.Application/EInvoicing/GetEInvoiceDetail/GetEInvoiceDetail.cs
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoicing.GetEInvoiceDetail;

public static class GetEInvoiceDetail
{
    public sealed record Query(long TicketId) : IQuery<Response>;

    public sealed record Response(Header Header, IReadOnlyList<Line> Lines);

    public sealed record Header(
        long TicketId,
        string TicketCode,
        string TableCode,
        DateTime InvoiceDate,
        int? InvoiceNumber,
        string? InvoiceSeries,
        // buyer
        string CustomerName,
        string BuyerType,
        string? TaxCode,
        string? Address,
        string? Email,
        string? PhoneNumber,
        string? Cccd,
        string? Notes,
        // money (same basis the VAN receives)
        decimal AmountWithoutVat,
        decimal VatAmount,
        decimal TotalAmount,
        // VAN result
        string Status,
        string? Mcqt,
        string? LookupCode,
        DateTime? PublishedAt,
        string? LastError);

    public sealed record Line(
        string ItemCode,
        string ItemName,
        string UomName,
        decimal Quantity,
        decimal UnitPrice,
        decimal VatPercent,
        decimal AmountWithoutVat,
        decimal VatAmount,
        decimal TotalAmount,
        int DisplayOrder);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            EInvoice? e = await db.EInvoices
                .Include(x => x.Ticket)
                .FirstOrDefaultAsync(x => x.TicketId == request.TicketId, ct);
            if (e is null) return Result.Failure<Response>(EInvoiceErrors.NotFound);

            TicketInvoice? snap = await db.TicketInvoices
                .FirstOrDefaultAsync(t => t.TicketId == request.TicketId, ct);

            var lines = snap is null
                ? new List<Line>()
                : await db.TicketInvoiceLines
                    .Where(l => l.TicketInvoiceId == snap.Id)
                    .OrderBy(l => l.DisplayOrder)
                    .Select(l => new Line(
                        l.ItemCode,
                        l.ItemName,
                        l.UomName,
                        l.Quantity,
                        l.UnitPrice,
                        l.VatPercent,
                        l.LineSubtotal - l.TotalDiscount + l.ServiceChargeAmount,
                        l.VatAmount,
                        l.TotalAmount,
                        l.DisplayOrder))
                    .ToListAsync(ct);

            var header = new Header(
                TicketId: e.TicketId,
                TicketCode: e.Ticket.Code,
                TableCode: snap != null ? snap.TableCode : string.Empty,
                InvoiceDate: e.PublishedAt ?? e.CreatedAt,
                InvoiceNumber: e.InvoiceNumber,
                InvoiceSeries: e.InvoiceSeries,
                CustomerName: e.CustomerName,
                BuyerType: e.BuyerType,
                TaxCode: e.TaxCode,
                Address: e.Address,
                Email: e.Email,
                PhoneNumber: e.PhoneNumber,
                Cccd: e.Cccd,
                Notes: e.Notes,
                AmountWithoutVat: snap == null
                    ? 0m
                    : snap.Subtotal - snap.DiscountAmount + snap.ServiceChargeAmount,
                VatAmount: snap?.VatAmount ?? 0m,
                TotalAmount: snap?.TotalAmount ?? 0m,
                Status: e.Status,
                Mcqt: e.Mcqt,
                LookupCode: e.LookupCode,
                PublishedAt: e.PublishedAt,
                LastError: e.LastError);

            return Result.Success(new Response(header, lines));
        }
    }
}
```

- [ ] **Step 4: Run test**

Run: `dotnet test tests/Rpom.Application.Tests --filter GetEInvoiceDetailTests`
Expected: PASS (2 tests).

- [ ] **Step 5: Endpoint**

```csharp
// src/Rpom.Api/Endpoints/Cashier/EInvoicing/GetEInvoiceDetailEndpoint.cs
using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.EInvoicing.GetEInvoiceDetail;

namespace Rpom.Api.Endpoints.Cashier.EInvoicing;

internal sealed class GetEInvoiceDetailEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cashier/einvoice/{ticketId:long}/detail",
                async (long ticketId, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetEInvoiceDetail.Query(ticketId), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.EInvoiceView)
            .WithTags("EInvoice")
            .WithName("GetEInvoiceDetail")
            .Produces<ApiResult<GetEInvoiceDetail.Response>>()
            .WithSummary("Chi tiết hóa đơn (header + dòng hàng) cho modal");
    }
}
```

- [ ] **Step 6: Build + commit**

```bash
dotnet build
git add src/Rpom.Application/EInvoicing/GetEInvoiceDetail/ \
        src/Rpom.Api/Endpoints/Cashier/EInvoicing/GetEInvoiceDetailEndpoint.cs \
        tests/Rpom.Application.Tests/EInvoicing/GetEInvoiceDetailTests.cs
git commit -m "feat(einvoice): invoice detail endpoint (header + lines)"
```

---

## Task A5: `GetEInvoicePdf` query + endpoint

**Files:**
- Create: `src/Rpom.Application/EInvoicing/GetEInvoicePdf/GetEInvoicePdf.cs`
- Create: `src/Rpom.Api/Endpoints/Cashier/EInvoicing/GetEInvoicePdfEndpoint.cs`
- Test: `tests/Rpom.Application.Tests/EInvoicing/GetEInvoicePdfTests.cs`

Context: `IEInvoiceGateway.GetPdfAsync(string invoiceGuid, string keyApi, CancellationToken ct) → Task<Result<byte[]>>`. `key_api` is the ticket id as a string (that is what publish sends).

- [ ] **Step 1: Write the failing test**

```csharp
// tests/Rpom.Application.Tests/EInvoicing/GetEInvoicePdfTests.cs
using FluentAssertions;
using NSubstitute;
using Rpom.Application.Abstraction.EInvoicing;
using Rpom.Application.EInvoicing.GetEInvoicePdf;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;
using Xunit;

namespace Rpom.Application.Tests.EInvoicing;

public sealed class GetEInvoicePdfTests : IAsyncLifetime
{
    // Testcontainers harness + FK seed as in EInvoicePublishServiceTests.

    [Fact]
    public async Task Published_invoice_returns_pdf_bytes()
    {
        // seed EInvoice { Status = PUBLISHED, InvoiceGuid = "guid-1" } for _ticketId
        var gateway = Substitute.For<IEInvoiceGateway>();
        gateway.GetPdfAsync("guid-1", _ticketId.ToString(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new byte[] { 1, 2, 3 }));

        var handler = new GetEInvoicePdf.Handler(_ctx, gateway);
        var result = await handler.Handle(new GetEInvoicePdf.Query(_ticketId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeEquivalentTo(new byte[] { 1, 2, 3 });
    }

    [Fact]
    public async Task Pending_invoice_returns_NotPublished()
    {
        // seed EInvoice { Status = PENDING, InvoiceGuid = null } for _pendingTicketId
        var gateway = Substitute.For<IEInvoiceGateway>();

        var handler = new GetEInvoicePdf.Handler(_ctx, gateway);
        var result = await handler.Handle(new GetEInvoicePdf.Query(_pendingTicketId), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(EInvoiceErrors.NotPublished);
        await gateway.DidNotReceiveWithAnyArgs().GetPdfAsync(default!, default!, default);
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Rpom.Application.Tests --filter GetEInvoicePdfTests`
Expected: FAIL — type not defined.

- [ ] **Step 3: Implement**

```csharp
// src/Rpom.Application/EInvoicing/GetEInvoicePdf/GetEInvoicePdf.cs
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.EInvoicing;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoicing.GetEInvoicePdf;

public static class GetEInvoicePdf
{
    public sealed record Query(long TicketId) : IQuery<byte[]>;

    internal sealed class Handler(IDbContext db, IEInvoiceGateway gateway)
        : IQueryHandler<Query, byte[]>
    {
        public async Task<Result<byte[]>> Handle(Query request, CancellationToken ct)
        {
            EInvoice? e = await db.EInvoices
                .FirstOrDefaultAsync(x => x.TicketId == request.TicketId, ct);
            if (e is null) return Result.Failure<byte[]>(EInvoiceErrors.NotFound);

            // Only a published invoice has a VAN-side document to print.
            if (e.Status != EInvoiceStatus.Published || string.IsNullOrEmpty(e.InvoiceGuid))
                return Result.Failure<byte[]>(EInvoiceErrors.NotPublished);

            string keyApi = e.TicketId.ToString(CultureInfo.InvariantCulture);
            return await gateway.GetPdfAsync(e.InvoiceGuid, keyApi, ct);
        }
    }
}
```

- [ ] **Step 4: Run test**

Run: `dotnet test tests/Rpom.Application.Tests --filter GetEInvoicePdfTests`
Expected: PASS (2 tests).

- [ ] **Step 5: Endpoint (streams the file, not an ApiResult envelope)**

```csharp
// src/Rpom.Api/Endpoints/Cashier/EInvoicing/GetEInvoicePdfEndpoint.cs
using MediatR;
using Rpom.Application.Access;
using Rpom.Application.EInvoicing.GetEInvoicePdf;

namespace Rpom.Api.Endpoints.Cashier.EInvoicing;

internal sealed class GetEInvoicePdfEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cashier/einvoice/{ticketId:long}/pdf",
                async (long ticketId, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetEInvoicePdf.Query(ticketId), ct);
                    return result.IsSuccess
                        ? Results.File(result.Value, "application/pdf", $"hoadon-{ticketId}.pdf")
                        : Results.Problem(title: result.Error.Code, detail: result.Error.Description,
                            statusCode: StatusCodes.Status409Conflict);
                })
            .RequireAuthorization(Permissions.EInvoiceView)
            .WithTags("EInvoice")
            .WithName("GetEInvoicePdf")
            .Produces<FileResult>(StatusCodes.Status200OK, "application/pdf")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Tải PDF hóa đơn từ MInvoice (chỉ khi đã phát hành)");
    }
}
```

> If `FileResult` is not in scope in Minimal APIs, drop the `.Produces<FileResult>(...)` line and keep
> `.Produces(StatusCodes.Status200OK, contentType: "application/pdf")`. Compile first, then adjust.

- [ ] **Step 6: Build, full test, commit**

```bash
dotnet build
dotnet test
git add src/Rpom.Application/EInvoicing/GetEInvoicePdf/ \
        src/Rpom.Api/Endpoints/Cashier/EInvoicing/GetEInvoicePdfEndpoint.cs \
        tests/Rpom.Application.Tests/EInvoicing/GetEInvoicePdfTests.cs
git commit -m "feat(einvoice): stream invoice PDF from MInvoice"
```

---

# PART B — FRONTEND (`/Users/tuyetlangsa/CapstoneProject/Operations-Management-System-FE`)

Conventions (verified): `src/services/api.ts` exposes `api.get/post/put/delete<T>()` returning
`Promise<BaseResponse<T>>` where `BaseResponse<T>` is `{ isSuccess: true, data: T, ... } | { isSuccess: false, message, ... }`.
Callers branch on `isSuccess`, never try/catch. Pages live in `src/pages/<Name>Page/` with an
`index.ts` re-export. Routes are declared in `src/config/router.tsx` with a `handle: { pageCode }`,
and route constants in `src/constants/routes.ts`.

## Task B1: `einvoiceService.ts`

**Files:**
- Create: `src/services/einvoiceService.ts`
- Modify: `src/services/index.ts` (add the re-export line, matching the existing style)

- [ ] **Step 1: Create the service**

```ts
// src/services/einvoiceService.ts
import { api } from './api'
import type { BaseResponse } from './httpTypes'

/** Server-paged envelope returned by Rpom (`Page<T>`, 1-indexed). */
export interface PagedResult<T> {
  items: T[]
  pageNumber: number
  pageSize: number
  totalCount: number
  totalPages: number
}

export type EInvoiceStatus = 'PENDING' | 'PUBLISHING' | 'PUBLISHED' | 'FAILED' | 'CANCELLED'

// ─── Ticket list (danh sách phiếu) ────────────────────────────────────────────

export interface TicketListRow {
  ticketId: number
  ticketCode: string
  tableId: number
  tableCode: string
  areaId: number
  areaName: string
  counterId: number
  counterName: string
  status: string
  guestCount: number
  waiterName: string | null
  openedAt: string
  closedAt: string | null
  totalAmount: number
  paidAmount: number
  remainingAmount: number
  paymentMethods: string
  orderItemCount: number
  subtotal: number
  discountAmount: number
  discountPercent: number
  vatAmount: number
  vatPercent: number
  serviceChargeAmount: number
  serviceChargePercent: number
  notes: string | null
  closedByName: string | null
  eInvoiceNumber: number | null
  eInvoiceSeries: string | null
  eInvoiceStatus: EInvoiceStatus | null
  eInvoiceTaxCode: string | null
}

export interface TicketListParams {
  status?: string
  fromDate?: string
  toDate?: string
  search?: string
  pageNumber?: number
  pageSize?: number
}

export function listTickets(p: TicketListParams): Promise<BaseResponse<PagedResult<TicketListRow>>> {
  return api.get<PagedResult<TicketListRow>>('/api/cashier/tickets', {
    params: {
      status: p.status,
      fromDate: p.fromDate,
      toDate: p.toDate,
      search: p.search,
      pageNumber: p.pageNumber ?? 1,
      pageSize: p.pageSize ?? 50,
    },
  })
}

// ─── E-invoice list (danh sách hóa đơn) ───────────────────────────────────────

export interface EInvoiceListRow {
  ticketId: number
  invoiceDate: string
  invoiceNumber: number | null
  ticketCode: string
  taxCode: string | null
  companyName: string | null
  address: string | null
  amountWithoutVat: number
  vatAmount: number
  totalAmount: number
  mcqt: string | null
  invoiceSeries: string | null
  customerName: string
  lookupCode: string | null
  status: EInvoiceStatus
  notes: string | null
}

export interface EInvoiceListParams {
  fromDate?: string
  toDate?: string
  search?: string
  status?: EInvoiceStatus
  pageNumber?: number
  pageSize?: number
}

export function listEInvoices(
  p: EInvoiceListParams,
): Promise<BaseResponse<PagedResult<EInvoiceListRow>>> {
  return api.get<PagedResult<EInvoiceListRow>>('/api/cashier/einvoices', {
    params: {
      fromDate: p.fromDate,
      toDate: p.toDate,
      search: p.search,
      status: p.status,
      pageNumber: p.pageNumber ?? 1,
      pageSize: p.pageSize ?? 50,
    },
  })
}

// ─── Invoice detail (modal) ───────────────────────────────────────────────────

export interface EInvoiceHeader {
  ticketId: number
  ticketCode: string
  tableCode: string
  invoiceDate: string
  invoiceNumber: number | null
  invoiceSeries: string | null
  customerName: string
  buyerType: 'INDIVIDUAL' | 'COMPANY'
  taxCode: string | null
  address: string | null
  email: string | null
  phoneNumber: string | null
  cccd: string | null
  notes: string | null
  amountWithoutVat: number
  vatAmount: number
  totalAmount: number
  status: EInvoiceStatus
  mcqt: string | null
  lookupCode: string | null
  publishedAt: string | null
  lastError: string | null
}

export interface EInvoiceLine {
  itemCode: string
  itemName: string
  uomName: string
  quantity: number
  unitPrice: number
  vatPercent: number
  amountWithoutVat: number
  vatAmount: number
  totalAmount: number
  displayOrder: number
}

export interface EInvoiceDetail {
  header: EInvoiceHeader
  lines: EInvoiceLine[]
}

export function getEInvoiceDetail(ticketId: number): Promise<BaseResponse<EInvoiceDetail>> {
  return api.get<EInvoiceDetail>(`/api/cashier/einvoice/${ticketId}/detail`)
}

// ─── Buyer lookup + update + publish ──────────────────────────────────────────

export interface TaxpayerInfo {
  taxCode: string
  companyName: string
  address: string
}

/** Look a company up by tax code (goes through QuickMasterAPI). */
export function lookupBuyerByTaxCode(taxCode: string): Promise<BaseResponse<TaxpayerInfo>> {
  return api.get<TaxpayerInfo>('/api/cashier/einvoice/lookup', { params: { taxCode } })
}

export interface UpdateBuyerRequest {
  customerName: string
  taxCode?: string | null
  address?: string | null
  email?: string | null
  phoneNumber?: string | null
  cccd?: string | null
}

export function updateEInvoiceBuyer(
  ticketId: number,
  body: UpdateBuyerRequest,
): Promise<BaseResponse<{ ticketId: number; buyerType: string }>> {
  return api.put<{ ticketId: number; buyerType: string }>(
    `/api/cashier/einvoice/${ticketId}/buyer`,
    body,
  )
}

/** Publish now — skips the grace window / retries a FAILED invoice. */
export function publishEInvoiceNow(
  ticketId: number,
): Promise<BaseResponse<{ ticketId: number; status: EInvoiceStatus }>> {
  return api.post<{ ticketId: number; status: EInvoiceStatus }>(
    `/api/cashier/einvoice/${ticketId}/publish`,
  )
}

// ─── PDF ──────────────────────────────────────────────────────────────────────

/** Fetches the PDF as a blob URL. Caller must URL.revokeObjectURL() when done. */
export async function fetchEInvoicePdfUrl(ticketId: number): Promise<string> {
  const token = localStorage.getItem(STORAGE_KEYS.ACCESS_TOKEN)
  const res = await fetch(`${env.apiBaseUrl}/api/cashier/einvoice/${ticketId}/pdf`, {
    headers: token ? { Authorization: `Bearer ${token}` } : undefined,
  })
  if (!res.ok) throw new Error('Không tải được PDF hóa đơn')
  const blob = await res.blob()
  return URL.createObjectURL(blob)
}
```

> The last function needs the same auth header the `api` wrapper attaches. Open `src/services/api.ts`
> and copy EXACTLY how it reads the token (it imports `STORAGE_KEYS` from `@/constants/storage` and
> `env` from `@/config`) — add the matching imports at the top of this file. If `api` exposes a way to
> request a blob, prefer that over a raw `fetch`.

- [ ] **Step 2: Re-export**

Add to `src/services/index.ts`, matching the file's existing export style (e.g. `export * from './einvoiceService'`).

- [ ] **Step 3: Typecheck + commit**

```bash
npm run build
git add src/services/einvoiceService.ts src/services/index.ts
git commit -m "feat(einvoice): frontend service for ticket/invoice lists, detail, publish, pdf"
```

---

## Task B2: Routes + header button

**Files:**
- Modify: `src/constants/routes.ts`
- Modify: `src/config/router.tsx`
- Modify: `src/utils/routePageAccess.ts`
- Modify: `src/components/AppHeader/AppHeader.tsx`

- [ ] **Step 1: Route constants**

In `src/constants/routes.ts`, add inside the `ROUTES` object:

```ts
  /** Thu ngân — danh sách phiếu (bill đã đóng) để xuất hóa đơn tài chính. */
  CASHIER_TICKET_LIST: '/danh-sach-phieu',
  /** Thu ngân — danh sách hóa đơn điện tử. */
  CASHIER_EINVOICE_LIST: '/danh-sach-hoa-don',
```

- [ ] **Step 2: Page-access codes**

Open `src/utils/routePageAccess.ts`. It references `ROUTE_PAGE_CODES.CASHIER_FLOOR_PLAN` etc. Find where
`ROUTE_PAGE_CODES` is DEFINED (grep for `ROUTE_PAGE_CODES` across `src/`), add two codes following the
existing naming, e.g. `CASHIER_TICKET_LIST` and `CASHIER_EINVOICE_LIST`, and add them to the cashier
persona's allowed list in the same file (next to `CASHIER_FLOOR_PLAN`, `CASHIER_MENU`, `CASHIER_CASH_DRAWER`).
Use the exact shape you find — do not invent a new mechanism.

- [ ] **Step 3: Router entries**

In `src/config/router.tsx`, add two top-level routes next to `ROUTES.TABLE_MAP`, wrapped the same way
(`ProtectedRoute` → `PageAccessRoute`), rendering the new pages:

```tsx
  {
    path: ROUTES.CASHIER_TICKET_LIST,
    handle: { pageCode: ROUTE_PAGE_CODES.CASHIER_TICKET_LIST },
    element: (
      <ProtectedRoute>
        <PageAccessRoute>
          <TicketListPage />
        </PageAccessRoute>
      </ProtectedRoute>
    ),
  },
  {
    path: ROUTES.CASHIER_EINVOICE_LIST,
    handle: { pageCode: ROUTE_PAGE_CODES.CASHIER_EINVOICE_LIST },
    element: (
      <ProtectedRoute>
        <PageAccessRoute>
          <EInvoiceListPage />
        </PageAccessRoute>
      </ProtectedRoute>
    ),
  },
```
Add the imports for `TicketListPage` / `EInvoiceListPage` alongside the existing page imports.

- [ ] **Step 4: Header button**

In `src/components/AppHeader/AppHeader.tsx`, add a button that navigates to `ROUTES.CASHIER_TICKET_LIST`,
labelled **"Danh sách phiếu"**. Match the surrounding button markup/styling exactly (read the file first;
it already uses `useNavigate()` and `ROUTES`). Show it only for the cashier context the same way other
cashier-only header actions are gated in that file.

- [ ] **Step 5: Build + commit**

```bash
npm run build
git add src/constants/routes.ts src/config/router.tsx src/utils/routePageAccess.ts \
        src/components/AppHeader/AppHeader.tsx
git commit -m "feat(cashier): route + header entry for ticket and invoice lists"
```

---

## Task B3: `EInvoiceModal` (shared component)

**Files:**
- Create: `src/components/EInvoiceModal/EInvoiceModal.tsx`
- Create: `src/components/EInvoiceModal/index.ts`

Behaviour (per spec §5.4):
- Props: `{ ticketId: number; open: boolean; onClose: () => void; onChanged?: () => void }`.
- On open → `getEInvoiceDetail(ticketId)`.
- Two tabs: **Thông tin hóa đơn VAT** and **Chi tiết hàng hóa đơn**.
- Buyer fields disabled when `status` is `PUBLISHED` or `CANCELLED`.
- Buttons: **Lưu** (`updateEInvoiceBuyer`) · **Xem** (`fetchEInvoicePdfUrl`, disabled unless `status === 'PUBLISHED'`) · **Xuất hóa đơn** (`publishEInvoiceNow`) · **Đóng**.
- Red note `*Chưa xuất hóa đơn điện tử` when `status !== 'PUBLISHED'`.
- After Lưu / Xuất hóa đơn succeed → re-fetch the detail and call `onChanged?.()`.

- [ ] **Step 1: Component**

```tsx
// src/components/EInvoiceModal/EInvoiceModal.tsx
import { useCallback, useEffect, useState } from 'react'
import {
  fetchEInvoicePdfUrl,
  getEInvoiceDetail,
  lookupBuyerByTaxCode,
  publishEInvoiceNow,
  updateEInvoiceBuyer,
  type EInvoiceDetail,
} from '@/services/einvoiceService'

interface Props {
  ticketId: number
  open: boolean
  onClose: () => void
  onChanged?: () => void
}

type Tab = 'vat' | 'lines'

export function EInvoiceModal({ ticketId, open, onClose, onChanged }: Props) {
  const [tab, setTab] = useState<Tab>('vat')
  const [detail, setDetail] = useState<EInvoiceDetail | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [pdfUrl, setPdfUrl] = useState<string | null>(null)

  // editable buyer fields
  const [customerName, setCustomerName] = useState('')
  const [taxCode, setTaxCode] = useState('')
  const [companyAddress, setCompanyAddress] = useState('')
  const [email, setEmail] = useState('')
  const [notes, setNotes] = useState('')

  const load = useCallback(async () => {
    const res = await getEInvoiceDetail(ticketId)
    if (!res.isSuccess) {
      setError(res.message)
      return
    }
    setDetail(res.data)
    setCustomerName(res.data.header.customerName)
    setTaxCode(res.data.header.taxCode ?? '')
    setCompanyAddress(res.data.header.address ?? '')
    setEmail(res.data.header.email ?? '')
    setNotes(res.data.header.notes ?? '')
    setError(null)
  }, [ticketId])

  useEffect(() => {
    if (open) void load()
  }, [open, load])

  useEffect(() => {
    return () => {
      if (pdfUrl) URL.revokeObjectURL(pdfUrl)
    }
  }, [pdfUrl])

  if (!open) return null

  const status = detail?.header.status
  const isPublished = status === 'PUBLISHED'
  const locked = isPublished || status === 'CANCELLED'

  const handleLookup = async () => {
    if (!taxCode.trim()) return
    setBusy(true)
    const res = await lookupBuyerByTaxCode(taxCode.trim())
    setBusy(false)
    if (!res.isSuccess) {
      setError(res.message)
      return
    }
    setCustomerName(res.data.companyName)
    setCompanyAddress(res.data.address)
    setError(null)
  }

  const handleSave = async () => {
    setBusy(true)
    const res = await updateEInvoiceBuyer(ticketId, {
      customerName,
      taxCode: taxCode.trim() || null,
      address: companyAddress || null,
      email: email || null,
    })
    setBusy(false)
    if (!res.isSuccess) {
      setError(res.message)
      return
    }
    await load()
    onChanged?.()
  }

  const handlePublish = async () => {
    setBusy(true)
    const res = await publishEInvoiceNow(ticketId)
    setBusy(false)
    if (!res.isSuccess) {
      setError(res.message)
      return
    }
    await load()
    onChanged?.()
  }

  const handleView = async () => {
    setBusy(true)
    try {
      const url = await fetchEInvoicePdfUrl(ticketId)
      setPdfUrl(url)
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/40">
      <div className="flex max-h-[90vh] w-[1100px] flex-col rounded bg-white shadow-xl">
        {/* tabs */}
        <div className="flex items-center gap-2 bg-[#1e4b7a] px-3 py-2 text-white">
          <button
            className={tab === 'vat' ? 'bg-white px-3 py-1 text-[#1e4b7a]' : 'px-3 py-1'}
            onClick={() => setTab('vat')}
          >
            Thông tin hóa đơn VAT
          </button>
          <button
            className={tab === 'lines' ? 'bg-white px-3 py-1 text-[#1e4b7a]' : 'px-3 py-1'}
            onClick={() => setTab('lines')}
          >
            Chi tiết hàng hóa đơn
          </button>
          <button className="ml-auto px-2" onClick={onClose} aria-label="Đóng">
            ✕
          </button>
        </div>

        <div className="flex-1 overflow-auto p-4">
          {error && <p className="mb-2 text-red-600">{error}</p>}
          {!detail && <p>Đang tải…</p>}

          {detail && tab === 'vat' && (
            <div className="grid grid-cols-[320px_1fr] gap-4">
              {/* left: ticket */}
              <table className="w-full text-sm">
                <thead className="bg-[#f26d6d] text-white">
                  <tr>
                    <th className="p-1 text-left">Số phiếu</th>
                    <th className="p-1 text-left">Bàn</th>
                    <th className="p-1 text-right">Tổng tiền</th>
                  </tr>
                </thead>
                <tbody>
                  <tr>
                    <td className="p-1">{detail.header.ticketCode}</td>
                    <td className="p-1">{detail.header.tableCode}</td>
                    <td className="p-1 text-right">
                      {detail.header.totalAmount.toLocaleString('vi-VN')}
                    </td>
                  </tr>
                </tbody>
              </table>

              {/* right: buyer + money + VAN result */}
              <div className="space-y-3">
                <fieldset className="rounded border p-3">
                  <legend className="px-1 text-red-600">Hóa đơn điện tử</legend>
                  <div className="grid grid-cols-2 gap-2 text-sm">
                    <label>
                      Mã số thuế
                      <div className="flex gap-1">
                        <input
                          className="w-full border px-2 py-1"
                          value={taxCode}
                          disabled={locked}
                          onChange={(e) => setTaxCode(e.target.value)}
                        />
                        <button
                          className="border px-2"
                          disabled={locked || busy}
                          onClick={handleLookup}
                        >
                          Tra cứu
                        </button>
                      </div>
                    </label>
                    <label>
                      Tên người mua / công ty
                      <input
                        className="w-full border px-2 py-1"
                        value={customerName}
                        disabled={locked}
                        onChange={(e) => setCustomerName(e.target.value)}
                      />
                    </label>
                    <label className="col-span-2">
                      Địa chỉ
                      <input
                        className="w-full border px-2 py-1"
                        value={companyAddress}
                        disabled={locked}
                        onChange={(e) => setCompanyAddress(e.target.value)}
                      />
                    </label>
                    <label>
                      Email
                      <input
                        className="w-full border px-2 py-1"
                        value={email}
                        disabled={locked}
                        onChange={(e) => setEmail(e.target.value)}
                      />
                    </label>
                    <label>
                      Số hóa đơn
                      <input
                        className="w-full border bg-gray-100 px-2 py-1"
                        value={detail.header.invoiceNumber ?? ''}
                        readOnly
                      />
                    </label>
                  </div>
                </fieldset>

                <div className="grid grid-cols-2 gap-3">
                  <fieldset className="rounded border p-3 text-sm">
                    <legend className="px-1 text-red-600">Thông tin thanh toán</legend>
                    <p>Tiền trước thuế: {detail.header.amountWithoutVat.toLocaleString('vi-VN')}</p>
                    <p>Thuế: {detail.header.vatAmount.toLocaleString('vi-VN')}</p>
                    <p>Tiền sau thuế: {detail.header.totalAmount.toLocaleString('vi-VN')}</p>
                  </fieldset>
                  <fieldset className="rounded border p-3 text-sm">
                    <legend className="px-1 text-red-600">Thông tin khác</legend>
                    <p>Mã cơ quan thuế: {detail.header.mcqt ?? '—'}</p>
                    <p>Mã tra cứu: {detail.header.lookupCode ?? '—'}</p>
                    <p>Ký hiệu: {detail.header.invoiceSeries ?? '—'}</p>
                  </fieldset>
                </div>

                {!isPublished && (
                  <p className="text-right text-red-600">*Chưa xuất hóa đơn điện tử</p>
                )}
              </div>
            </div>
          )}

          {detail && tab === 'lines' && (
            <table className="w-full text-sm">
              <thead className="bg-[#f26d6d] text-white">
                <tr>
                  <th className="p-1 text-left">Mã</th>
                  <th className="p-1 text-left">Tên hàng</th>
                  <th className="p-1 text-left">ĐVT</th>
                  <th className="p-1 text-right">SL</th>
                  <th className="p-1 text-right">Đơn giá</th>
                  <th className="p-1 text-right">% VAT</th>
                  <th className="p-1 text-right">Tiền trước thuế</th>
                  <th className="p-1 text-right">Thuế</th>
                </tr>
              </thead>
              <tbody>
                {detail.lines.map((l) => (
                  <tr key={`${l.itemCode}-${l.displayOrder}`} className="border-b">
                    <td className="p-1">{l.itemCode}</td>
                    <td className="p-1">{l.itemName}</td>
                    <td className="p-1">{l.uomName}</td>
                    <td className="p-1 text-right">{l.quantity}</td>
                    <td className="p-1 text-right">{l.unitPrice.toLocaleString('vi-VN')}</td>
                    <td className="p-1 text-right">{l.vatPercent}</td>
                    <td className="p-1 text-right">
                      {l.amountWithoutVat.toLocaleString('vi-VN')}
                    </td>
                    <td className="p-1 text-right">{l.vatAmount.toLocaleString('vi-VN')}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </div>

        {/* footer buttons */}
        <div className="flex justify-center gap-2 border-t p-3">
          <button
            className="rounded bg-emerald-500 px-4 py-2 text-white disabled:opacity-50"
            disabled={locked || busy}
            onClick={handleSave}
          >
            Lưu
          </button>
          <button
            className="rounded bg-cyan-500 px-4 py-2 text-white disabled:opacity-50"
            disabled={!isPublished || busy}
            title={isPublished ? undefined : 'Chưa xuất hóa đơn điện tử'}
            onClick={handleView}
          >
            Xem
          </button>
          <button
            className="rounded bg-[#1e4b7a] px-4 py-2 text-white disabled:opacity-50"
            disabled={isPublished || busy}
            onClick={handlePublish}
          >
            Xuất hóa đơn
          </button>
          <button className="rounded bg-red-500 px-4 py-2 text-white" onClick={onClose}>
            Đóng
          </button>
        </div>
      </div>

      {/* PDF sub-modal */}
      {pdfUrl && (
        <div className="fixed inset-0 z-[60] flex items-center justify-center bg-black/60">
          <div className="flex h-[90vh] w-[900px] flex-col rounded bg-white">
            <div className="flex items-center justify-between border-b p-2">
              <span className="font-semibold">Xem hóa đơn</span>
              <div className="flex gap-2">
                <a className="rounded bg-emerald-500 px-3 py-1 text-white" href={pdfUrl} download>
                  Tải về
                </a>
                <button
                  className="rounded bg-red-500 px-3 py-1 text-white"
                  onClick={() => {
                    URL.revokeObjectURL(pdfUrl)
                    setPdfUrl(null)
                  }}
                >
                  Đóng
                </button>
              </div>
            </div>
            <iframe className="flex-1" src={pdfUrl} title="Hóa đơn PDF" />
          </div>
        </div>
      )}
    </div>
  )
}
```

> Styling: this uses Tailwind utility classes because the project already uses `@tailwindcss/vite`
> (see `vite.config.ts`). Before writing, open one existing modal (e.g.
> `src/components/SplitTicketModal/`) and MATCH its structural/styling conventions — reuse a shared
> modal shell/Button component if one exists rather than hand-rolling the overlay.

- [ ] **Step 2: Barrel export**

```ts
// src/components/EInvoiceModal/index.ts
export { EInvoiceModal } from './EInvoiceModal'
```

- [ ] **Step 3: Build + commit**

```bash
npm run build
git add src/components/EInvoiceModal/
git commit -m "feat(einvoice): shared invoice modal with lookup, publish, pdf viewer"
```

---

## Task B4: `TicketListPage` (Danh sách phiếu)

**Files:**
- Create: `src/pages/TicketListPage/TicketListPage.tsx`
- Create: `src/pages/TicketListPage/index.ts`
- Modify: `src/pages/index.ts` (re-export, matching existing style)

Layout (spec §5.1–5.2, §4.1):
- Header row: title "Danh sách phiếu" + buttons **[Làm mới] [Danh sách hóa đơn] [Quay về]**.
- Filter row: `Tìm kiếm` · `Từ ngày` · `Đến ngày` · status dropdown (default `CLOSED`).
- Grid with the 25 columns of spec §4.1 (STT is the row index).
- Selecting a row: highlight + enable **[Xuất hóa đơn tài chính]** → opens `EInvoiceModal`.
- Bottom panel with 2 tabs: **Chi tiết hàng hóa** (lines of the selected ticket, from
  `getEInvoiceDetail(...).lines`) and **Chi tiết thanh toán** (from the existing
  `getTicketPayments` in `cashierTicketService.ts` — grep it; if the function has a different name,
  use the real one).

- [ ] **Step 1: Page**

```tsx
// src/pages/TicketListPage/TicketListPage.tsx
import { useCallback, useEffect, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { ROUTES } from '@/constants/routes'
import { EInvoiceModal } from '@/components/EInvoiceModal'
import { listTickets, type TicketListRow } from '@/services/einvoiceService'

const TICKET_STATUSES = [
  { value: 'CLOSED', label: 'Đã đóng' },
  { value: '', label: 'Tất cả' },
  { value: 'OPEN', label: 'Đang mở' },
  { value: 'CANCELLED', label: 'Đã hủy' },
]

const EINVOICE_LABEL: Record<string, { text: string; cls: string }> = {
  PENDING: { text: 'Chờ xuất', cls: 'bg-blue-100 text-blue-700' },
  PUBLISHING: { text: 'Đang xuất', cls: 'bg-violet-100 text-violet-700' },
  PUBLISHED: { text: 'Đã xuất', cls: 'bg-emerald-100 text-emerald-700' },
  FAILED: { text: 'Xuất lỗi', cls: 'bg-amber-100 text-amber-700' },
  CANCELLED: { text: 'Đã hủy', cls: 'bg-red-100 text-red-700' },
}

function todayStart(): string {
  const d = new Date()
  d.setHours(0, 0, 0, 0)
  return d.toISOString()
}
function todayEnd(): string {
  const d = new Date()
  d.setHours(23, 59, 59, 999)
  return d.toISOString()
}

export function TicketListPage() {
  const navigate = useNavigate()
  const [rows, setRows] = useState<TicketListRow[]>([])
  const [loading, setLoading] = useState(false)
  const [search, setSearch] = useState('')
  const [status, setStatus] = useState('CLOSED')
  const [fromDate, setFromDate] = useState(todayStart())
  const [toDate, setToDate] = useState(todayEnd())
  const [selected, setSelected] = useState<TicketListRow | null>(null)
  const [modalOpen, setModalOpen] = useState(false)

  const load = useCallback(async () => {
    setLoading(true)
    const res = await listTickets({
      status: status || undefined,
      search: search || undefined,
      fromDate,
      toDate,
      pageSize: 100,
    })
    setLoading(false)
    if (res.isSuccess) setRows(res.data.items)
  }, [status, search, fromDate, toDate])

  useEffect(() => {
    void load()
  }, [load])

  return (
    <div className="flex h-full flex-col">
      {/* header */}
      <div className="flex items-center gap-2 border-b bg-white p-2">
        <h1 className="mr-auto text-lg font-semibold">Danh sách phiếu</h1>
        <button className="rounded bg-emerald-500 px-3 py-2 text-white" onClick={() => void load()}>
          Làm mới
        </button>
        <button
          className="rounded bg-rose-400 px-3 py-2 text-white"
          onClick={() => navigate(ROUTES.CASHIER_EINVOICE_LIST)}
        >
          Danh sách hóa đơn
        </button>
        <button
          className="rounded bg-red-500 px-3 py-2 text-white"
          onClick={() => navigate(ROUTES.TABLE_MAP)}
        >
          Quay về
        </button>
      </div>

      {/* filters */}
      <div className="flex flex-wrap items-center gap-3 border-b bg-gray-50 p-2 text-sm">
        <label>
          Tìm kiếm{' '}
          <input
            className="border px-2 py-1"
            value={search}
            placeholder="Mã phiếu"
            onChange={(e) => setSearch(e.target.value)}
          />
        </label>
        <label>
          Từ ngày{' '}
          <input
            type="datetime-local"
            className="border px-2 py-1"
            value={fromDate.slice(0, 16)}
            onChange={(e) => setFromDate(new Date(e.target.value).toISOString())}
          />
        </label>
        <label>
          Đến ngày{' '}
          <input
            type="datetime-local"
            className="border px-2 py-1"
            value={toDate.slice(0, 16)}
            onChange={(e) => setToDate(new Date(e.target.value).toISOString())}
          />
        </label>
        <label className="ml-auto">
          Trạng thái{' '}
          <select
            className="border px-2 py-1"
            value={status}
            onChange={(e) => setStatus(e.target.value)}
          >
            {TICKET_STATUSES.map((s) => (
              <option key={s.value} value={s.value}>
                {s.label}
              </option>
            ))}
          </select>
        </label>
        <button
          className="rounded bg-[#1e4b7a] px-3 py-2 text-white disabled:opacity-50"
          disabled={!selected}
          onClick={() => setModalOpen(true)}
        >
          Xuất hóa đơn tài chính
        </button>
      </div>

      {/* grid */}
      <div className="flex-1 overflow-auto">
        <table className="min-w-max text-sm">
          <thead className="sticky top-0 bg-[#1e4b7a] text-white">
            <tr>
              {[
                'STT', 'Số phiếu', 'Số hóa đơn', 'Dãy HĐ', 'MST khách hàng', 'Trạng thái hóa đơn',
                'Khu', 'Bàn', 'Tổng tiền', 'Đã trả', 'Còn lại', 'Tiền hàng', 'Giảm', 'Thuế',
                'Phí phục vụ', '% Giảm', '% VAT', '% Dịch vụ', 'Thu ngân', 'Phục vụ', 'SL khách',
                'TG tạo', 'T.Gian đóng', 'Ghi chú', 'Trạng thái phiếu',
              ].map((h) => (
                <th key={h} className="whitespace-nowrap border-r px-2 py-1 text-left">
                  {h}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {loading && (
              <tr>
                <td className="p-2" colSpan={25}>
                  Đang tải…
                </td>
              </tr>
            )}
            {!loading && rows.length === 0 && (
              <tr>
                <td className="p-2" colSpan={25}>
                  Không có dữ liệu
                </td>
              </tr>
            )}
            {rows.map((r, i) => {
              const badge = r.eInvoiceStatus ? EINVOICE_LABEL[r.eInvoiceStatus] : null
              return (
                <tr
                  key={r.ticketId}
                  className={`cursor-pointer border-b ${
                    selected?.ticketId === r.ticketId ? 'bg-blue-100' : 'hover:bg-gray-50'
                  }`}
                  onClick={() => setSelected(r)}
                  onDoubleClick={() => {
                    setSelected(r)
                    setModalOpen(true)
                  }}
                >
                  <td className="px-2 py-1">{i + 1}</td>
                  <td className="px-2 py-1">{r.ticketCode}</td>
                  <td className="px-2 py-1">{r.eInvoiceNumber ?? ''}</td>
                  <td className="px-2 py-1">{r.eInvoiceSeries ?? ''}</td>
                  <td className="px-2 py-1">{r.eInvoiceTaxCode ?? ''}</td>
                  <td className="px-2 py-1">
                    {badge ? (
                      <span className={`rounded px-2 py-0.5 text-xs ${badge.cls}`}>{badge.text}</span>
                    ) : (
                      <span className="rounded bg-gray-100 px-2 py-0.5 text-xs text-gray-600">
                        Chưa tạo
                      </span>
                    )}
                  </td>
                  <td className="px-2 py-1">{r.areaName}</td>
                  <td className="px-2 py-1">{r.tableCode}</td>
                  <td className="px-2 py-1 text-right">{r.totalAmount.toLocaleString('vi-VN')}</td>
                  <td className="px-2 py-1 text-right">{r.paidAmount.toLocaleString('vi-VN')}</td>
                  <td className="px-2 py-1 text-right">
                    {r.remainingAmount.toLocaleString('vi-VN')}
                  </td>
                  <td className="px-2 py-1 text-right">{r.subtotal.toLocaleString('vi-VN')}</td>
                  <td className="px-2 py-1 text-right">{r.discountAmount.toLocaleString('vi-VN')}</td>
                  <td className="px-2 py-1 text-right">{r.vatAmount.toLocaleString('vi-VN')}</td>
                  <td className="px-2 py-1 text-right">
                    {r.serviceChargeAmount.toLocaleString('vi-VN')}
                  </td>
                  <td className="px-2 py-1 text-right">{r.discountPercent}</td>
                  <td className="px-2 py-1 text-right">{r.vatPercent}</td>
                  <td className="px-2 py-1 text-right">{r.serviceChargePercent}</td>
                  <td className="px-2 py-1">{r.closedByName ?? ''}</td>
                  <td className="px-2 py-1">{r.waiterName ?? ''}</td>
                  <td className="px-2 py-1 text-right">{r.guestCount}</td>
                  <td className="px-2 py-1">{new Date(r.openedAt).toLocaleString('vi-VN')}</td>
                  <td className="px-2 py-1">
                    {r.closedAt ? new Date(r.closedAt).toLocaleString('vi-VN') : ''}
                  </td>
                  <td className="px-2 py-1">{r.notes ?? ''}</td>
                  <td className="px-2 py-1">{r.status}</td>
                </tr>
              )
            })}
          </tbody>
        </table>
      </div>

      {selected && (
        <EInvoiceModal
          ticketId={selected.ticketId}
          open={modalOpen}
          onClose={() => setModalOpen(false)}
          onChanged={() => void load()}
        />
      )}
    </div>
  )
}
```

- [ ] **Step 2: Bottom detail panel (2 tabs)**

Below the grid (above the modal render), add a panel that appears when a row is selected, with tabs
**Chi tiết hàng hóa** and **Chi tiết thanh toán**:
- *Chi tiết hàng hóa* → `getEInvoiceDetail(selected.ticketId)` → render `lines` (same columns as the
  modal's line tab: Mã · Tên hàng · ĐVT · SL · Đơn giá · % VAT · Tiền trước thuế · Thuế · Tổng).
- *Chi tiết thanh toán* → call the EXISTING payments API. Grep `src/services/cashierTicketService.ts`
  for the function that fetches a ticket's payments (the BE endpoint is
  `GET /api/cashier/tickets/{ticketId}/payments`, use case `GetTicketPayments`). Render: Phương thức ·
  Số tiền · Trạng thái · Thời gian · Mã giao dịch · Ghi chú.
Fetch the panel data in a `useEffect` keyed on `selected?.ticketId` and the active panel tab.

- [ ] **Step 3: Barrel + re-export**

```ts
// src/pages/TicketListPage/index.ts
export { TicketListPage } from './TicketListPage'
```
Add `export * from './TicketListPage'` to `src/pages/index.ts` (match the file's existing style).

- [ ] **Step 4: Build + commit**

```bash
npm run build
git add src/pages/TicketListPage/ src/pages/index.ts
git commit -m "feat(cashier): danh sách phiếu screen with invoice columns and detail tabs"
```

---

## Task B5: `EInvoiceListPage` (Danh sách hóa đơn)

**Files:**
- Create: `src/pages/EInvoiceListPage/EInvoiceListPage.tsx`
- Create: `src/pages/EInvoiceListPage/index.ts`
- Modify: `src/pages/index.ts`

- [ ] **Step 1: Page**

```tsx
// src/pages/EInvoiceListPage/EInvoiceListPage.tsx
import { useCallback, useEffect, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { ROUTES } from '@/constants/routes'
import { EInvoiceModal } from '@/components/EInvoiceModal'
import {
  listEInvoices,
  type EInvoiceListRow,
  type EInvoiceStatus,
} from '@/services/einvoiceService'

const STATUS_OPTIONS: { value: '' | EInvoiceStatus; label: string }[] = [
  { value: '', label: 'Tất cả' },
  { value: 'PENDING', label: 'Chờ xuất' },
  { value: 'PUBLISHING', label: 'Đang xuất' },
  { value: 'PUBLISHED', label: 'Đã xuất' },
  { value: 'FAILED', label: 'Xuất lỗi' },
  { value: 'CANCELLED', label: 'Đã hủy' },
]

const BADGE: Record<EInvoiceStatus, { text: string; cls: string }> = {
  PENDING: { text: 'Chờ xuất', cls: 'bg-blue-100 text-blue-700' },
  PUBLISHING: { text: 'Đang xuất', cls: 'bg-violet-100 text-violet-700' },
  PUBLISHED: { text: 'Đã xuất', cls: 'bg-emerald-100 text-emerald-700' },
  FAILED: { text: 'Xuất lỗi', cls: 'bg-amber-100 text-amber-700' },
  CANCELLED: { text: 'Đã hủy', cls: 'bg-red-100 text-red-700' },
}

function todayStart(): string {
  const d = new Date()
  d.setHours(0, 0, 0, 0)
  return d.toISOString()
}
function todayEnd(): string {
  const d = new Date()
  d.setHours(23, 59, 59, 999)
  return d.toISOString()
}

export function EInvoiceListPage() {
  const navigate = useNavigate()
  const [rows, setRows] = useState<EInvoiceListRow[]>([])
  const [loading, setLoading] = useState(false)
  const [search, setSearch] = useState('')
  const [status, setStatus] = useState<'' | EInvoiceStatus>('')
  const [fromDate, setFromDate] = useState(todayStart())
  const [toDate, setToDate] = useState(todayEnd())
  const [openTicketId, setOpenTicketId] = useState<number | null>(null)

  const load = useCallback(async () => {
    setLoading(true)
    const res = await listEInvoices({
      status: status || undefined,
      search: search || undefined,
      fromDate,
      toDate,
      pageSize: 100,
    })
    setLoading(false)
    if (res.isSuccess) setRows(res.data.items)
  }, [status, search, fromDate, toDate])

  useEffect(() => {
    void load()
  }, [load])

  return (
    <div className="flex h-full flex-col">
      <div className="flex items-center gap-2 border-b bg-white p-2">
        <h1 className="mr-auto text-lg font-semibold">Danh sách hóa đơn</h1>
        <button className="rounded bg-emerald-500 px-3 py-2 text-white" onClick={() => void load()}>
          Làm mới
        </button>
        <button
          className="rounded bg-rose-400 px-3 py-2 text-white"
          onClick={() => navigate(ROUTES.CASHIER_TICKET_LIST)}
        >
          Danh sách phiếu
        </button>
        <button
          className="rounded bg-red-500 px-3 py-2 text-white"
          onClick={() => navigate(ROUTES.TABLE_MAP)}
        >
          Quay về
        </button>
      </div>

      <div className="flex flex-wrap items-center gap-3 border-b bg-gray-50 p-2 text-sm">
        <label>
          Tìm kiếm{' '}
          <input
            className="border px-2 py-1"
            value={search}
            placeholder="Mã phiếu / số HĐ / MST / khách"
            onChange={(e) => setSearch(e.target.value)}
          />
        </label>
        <label>
          Từ ngày{' '}
          <input
            type="datetime-local"
            className="border px-2 py-1"
            value={fromDate.slice(0, 16)}
            onChange={(e) => setFromDate(new Date(e.target.value).toISOString())}
          />
        </label>
        <label>
          Đến ngày{' '}
          <input
            type="datetime-local"
            className="border px-2 py-1"
            value={toDate.slice(0, 16)}
            onChange={(e) => setToDate(new Date(e.target.value).toISOString())}
          />
        </label>
        <label className="ml-auto">
          Trạng thái{' '}
          <select
            className="border px-2 py-1"
            value={status}
            onChange={(e) => setStatus(e.target.value as '' | EInvoiceStatus)}
          >
            {STATUS_OPTIONS.map((s) => (
              <option key={s.value} value={s.value}>
                {s.label}
              </option>
            ))}
          </select>
        </label>
      </div>

      <div className="flex-1 overflow-auto">
        <table className="min-w-max text-sm">
          <thead className="sticky top-0 bg-[#1e4b7a] text-white">
            <tr>
              {[
                'Ngày hóa đơn', 'Số hóa đơn', 'Danh sách phiếu', 'Mã số thuế', 'Tên công ty',
                'Địa chỉ', 'Tiền trước thuế', 'Thuế', 'Tiền sau thuế', 'Mã cơ quan thuế',
                'Ký hiệu', 'Khách hàng', 'Mã tra cứu', 'Trạng thái', 'Nội dung',
              ].map((h) => (
                <th key={h} className="whitespace-nowrap border-r px-2 py-1 text-left">
                  {h}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {loading && (
              <tr>
                <td className="p-2" colSpan={15}>
                  Đang tải…
                </td>
              </tr>
            )}
            {!loading && rows.length === 0 && (
              <tr>
                <td className="p-2" colSpan={15}>
                  Không có dữ liệu
                </td>
              </tr>
            )}
            {rows.map((r) => {
              const badge = BADGE[r.status]
              return (
                <tr
                  key={r.ticketId}
                  className="cursor-pointer border-b hover:bg-gray-50"
                  onClick={() => setOpenTicketId(r.ticketId)}
                >
                  <td className="px-2 py-1">{new Date(r.invoiceDate).toLocaleString('vi-VN')}</td>
                  <td className="px-2 py-1">{r.invoiceNumber ?? ''}</td>
                  <td className="px-2 py-1">{r.ticketCode}</td>
                  <td className="px-2 py-1">{r.taxCode ?? ''}</td>
                  <td className="px-2 py-1">{r.companyName ?? ''}</td>
                  <td className="px-2 py-1">{r.address ?? ''}</td>
                  <td className="px-2 py-1 text-right">
                    {r.amountWithoutVat.toLocaleString('vi-VN')}
                  </td>
                  <td className="px-2 py-1 text-right">{r.vatAmount.toLocaleString('vi-VN')}</td>
                  <td className="px-2 py-1 text-right">{r.totalAmount.toLocaleString('vi-VN')}</td>
                  <td className="px-2 py-1 font-mono">{r.mcqt ?? ''}</td>
                  <td className="px-2 py-1">{r.invoiceSeries ?? ''}</td>
                  <td className="px-2 py-1">{r.customerName}</td>
                  <td className="px-2 py-1 font-mono">{r.lookupCode ?? ''}</td>
                  <td className="px-2 py-1">
                    <span className={`rounded px-2 py-0.5 text-xs ${badge.cls}`}>{badge.text}</span>
                  </td>
                  <td className="px-2 py-1">{r.notes ?? ''}</td>
                </tr>
              )
            })}
          </tbody>
        </table>
      </div>

      {openTicketId !== null && (
        <EInvoiceModal
          ticketId={openTicketId}
          open
          onClose={() => setOpenTicketId(null)}
          onChanged={() => void load()}
        />
      )}
    </div>
  )
}
```

- [ ] **Step 2: Barrel + re-export**

```ts
// src/pages/EInvoiceListPage/index.ts
export { EInvoiceListPage } from './EInvoiceListPage'
```
Add `export * from './EInvoiceListPage'` to `src/pages/index.ts`.

- [ ] **Step 3: Build + commit**

```bash
npm run build
git add src/pages/EInvoiceListPage/ src/pages/index.ts
git commit -m "feat(cashier): danh sách hóa đơn screen"
```

---

## Task B6: End-to-end smoke test (manual)

**Files:** none.

- [ ] **Step 1: Bring everything up**

```bash
cd /Users/tuyetlangsa/CapstoneProject/Rpom-backend && docker compose up --build -d
cd /Users/tuyetlangsa/CapstoneProject/Operations-Management-System-FE && npm run dev
```
Backend on `http://localhost:5080`, FE on `http://localhost:5173`.
The e-invoice config is already loaded in the dev DB (`einvoice-config.local.sql`,
series `1C26MDT`, `enabled=true`).

- [ ] **Step 2: Drive the flow**

1. Open a table, order, pay in full, close the ticket.
2. Header → **Danh sách phiếu** → the ticket appears with e-invoice status **Chờ xuất**.
3. Select it → **Xuất hóa đơn tài chính** → modal opens.
4. Type tax code `0106026495` → **Tra cứu** → company name + address auto-fill.
5. **Lưu** → **Xuất hóa đơn**.
6. Expected: status flips to **Đã xuất**, **Mã cơ quan thuế** (`M1-26-…`) and **Mã tra cứu** appear,
   and **Xem** becomes enabled.
7. **Xem** → the PDF renders in the viewer.
8. **Danh sách hóa đơn** → the invoice is listed with its MCQT; the status filter works.

- [ ] **Step 3: Update the docs**

Per CLAUDE.md §21.1, append a "Cashier invoice screens" section to
`docs/07-features/11-einvoice.md` (new endpoints + the two screens) and add a `CHANGES.md` entry.

---

## Self-review notes

- **Spec coverage:** §3.1 → A2 · §3.2 → A3 · §3.3 → A4 · §3.4 → A1+A5 · §4.1 → A2+B4 · §4.2 → A3+B5 ·
  §4.3 → A4+B3/B4 · §4.4 → B4 step 2 · §5.1 → B2 · §5.2 → B4/B5 · §5.3 → B4/B5 badge maps · §5.4 → B3 ·
  §6 → error paths in B3 (`res.isSuccess` branches) + disabled buttons · §7 → A2–A5 tests + B6.
- **Known confirmations for the implementer (documented, not placeholders):** the real `Page<T>` ctor
  shape (A3), whether `api` supports blob responses (B1), the exact `ROUTE_PAGE_CODES` definition site
  (B2), the existing payments-service function name (B4 step 2), and the project's modal/button
  conventions (B3). Each step says to read the real file first and match it.
- **Type consistency:** `TicketListRow`/`EInvoiceListRow`/`EInvoiceDetail` defined once in B1 and used
  by B3/B4/B5; BE `Response` records in A2–A4 match those field names exactly (camelCase on the wire).
