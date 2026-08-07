# Pre-close Buyer Info — Implementation Plan

> **For agentic workers:** Use superpowers:subagent-driven-development or superpowers:executing-plans to implement task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Allow cashier to enter buyer information (MST lookup, company name, address, email, phone, CCCD) on an OPEN ticket before closing. When the ticket is closed, `CloseTicket` copies buyer info to the `e_invoices` record automatically — no second API call needed.

**Architecture:** Add 7 `buyer_*` columns to `tickets` table. New `UpdateTicketBuyer` use case (PUT endpoint) writes to those columns while ticket is OPEN. `CloseTicket` reads them when creating the `e_invoices` record. Reuse existing `LookupBuyerByTaxCode` for MST lookup. FE adds a button + popup on the payment page header.

**Tech Stack:** ASP.NET Core 10, EF Core + Postgres (snake_case), MediatR CQRS, FluentValidation, xUnit + FluentAssertions.

**Spec:** `docs/superpowers/specs/2026-08-06-pre-close-buyer-info-design.md`

**Branch:** `feature/pre-close-buyer-info`

---

## Shared contracts (defined across tasks)

- Domain: `Ticket.BuyerType` = `"INDIVIDUAL"` | `"COMPANY"` (string, derived from `BuyerTaxCode`)
- New use case: `UpdateTicketBuyer.Command` / `Response`
- Reused: `LookupBuyerByTaxCode` (existing, no change)
- Modified: `CloseTicket.Handler` (reads `ticket.Buyer*` fields)

## File map

| File | Action | Responsibility |
|---|---|---|
| `src/Rpom.Domain/Restaurant/Ticket.cs` | MODIFY | Add 7 buyer properties |
| `src/Rpom.Infrastructure/Database/Configurations/Restaurant/TicketConfiguration.cs` | MODIFY | Add 7 column mappings |
| `src/Rpom.Infrastructure/Database/Migrations/*_AddTicketBuyerInfo.cs` | CREATE | EF migration |
| `src/Rpom.Application/Cashier/UpdateTicketBuyer/UpdateTicketBuyer.cs` | CREATE | New use case (Command + Handler + Validator) |
| `src/Rpom.Api/Endpoints/Cashier/Tickets/UpdateTicketBuyerEndpoint.cs` | CREATE | HTTP endpoint |
| `src/Rpom.Application/Cashier/CloseTicket/CloseTicket.cs` | MODIFY | Copy buyer info to e_invoices |
| `src/Rpom.Domain/Restaurant/TicketErrors.cs` | MODIFY | Add NotOpen error (if not exists) |
| `tests/Rpom.Application.Tests/Cashier/UpdateTicketBuyerTests.cs` | CREATE | Handler tests |

---

## Task 1: Domain — Add buyer properties to Ticket

**Files:**
- Modify: `src/Rpom.Domain/Restaurant/Ticket.cs`

- [ ] **Step 1: Add 7 properties to Ticket entity**

Add inside the `Ticket` class (after existing properties):

```csharp
// ─── Buyer info (pre-close, copied to EInvoice at close) ───
public string? BuyerCustomerName { get; set; }
public string? BuyerTaxCode { get; set; }
public string? BuyerAddress { get; set; }
public string? BuyerEmail { get; set; }
public string? BuyerPhoneNumber { get; set; }
public string? BuyerCccd { get; set; }
public string BuyerType { get; set; } = "INDIVIDUAL";
```

- [ ] **Step 2: Build to verify no compile errors**

Run: `dotnet build src/Rpom.Domain`
Expected: success.

- [ ] **Step 3: Commit**

```bash
git add src/Rpom.Domain/Restaurant/Ticket.cs
git commit -m "feat(ticket): add buyer properties for pre-close e-invoice info"
```

---

## Task 2: EF mapping + migration

**Files:**
- Modify: `src/Rpom.Infrastructure/Database/Configurations/Restaurant/TicketConfiguration.cs`
- Create (generated): migration under `src/Rpom.Infrastructure/Database/Migrations/`

- [ ] **Step 1: Add column mappings to TicketConfiguration**

Append inside `Configure(...)` in `TicketConfiguration.cs`:

