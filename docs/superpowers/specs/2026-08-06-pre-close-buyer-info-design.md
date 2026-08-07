# Pre-close Buyer Info — Design Spec

- **Date**: 2026-08-06
- **Status**: Approved → implementation
- **Scope**: Backend (1 migration + 1 new use case + 1 modify) + Frontend (button + popup)
- **Depends on**: e-invoice backend (`docs/07-features/11-einvoice.md`), Cashier Invoice Screens (`2026-07-14-cashier-invoice-screens-design.md`)
- **Branch**: feature/pre-close-buyer-info

---

## 1. Goal

Allow the cashier to enter buyer information (company tax code, name, address, email, phone, CCCD)
**before closing the ticket**, so that when the ticket is closed, the e-invoice is automatically
created with the correct buyer info — no need for a second update after close.

**Current problem**: Buyer info can only be entered after the ticket is closed (via `UpdateEInvoiceBuyer`
on the `e_invoices` record). This is awkward because customers who want a company invoice usually
tell the cashier before paying.

**Proposed solution**: Store buyer info on the `tickets` table while the ticket is OPEN. When
`CloseTicket` runs, copy that info to the `e_invoices` record automatically.

---

## 2. Scope decisions

| Decision | Choice | Why |
|---|---|---|
| Where to store pre-close buyer info | On `tickets` table directly | Simplest; no extra table; 1:1 relationship |
| When can buyer info be edited | While ticket is OPEN (before close) | After close, use existing `UpdateEInvoiceBuyer` on `e_invoices` |
| Can buyer info be changed after close | Yes, via existing `UpdateEInvoiceBuyer` (PENDING/FAILED only) | Backwards-compatible; no change to existing flow |
| MST lookup reuse | Reuse existing `LookupBuyerByTaxCode` endpoint | No new lookup logic needed |
| UI trigger | Button "Thông tin HĐ" on payment page header | Accessible before close; same popup pattern as invoice modal |
| Popup behavior | Same as existing invoice modal buyer form | Consistent UX |

**Explicitly NOT in this scope**: Auto-lookup by phone number (MInvoice has `SearchCMND` for CCCD but
not phone); storing buyer info on cart/order (too early — buyer info is invoice-level, not order-level).

---

## 3. Data model changes

### 3.1 Add columns to `tickets` table

| Column | Type | Nullable | Default | Description |
|---|---|---|---|---|
| `buyer_customer_name` | `varchar(200)` | YES | NULL | Tên người mua (cá nhân) hoặc tên công ty |
| `buyer_tax_code` | `varchar(20)` | YES | NULL | Mã số thuế — NULL = INDIVIDUAL, NOT NULL = COMPANY |
| `buyer_address` | `varchar(500)` | YES | NULL | Địa chỉ công ty |
| `buyer_email` | `varchar(200)` | YES | NULL | Email nhận hóa đơn |
| `buyer_phone_number` | `varchar(20)` | YES | NULL | Số điện thoại |
| `buyer_cccd` | `varchar(20)` | YES | NULL | CCCD/CMND |
| `buyer_type` | `varchar(20)` | NO | `'INDIVIDUAL'` | INDIVIDUAL or COMPANY — derived from tax_code |

**Naming convention**: `buyer_*` prefix to distinguish from other ticket fields. Follows existing
PascalCase convention (snake_case in DB via EF).

### 3.2 EF Migration

```
Migration name: AddTicketBuyerInfo
```

Adds 7 columns to `tickets` table. All nullable except `buyer_type` (has default). No index needed
— buyer info is not queried.

---

## 4. Backend changes

### 4.1 New use case: `UpdateTicketBuyer`

**File**: `src/Rpom.Application/Cashier/UpdateTicketBuyer/UpdateTicketBuyer.cs`

```csharp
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
}
```

**Business rules**:
1. Ticket must exist → 404 `TicketErrors.NotFound`
2. Ticket must be OPEN → 409 `TicketErrors.NotOpen` (cannot edit after close)
3. `BuyerType` derived: `has TaxCode → COMPANY`, else `INDIVIDUAL`
4. All fields stored on `tickets` table
5. Audit log: `UPDATE` action with summary "Ticket buyer updated: {name} (MST {taxCode})"
6. No version bump needed — buyer info is not a menu/pricing/floor-plan change