```csharp
// ─── Buyer info (pre-close, copied to EInvoice at close) ───
builder.Property(t => t.BuyerCustomerName).HasMaxLength(200);
builder.Property(t => t.BuyerTaxCode).HasMaxLength(20);
builder.Property(t => t.BuyerAddress).HasMaxLength(500);
builder.Property(t => t.BuyerEmail).HasMaxLength(200);
builder.Property(t => t.BuyerPhoneNumber).HasMaxLength(20);
builder.Property(t => t.BuyerCccd).HasMaxLength(20);
builder.Property(t => t.BuyerType).HasMaxLength(20).HasDefaultValue("INDIVIDUAL");
```

- [ ] **Step 2: Create the migration**

Run:
```bash
dotnet ef migrations add AddTicketBuyerInfo \
  --project src/Rpom.Infrastructure --startup-project src/Rpom.Api
```

- [ ] **Step 3: Review the migration**

Verify: 7 `AddColumn` operations on `tickets` table. All nullable except `buyer_type` (has default `"INDIVIDUAL"`).

- [ ] **Step 4: Build + apply locally**

Run:
```bash
dotnet build
dotnet ef database update --project src/Rpom.Infrastructure --startup-project src/Rpom.Api
```
Expected: build succeeds, migration applies, `tickets` table has 7 new columns.

- [ ] **Step 5: Commit**

```bash
git add src/Rpom.Infrastructure/Database/Configurations/Restaurant/TicketConfiguration.cs \
        src/Rpom.Infrastructure/Database/Migrations/
git commit -m "feat(ticket): EF mapping + migration for buyer columns"
```

---

## Task 3: UpdateTicketBuyer use case + endpoint

**Files:**
- Create: `src/Rpom.Application/Cashier/UpdateTicketBuyer/UpdateTicketBuyer.cs`
- Create: `src/Rpom.Api/Endpoints/Cashier/Tickets/UpdateTicketBuyerEndpoint.cs`
- Modify: `src/Rpom.Domain/Restaurant/TicketErrors.cs` (add NotOpen if not exists)

- [ ] **Step 1: Ensure TicketErrors.NotOpen exists**

Check `TicketErrors.cs`. If `NotOpen` already exists, skip. Otherwise add:

```csharp
public static readonly Error NotOpen = Error.Conflict(
    "Ticket.NotOpen", "Ticket is not open — cannot modify buyer info.");
```

- [ ] **Step 2: Create UpdateTicketBuyer use case**

File: `src/Rpom.Application/Cashier/UpdateTicketBuyer/UpdateTicketBuyer.cs`

```csharp
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;

namespace Rpom.Application.Cashier.UpdateTicketBuyer;

public static class UpdateTicketBuyer
{
    public sealed record Command(
        long TicketId,
        string CustomerName,
        string? TaxCode,
        string? Address,
        string? Email,
        string? PhoneNumber,
        string? Cccd) : ICommand<Response>;

    public sealed record Response(long TicketId, string BuyerType);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.TicketId).GreaterThan(0);
            RuleFor(x => x.CustomerName).NotEmpty().MaximumLength(200);
            RuleFor(x => x.TaxCode).MaximumLength(20);
            RuleFor(x => x.Address).MaximumLength(500);
            RuleFor(x => x.Email).MaximumLength(200);
            RuleFor(x => x.PhoneNumber).MaximumLength(20);
            RuleFor(x => x.Cccd).MaximumLength(20);
        }
    }

    internal sealed class Handler(
        IDbContext db,
        IDateTimeProvider clock,
        ICurrentStaff currentStaff) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            Ticket? ticket = await db.Tickets.FirstOrDefaultAsync(t => t.Id == request.TicketId, ct);
            if (ticket is null) return Result.Failure<Response>(TicketErrors.NotFound);

            if (ticket.Status != TicketStatus.Open)
                return Result.Failure<Response>(TicketErrors.NotOpen);

            bool isCompany = !string.IsNullOrWhiteSpace(request.TaxCode);

            ticket.BuyerCustomerName = request.CustomerName.Trim();
            ticket.BuyerTaxCode = isCompany ? request.TaxCode!.Trim() : null;
            ticket.BuyerAddress = request.Address?.Trim();
            ticket.BuyerEmail = request.Email?.Trim();
            ticket.BuyerPhoneNumber = request.PhoneNumber?.Trim();
            ticket.BuyerCccd = request.Cccd?.Trim();
            ticket.BuyerType = isCompany ? "COMPANY" : "INDIVIDUAL";
            ticket.UpdatedAt = clock.UtcNow;

            int staffId = currentStaff.StaffAccountId;
            StaffAccount staff = await db.StaffAccounts.FirstAsync(s => s.Id == staffId, ct);

            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Ticket),
                EntityId = ticket.Id,
                Action = "UPDATE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = clock.UtcNow,
                Summary = $"Ticket buyer updated: {ticket.BuyerCustomerName}"
                          + (isCompany ? $" (MST {ticket.BuyerTaxCode})" : ""),
            });

            await db.SaveChangesAsync(ct);

            return Result.Success(new Response(ticket.Id, ticket.BuyerType));
        }
    }
}
```

- [ ] **Step 3: Create endpoint**

File: `src/Rpom.Api/Endpoints/Cashier/Tickets/UpdateTicketBuyerEndpoint.cs`

```csharp
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Cashier.UpdateTicketBuyer;

namespace Rpom.Api.Endpoints.Cashier.Tickets;

internal sealed class UpdateTicketBuyerEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("api/cashier/tickets/{ticketId:long}/buyer",
                async (long ticketId, [FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new UpdateTicketBuyer.Command(
                        ticketId, request.CustomerName, request.TaxCode, request.Address,
                        request.Email, request.PhoneNumber, request.Cccd), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.EInvoiceUpdateBuyer)
            .WithTags("Tickets")
            .WithName("UpdateTicketBuyer")
            .Produces<ApiResult<UpdateTicketBuyer.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Cập nhật thông tin người mua HĐĐT trước khi đóng phiếu");
    }

    internal sealed record Request(
        string CustomerName,
        string? TaxCode,
        string? Address,
        string? Email,
        string? PhoneNumber,
        string? Cccd);
}
```

- [ ] **Step 4: Build**

Run: `dotnet build src/Rpom.Api`
Expected: success.

- [ ] **Step 5: Commit**

```bash
git add src/Rpom.Application/Cashier/UpdateTicketBuyer/ \
        src/Rpom.Api/Endpoints/Cashier/Tickets/UpdateTicketBuyerEndpoint.cs \
        src/Rpom.Domain/Restaurant/TicketErrors.cs
git commit -m "feat(ticket): add UpdateTicketBuyer use case + endpoint"
```

---

## Task 4: Modify CloseTicket — copy buyer info to e_invoices

**Files:**
- Modify: `src/Rpom.Application/Cashier/CloseTicket/CloseTicket.cs`

- [ ] **Step 1: Modify e_invoices creation in CloseTicket handler**

In `CloseTicket.Handler.Handle`, find the block that creates the `EInvoice` record:

```csharp
// Current code:
if (einvoiceEnabled)
{
    int delay = await config.GetIntAsync(ConfigCodes.EInvoicePublishDelayMinutes, 5, ct);
    db.EInvoices.Add(new EInvoice
    {
        TicketId = ticket.Id,
        CustomerName = "Khách lẻ",
        BuyerType = EInvoiceBuyerType.Individual,
        Status = EInvoiceStatus.Pending,
        ScheduledPublishAt = now.AddMinutes(delay),
        CreatedAt = now,
        UpdatedAt = now,
    });
}
```

Replace with:

```csharp
if (einvoiceEnabled)
{
    int delay = await config.GetIntAsync(ConfigCodes.EInvoicePublishDelayMinutes, 5, ct);

    // Copy buyer info from ticket (pre-close) or default to walk-in
    string buyerName = ticket.BuyerCustomerName ?? "Khách lẻ";
    string? buyerTaxCode = ticket.BuyerTaxCode;
    bool isCompany = !string.IsNullOrWhiteSpace(buyerTaxCode);

    db.EInvoices.Add(new EInvoice
    {
        TicketId = ticket.Id,
        CustomerName = buyerName,
        TaxCode = isCompany ? buyerTaxCode : null,
        Address = ticket.BuyerAddress,
        Email = ticket.BuyerEmail,
        PhoneNumber = ticket.BuyerPhoneNumber,
        Cccd = ticket.BuyerCccd,
        BuyerType = isCompany ? EInvoiceBuyerType.Company : EInvoiceBuyerType.Individual,
        Status = EInvoiceStatus.Pending,
        ScheduledPublishAt = now.AddMinutes(delay),
        CreatedAt = now,
        UpdatedAt = now,
    });
}
```

- [ ] **Step 2: Build**

Run: `dotnet build src/Rpom.Api`
Expected: success.

- [ ] **Step 3: Commit**