**Validator**:
- `CustomerName`: required, max 200 chars
- `TaxCode`: optional, max 20 chars, trimmed
- `Address`: optional, max 500 chars
- `Email`: optional, max 200 chars
- `PhoneNumber`: optional, max 20 chars
- `Cccd`: optional, max 20 chars

**Endpoint**: `src/Rpom.Api/Endpoints/Cashier/Tickets/UpdateTicketBuyerEndpoint.cs`

```csharp
app.MapPut("api/cashier/tickets/{ticketId:long}/buyer", ...)
    .RequireAuthorization(Permissions.EInvoiceUpdateBuyer)  // reuse existing permission
    .WithTags("Tickets")
    .WithName("UpdateTicketBuyer")
    .WithSummary("Cập nhật thông tin người mua HĐĐT trước khi đóng phiếu");
```

### 4.2 Modify `CloseTicket` handler

**File**: `src/Rpom.Application/Cashier/CloseTicket/CloseTicket.cs`

**Change**: After creating the `e_invoices` record, copy buyer info from the ticket:

```csharp
// Current code (after creating e_invoices):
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

// New code:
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
```

**Backwards compatibility**: If no buyer info was entered (all NULL), defaults to "Khách lẻ" +
INDIVIDUAL — identical to current behavior.

### 4.3 Modify `Domain/Sales/EInvoice.cs` entity

Add the new buyer fields to the `EInvoice` entity (if not already present):
- `BuyerCustomerName` (already `CustomerName`)
- `BuyerTaxCode` (already `TaxCode`)
- `BuyerAddress` (already `Address`)
- `BuyerEmail` (already `Email`)
- `BuyerPhoneNumber` (already `PhoneNumber`)
- `BuyerCccd` (already `Cccd`)

These fields already exist on `EInvoice` — no domain change needed.

### 4.4 Modify `Domain/Restaurant/Ticket.cs` entity

Add 7 new properties:

```csharp
public string? BuyerCustomerName { get; set; }
public string? BuyerTaxCode { get; set; }
public string? BuyerAddress { get; set; }
public string? BuyerEmail { get; set; }
public string? BuyerPhoneNumber { get; set; }
public string? BuyerCccd { get; set; }
public string BuyerType { get; set; } = "INDIVIDUAL";
```

### 4.5 Modify `Infrastructure/Database/Configurations/Restaurant/TicketConfiguration.cs`

Add column mappings for the 7 new fields (snake_case convention):

```csharp
builder.Property(t => t.BuyerCustomerName).HasMaxLength(200);
builder.Property(t => t.BuyerTaxCode).HasMaxLength(20);
builder.Property(t => t.BuyerAddress).HasMaxLength(500);
builder.Property(t => t.BuyerEmail).HasMaxLength(200);
builder.Property(t => t.BuyerPhoneNumber).HasMaxLength(20);
builder.Property(t => t.BuyerCccd).HasMaxLength(20);
builder.Property(t => t.BuyerType).HasMaxLength(20).HasDefaultValue("INDIVIDUAL");
```

---

## 5. Frontend changes

### 5.1 Payment page header — new button

**Location**: Payment page header (where the ticket info and action buttons are)

**Button**: "Thông tin HĐ" with icon (receipt/invoice icon)
- Always visible when ticket is OPEN
- If buyer info already entered: show badge indicator (e.g., "Công ty ABC" or "Có MST")
- Click → opens buyer info popup

### 5.2 Buyer info popup

**Reuse**: Same form layout as existing invoice modal buyer section (from `2026-07-14-cashier-invoice-screens-design.md` §5.4)

**Fields**:
| Field | Input type | Lookup | Required |
|---|---|---|---|
| Mã số thuế | Text input + 🔍 button | MST lookup → auto-fill | No |
| Tên người mua / Tên công ty | Text input | Auto-filled from lookup | Yes (if tax code entered) |
| Địa chỉ | Text input | Auto-filled from lookup | No |
| Email | Text input | — | No |
| Số điện thoại | Text input | — | No |
| CCCD | Text input | — | No |

**Behavior**:
1. Open popup → load existing buyer info from ticket (if any)
2. Enter MST → click 🔍 → call `GET /api/cashier/einvoice/lookup?taxCode=`
3. Auto-fill: Tên công ty + Địa chỉ
4. Edit any field manually
5. Click "Lưu" → call `PUT /api/cashier/tickets/{ticketId}/buyer`
6. Success → close popup, show badge on button

**Edge cases**:
- MST not found → inline error, allow manual entry
- MST lookup service down → inline error, allow manual entry
- Clear all fields → reset to INDIVIDUAL