```bash
git add src/Rpom.Application/Cashier/CloseTicket/CloseTicket.cs
git commit -m "feat(close-ticket): copy buyer info from ticket to e_invoices"
```

---

## Task 5: Tests

**Files:**
- Create: `tests/Rpom.Application.Tests/Cashier/UpdateTicketBuyerTests.cs`

- [ ] **Step 1: Write handler tests**

```csharp
// tests/Rpom.Application.Tests/Cashier/UpdateTicketBuyerTests.cs
using FluentAssertions;
using Rpom.Application.Cashier.UpdateTicketBuyer;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Xunit;

namespace Rpom.Application.Tests.Cashier;

public class UpdateTicketBuyerTests
{
    // Test 1: UpdateTicketBuyer on OPEN ticket → success
    // Test 2: UpdateTicketBuyer on CLOSED ticket → 409 NotOpen
    // Test 3: With tax code → BuyerType = COMPANY
    // Test 4: Without tax code → BuyerType = INDIVIDUAL
    // Test 5: CloseTicket with buyer info → e_invoices has buyer info
    // Test 6: CloseTicket without buyer info → e_invoices defaults to "Khách lẻ" INDIVIDUAL
}
```

- [ ] **Step 2: Run tests**

Run: `dotnet test tests/Rpom.Application.Tests --filter UpdateTicketBuyer`
Expected: all pass.

- [ ] **Step 3: Commit**

```bash
git add tests/Rpom.Application.Tests/Cashier/UpdateTicketBuyerTests.cs
git commit -m "test(ticket): add UpdateTicketBuyer + CloseTicket buyer copy tests"
```

---

## Task 6: Frontend — Button + Popup (FE repo)

**Files (in Operations-Management-System-FE):**
- Create: `src/components/cashier/BuyerInfoPopup.tsx`
- Modify: `src/pages/cashier/PaymentPage.tsx` (or equivalent)

- [ ] **Step 1: Create BuyerInfoPopup component**

Props:
```typescript
interface BuyerInfoPopupProps {
  ticketId: number;
  existingBuyer?: BuyerInfo;
  onSave: (buyer: BuyerInfo) => void;
  onClose: () => void;
}

interface BuyerInfo {
  customerName: string;
  taxCode?: string;
  address?: string;
  email?: string;
  phoneNumber?: string;
  cccd?: string;
}
```

Features:
- MST input + 🔍 lookup button → calls `GET /api/cashier/einvoice/lookup?taxCode=`
- Auto-fills: customerName (from `companyName`), address
- Manual edit all fields
- "Lưu" button → calls `PUT /api/cashier/tickets/{ticketId}/buyer`
- "Đóng" button → close popup

- [ ] **Step 2: Add button to payment page header**

- Button text: "Thông tin HĐ"
- Icon: receipt/invoice icon
- Badge: show company name if buyer info exists
- Click → opens BuyerInfoPopup

- [ ] **Step 3: Wire up API calls**

- `GET /api/cashier/einvoice/lookup?taxCode=` (existing, reuse)
- `PUT /api/cashier/tickets/{ticketId}/buyer` (new endpoint)
- `GET /api/cashier/tickets/{ticketId}` (existing, load current buyer info)

- [ ] **Step 4: Test manually**

1. Open ticket → click "Thông tin HĐ" → enter MST → lookup → save
2. Verify badge shows company name
3. Close ticket → check e_invoices has buyer info
4. Publish → verify MInvoice receives correct buyer fields

- [ ] **Step 5: Commit**

```bash
git add src/components/cashier/BuyerInfoPopup.tsx src/pages/cashier/
git commit -m "feat(cashier): add pre-close buyer info button + popup"
```

---

## Task order summary

| # | Task | Depends on | Estimated effort |
|---|---|---|---|
| 1 | Domain: buyer properties on Ticket | — | 5 min |
| 2 | EF mapping + migration | Task 1 | 5 min |
| 3 | UpdateTicketBuyer use case + endpoint | Task 2 | 15 min |
| 4 | Modify CloseTicket | Task 2 | 5 min |
| 5 | Tests | Task 3, 4 | 15 min |
| 6 | Frontend: button + popup | Task 3 | 30 min |

**Total: ~75 min**

Tasks 1-2 are sequential (domain → migration). Tasks 3-4 can run in parallel (both depend on Task 2). Task 5 depends on 3+4. Task 6 (FE) can start after Task 3 is done.