### 5.3 Badge on button

| State | Badge |
|---|---|
| No buyer info entered | (none) |
| INDIVIDUAL with name | "Khách lẻ" |
| COMPANY with tax code | "Công ty: {companyName}" |

---

## 6. API contract

### 6.1 `PUT /api/cashier/tickets/{ticketId}/buyer`

**Request**:
```json
{
  "customerName": "Công ty ABC",
  "taxCode": "0123456789",
  "address": "123 Lê Lợi, Q.1, TP.HCM",
  "email": "abc@company.com",
  "phoneNumber": "0901234567",
  "cccd": null
}
```

**Response (200 OK)**:
```json
{
  "isSuccess": true,
  "data": {
    "ticketId": 10029,
    "buyerType": "COMPANY"
  }
}
```

**Errors**:
| Status | Error | Condition |
|---|---|---|
| 404 | `Ticket.NotFound` | Ticket doesn't exist |
| 409 | `Ticket.NotOpen` | Ticket is CLOSED/CANCELLED |

---

## 7. CloseTicket flow (updated)

```
CloseTicket.Command(ticketId)
  │
  ├─ Validate: ticket exists, OPEN, paid, no pending payments
  ├─ Cancel draft/sent orders
  ├─ Set ticket.Status = CLOSED
  ├─ Create TicketInvoice snapshot (immutable)
  │
  ├─ if (einvoice.enabled):
  │     ├─ Read buyer info from ticket.buyer_*
  │     ├─ Determine BuyerType: has TaxCode → COMPANY, else INDIVIDUAL
  │     └─ Create EInvoice with buyer info from ticket
  │        (defaults to "Khách lẻ" + INDIVIDUAL if no buyer info)
  │
  ├─ AuditLog
  ├─ SaveChangesAsync
  └─ Return Response
```

**Key invariant**: The e_invoices record is created with buyer info from the ticket at close time.
If no buyer info was entered, it defaults to "Khách lẻ" + INDIVIDUAL (same as current behavior).

---

## 8. Interaction with existing UpdateEInvoiceBuyer

After close, the buyer info lives on `e_invoices`. The existing `UpdateEInvoiceBuyer` endpoint
still works for PENDING/FAILED status — so the cashier can still fix mistakes after close.

**Priority**: If buyer info exists on both ticket AND e_invoices (after close), the e_invoices
version wins (because that's what gets published).

**Timeline**:
```
Ticket OPEN:    buyer info on tickets table (UpdateTicketBuyer)
     │
     ▼ Close
e_invoices:     buyer info copied from tickets (CloseTicket)
     │
     ▼ Cashier fixes mistake
e_invoices:     buyer info updated (UpdateEInvoiceBuyer)
     │
     ▼ Publish
MInvoice:       buyer info from e_invoices (EInvoicePayloadBuilder)
```

---

## 9. Testing

### 9.1 Backend tests

| Test case | Expected |
|---|---|
| UpdateTicketBuyer on OPEN ticket | Success, buyer info saved |
| UpdateTicketBuyer on CLOSED ticket | 409 NotOpen |
| UpdateTicketBuyer with tax code | BuyerType = COMPANY |
| UpdateTicketBuyer without tax code | BuyerType = INDIVIDUAL |
| CloseTicket with buyer info | e_invoices has buyer info |
| CloseTicket without buyer info | e_invoices defaults to "Khách lẻ" INDIVIDUAL |
| CloseTicket with company buyer | e_invoices has TaxCode, Address, BuyerType=COMPANY |
| UpdateEInvoiceBuyer after close | Still works (PENDING/FAILED) |
| Publish with buyer info | MInvoice receives correct buyer fields |

### 9.2 Manual smoke test

1. Open ticket on VIP table
2. Click "Thông tin HĐ" button
3. Enter MST 0123456789 → lookup → auto-fill company name + address
4. Add email
5. Save
6. Add items, send order, pay, close
7. Check e_invoices: should have COMPANY buyer with correct info
8. Publish → verify MInvoice receives correct buyer fields
9. Check PDF: buyer info should show on invoice

---

## 10. Migration & backwards compatibility

- **Additive only**: 7 new nullable columns on `tickets` table
- **No breaking changes**: existing CloseTicket behavior unchanged when no buyer info
- **No data migration**: new columns default to NULL
- **Existing e_invoices flow**: unchanged — UpdateEInvoiceBuyer still works after close
