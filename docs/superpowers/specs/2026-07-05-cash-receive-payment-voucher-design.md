# Cash Receive / Payment Voucher (Phiếu thu / Phiếu chi) — Design

- **Date:** 2026-07-05
- **Status:** Approved (design) — pending implementation plan
- **Related feature:** `docs/07-features/07-shift-cash-drawer.md`
- **Aggregates touched:** new `Documents` aggregate; `Sales.CashDrawer` (Variance formula); `Reports.ShiftReport`
- **Personas:** Cashier (POS), Manager, Owner (ERP)

---

## 1. Problem & Motivation

The current system tracks cash at a counter only through **sales revenue**. The expected
closing cash is computed as:

```
Expected = OpeningCash + Σ(cash payments SUCCESS in session window)
```
(`CloseCashDrawer.cs:123-131`)

Real restaurant operations move cash in and out of the drawer for reasons **unrelated to a
sale**: paying a delivery runner, buying missing ingredients, staff advances, or topping up
small change. Without a way to record these, the drawer's `Variance` is always wrong whenever
any such movement happens — the cashier is blamed for a discrepancy the system cannot see.

This feature adds **cash receive vouchers (phiếu thu)** and **cash payment vouchers (phiếu chi)**
that adjust the drawer's expected cash and feed the shift report.

---

## 2. Scope

### In scope (v1)
- Create **Receive** voucher (pay-in): cash added to the drawer that is not sale revenue.
- Create **Payment** voucher (pay-out): cash taken out of the drawer (expense).
- **Void** a voucher while its drawer session is still OPEN.
- List / get vouchers.
- A generic **`Document`** header shared by Receive and Payment (kept deliberately generic
  for future document types — see §3.1 rationale).
- Owner-managed **`DocumentType`** catalog (voucher reasons).
- Update the drawer **Variance** formula to include vouchers.
- Extend the **Shift Report** with total receive / total payment.

### Out of scope (deferred / not a POS concern)
- **Cash Drop / banking** (moving cash to a safe or bank) and any notion of a cash
  **destination** or destination balance. Where cash goes after it leaves the drawer is an
  accounting/ERP concern, not POS. If a physical hand-off happens, it is recorded as an
  ordinary Payment voucher; the system does not track where it lands.
- **No-Sale** (opening the drawer with no transaction).
- Non-cash (QR / bank transfer) vouchers — customer bill payments already have their own flow
  (`CreateQrPayment`, SePay webhook). Vouchers are **cash-only**.
- Double-entry accounting / GL posting, multi-currency, approval workflow, document relations
  (all dropped from the F2 reference per project policy).

---

## 3. Data Model

All tables PascalCase, `Id` PK, `<Entity>Id` FK, money `decimal(18,2)`, timestamps
`datetime2(3)` (per backend CLAUDE.md §5). Actor is recorded in `AuditLog`, never as
`CreatedById` columns (§8).

### 3.1 `DocumentType` (master data / lookup)

| Column | Type | Notes |
|---|---|---|
| `Id` | int, PK | |
| `Code` | varchar(30), unique | e.g. `PAY_SUPPLIER` |
| `Name` | nvarchar(100) | Display name (vi) |
| `Direction` | varchar(10) | `RECEIVE` \| `PAYMENT` — which detail table a document of this type uses |
| `IsActive` | bit, default 1 | Soft-disable |
| `CreatedAt`, `UpdatedAt` | datetime2(3) | |

- **Seed-only — no admin CRUD.** The catalog is fixed by the seeder (§3.5); the Owner does not
  create/edit voucher types at runtime. This is a deliberate scope decision, not a deferral:
  the six seeded reasons cover the restaurant's cash movements, and a CRUD screen would add
  five use cases with no new business logic. Adding a type means editing `LookupSeeder`.
- Only a read lookup is exposed: `GET /api/lookups/document-types?direction=`.
- `Direction` is fixed per type and drives which endpoint may use it.
- Check constraint: `Direction IN ('RECEIVE','PAYMENT')`.

### 3.2 `Document` (shared header — generic, future-proof)

| Column | Type | Notes |
|---|---|---|
| `Id` | bigint, PK | |
| `Code` | varchar(30), unique | Series per direction + date, e.g. `PC-20260705-003` |
| `DocumentTypeId` | int, FK → DocumentType (Restrict) | |
| `Direction` | varchar(10) | `RECEIVE` \| `PAYMENT` — denormalized from DocumentType for list-filter, report, and code series. Must equal the chosen type's Direction. |
| `DocumentDate` | date | Business date of the voucher |
| `Description` | nvarchar(500), null | Free-text note |
| `Status` | varchar(10) | `ACTIVE` \| `VOIDED` |
| `CreatedAt`, `UpdatedAt` | datetime2(3) | |

- Check constraint: `Status IN ('ACTIVE','VOIDED')`.
- Unique index on `Code`.
- **Why a shared header only for Receive+Payment now:** the Owner asked to keep a generic
  document spine for future document types (e.g. inventory in/out vouchers). v1 does **not**
  build an elaborate taxonomy; the header stays minimal and generic. Sales documents remain
  their own aggregate (`Ticket` / `TicketInvoice`) and are **not** migrated into `Document`.

### 3.3 `Receive` (phiếu thu — detail, shared PK)

| Column | Type | Notes |
|---|---|---|
| `DocumentId` | bigint, PK, FK → Document (Cascade) | 1:1 shared PK |
| `CashDrawerSessionId` | bigint, FK → CashDrawerSession (Restrict) | The OPEN session at create time |
| `CounterId` | int | Denormalized from the session for reporting |
| `Amount` | decimal(18,2) | > 0 — enforced by FluentValidation **and** a DB check constraint |
| `PayerName` | nvarchar(200), null | Person handing cash in |
| `CreatedAt` | datetime2(3) | |

### 3.4 `Payment` (phiếu chi — detail, shared PK)

| Column | Type | Notes |
|---|---|---|
| `DocumentId` | bigint, PK, FK → Document (Cascade) | 1:1 shared PK |
| `CashDrawerSessionId` | bigint, FK → CashDrawerSession (Restrict) | The OPEN session at create time |
| `CounterId` | int | Denormalized from the session for reporting |
| `Amount` | decimal(18,2) | > 0 — enforced by FluentValidation **and** a DB check constraint |
| `PayeeName` | nvarchar(200), null | Person receiving the cash |
| `CreatedAt` | datetime2(3) | |

**Design note:** `CashDrawerSessionId` lives on the detail (not the header) because it is
cash-specific; future non-cash document types will not have a drawer session. This is the
concrete justification for the header/detail split.

### 3.5 Seed data (`DocumentType`)

| Code | Name (vi) | Direction |
|---|---|---|
| `RECEIVE_FLOAT` | Góp quỹ / nạp thêm tiền lẻ | RECEIVE |
| `RECEIVE_OTHER` | Thu khác | RECEIVE |
| `PAY_SUPPLIER` | Trả nhà cung cấp | PAYMENT |
| `PAY_STAFF_ADVANCE` | Tạm ứng nhân viên | PAYMENT |
| `PAY_PETTY` | Chi mua lặt vặt | PAYMENT |
| `PAY_OTHER` | Chi khác | PAYMENT |

---

## 4. API Endpoints

Convention-based endpoints under `Endpoints/Cashier/` and `Endpoints/Erp/`; CQRS one file per
use case (backend CLAUDE.md §2, §3). Tag by aggregate (`"CashDocuments"`, `"DocumentTypes"`).

| Method | Route | Use case | Permission |
|---|---|---|---|
| POST | `/api/cash-documents/receive` | `CreateReceive` | `cash_document:create_receive` |
| POST | `/api/cash-documents/payment` | `CreatePayment` | `cash_document:create_payment` |
| POST | `/api/cash-documents/{id}/void` | `VoidCashDocument` | `cash_document:void` |
| GET | `/api/cash-documents` | `ListCashDocuments` | `cash_document:view` |
| GET | `/api/cash-documents/{id}` | `GetCashDocument` | `cash_document:view` |
| GET | `/api/lookups/document-types?direction=` | `GetDocumentTypes` | authenticated |

There is **no** DocumentType admin CRUD — the catalog is seed-only (§3.1).

### 4.1 CreateReceive / CreatePayment — request
```json
{ "counterId": 2, "documentTypeId": 5, "amount": 200000, "partyName": "Anh Ship Grab", "description": "Trả tiền ship" }
```
- `partyName` maps to `PayerName` (receive) / `PayeeName` (payment).
- `counterId` is supplied by the POS (it already knows its counter — same as
  `OpenCashDrawer` / `GetCurrentCashDrawer`, which also take `counterId`). `ICurrentStaff`
  does **not** carry a counter.
- `CashDrawerSessionId` is **NOT** in the request — the handler resolves the single OPEN
  `CashDrawerSession` at `counterId` and uses its `Id`.

### 4.2 Response (both)
```json
{
  "documentId": 42, "code": "PC-20260705-003", "direction": "PAYMENT",
  "documentTypeId": 5, "documentTypeName": "Trả nhà cung cấp",
  "amount": 200000, "partyName": "Anh Ship Grab", "description": "Trả tiền ship",
  "cashDrawerSessionId": 7, "counterId": 2, "status": "ACTIVE",
  "createdAt": "2026-07-05T08:12:00Z"
}
```

### 4.3 ListCashDocuments — query
`cashDrawerSessionId?`, `counterId?`, `direction?`, `fromDate?`, `toDate?`, `status?` — returns a
flat projection (Document + detail joined) as `IReadOnlyList` sorted by `CreatedAt` desc. The
result set is naturally small (vouchers per session/day), so no pagination in v1.

---

## 5. Business Rules & Flows

### 5.1 Create (Receive or Payment)
```
1. Resolve the single OPEN CashDrawerSession at request.CounterId.
   → none OPEN ⇒ Failure(CashDocumentErrors.CashDrawerNotOpen)
2. Load DocumentType by id; must exist, IsActive, and Direction match the endpoint
   (/receive requires RECEIVE, /payment requires PAYMENT)
   → else Failure(CashDocumentErrors.DocumentTypeInvalid)
3. Validate Amount > 0 (FluentValidation).
4. Generate Code = <prefix>-<yyyyMMdd>-<seq>, seq scoped to (DocumentTypeId, DocumentDate).
   Unique index on Document.Code is the safety net.
5. Insert Document (Status=ACTIVE) → obtain Id → insert Receive|Payment with
   CashDrawerSessionId + CounterId from the resolved session.
6. Write AuditLog (Action = "RECEIVE" | "PAYMENT", EntityType = "Document", EntityId = Id).
7. SaveChangesAsync — the whole handler runs inside one transaction (pipeline, §13).
```
- **No** `TicketRecomputeService` call — vouchers do not touch tickets or bills.
- **No** DomainVersion bump in v1 (vouchers are not a polled cross-terminal aggregate). Revisit
  if the POS header later shows a live "cash in drawer" figure.

### 5.2 Void
- Allowed only when the voucher is `ACTIVE` **and** its `CashDrawerSession` is still `OPEN`.
  - Voucher already `VOIDED` ⇒ `Failure(AlreadyVoided)`.
  - Session `CLOSED` ⇒ `Failure(SessionClosed)` — Variance is already finalized; vouchers become
    immutable once the drawer closes (mirrors the immutable-invoice principle).
- Void sets `Document.Status = VOIDED`, writes AuditLog `VOID`. Detail rows are kept.

### 5.3 Code series
- Prefixes: Receive → `PT`, Payment → `PC` (Phiếu Thu / Phiếu Chi).
- Sequence is per `(Direction, DocumentDate)`, zero-padded 3+ digits — guarantees the
  `PT`/`PC` prefix keeps `Code` unique per day.
- Low-volume; computed in the command transaction. A dedicated sequence table can be added
  later if contention appears.

---

## 6. Variance Formula Change

In `CloseCashDrawer` handler, extend the expected-cash computation:

```
receiveNet = Σ Receive.Amount
             WHERE CashDrawerSessionId = @session AND Document.Status = 'ACTIVE'
paymentNet = Σ Payment.Amount
             WHERE CashDrawerSessionId = @session AND Document.Status = 'ACTIVE'

Expected = OpeningCash + cashRevenue + receiveNet − paymentNet
Variance = ActualClosingCash − Expected
```
- VOIDED vouchers are excluded.
- Variance remains **report-only** and never blocks closing (unchanged policy).

### 6.1 Shift Report change
Add to `ShiftReport.Response`: `TotalReceive`, `TotalPayment` (sum of ACTIVE vouchers per
session). Expected/Variance already reflect vouchers via §6.

---

## 7. Permissions

New flat permissions (colon style, matching `cash_drawer:open`):

| Permission | Endpoint(s) | Default roles |
|---|---|---|
| `cash_document:create_receive` | CreateReceive | Cashier, Manager |
| `cash_document:create_payment` | CreatePayment | Cashier, Manager |
| `cash_document:void` | VoidCashDocument | Cashier, Manager |
| `cash_document:view` | List / Get | Cashier, Manager, Owner |

- Receive and Payment creation are split so a role can be granted pay-in without pay-out
  (pay-out is the sensitive, money-leaving action). Collapse into one `cash_document:create`
  if the role matrix does not need the distinction.
- **Cashier may void.** A voucher can only be voided while its drawer session is still OPEN
  (§5.2), so this is self-correction of a typo *within the shift* — it cannot touch a closed,
  reconciled session. Both the create and the void are recorded in `AuditLog`, and the physical
  cash still has to reconcile at close, so a cashier cannot use void to hide anything. The
  alternative (Manager-only) was rejected as too slow for a mistyped amount.
- These are the **default role templates** only (`RolePermissionDefaults`). Permissions are flat
  strings granted per staff account, so the Owner can revoke `cash_document:void` from an
  individual cashier at runtime without a code change.

---

## 8. Frontend (POS — Cashier)

Two distinct entry points on the cashier work area (following the reference window designs):
- **"Phiếu thu"** → form: DocumentType (RECEIVE list) + Amount + PayerName + Description → `CreateReceive`.
- **"Phiếu chi"** → form: DocumentType (PAYMENT list) + Amount + PayeeName + Description → `CreatePayment`.

Both require an OPEN drawer at the counter; if none, the cashier is prompted to open the drawer
first (same guard as opening a ticket). A voucher list per current session is viewable, each row
with a **Void** action (permission-gated) while the session is OPEN.

---

## 9. Error Reference (new)

| Code | Status | Message (vi) | Trigger |
|---|---|---|---|
| `CashDocument.CashDrawerNotOpen` | 409 | Chưa có phiên két đang mở tại quầy. Hãy vào ca trước. | Create with no OPEN drawer |
| `CashDocument.DocumentTypeInvalid` | 400 | Loại phiếu không hợp lệ hoặc sai loại thu/chi. | Type missing/inactive/direction mismatch |
| `CashDocument.NotFound` | 404 | Không tìm thấy phiếu. | Get/Void unknown id |
| `CashDocument.AlreadyVoided` | 409 | Phiếu đã bị huỷ. | Void a VOIDED voucher |
| `CashDocument.SessionClosed` | 409 | Phiên két đã đóng — không thể huỷ phiếu. | Void after session CLOSED |
| `CashDocument.CodeConflict` | 409 | Mã phiếu vừa bị trùng do có thao tác đồng thời. Vui lòng thử lại. | Two concurrent creates computed the same `Code`; the unique index rejected the second. Client retries. |

---

## 10. Testing Notes

- Unit: DocumentType direction/endpoint mismatch rejected; Amount > 0; Code series increments
  per (type, date); void guards (ACTIVE + session OPEN).
- Integration: create receive + payment under an OPEN drawer, close drawer, assert
  `Expected = Opening + cashRevenue + ΣReceive − ΣPayment` and `Variance`; VOIDED voucher
  excluded from the formula; void blocked after close.

---

## 11. Out-of-Scope (decided, not deferred)

These were considered and **deliberately excluded** from the product, not postponed:

- **Cash Drop / banking / destination tracking.** Where cash goes after it leaves the drawer
  (store safe, bank account, company balance) is an accounting/ERP concern. POS records that
  cash left the drawer — an ordinary **Payment voucher** covers a physical hand-off — and stops
  there. No destination entity, no destination balance.
- **No-Sale** (opening the drawer with no transaction).
- **DocumentType admin CRUD.** The catalog is seed-only (§3.1).
- **Non-cash vouchers.** Vouchers are cash-only; card/QR bill payments have their own flow.
- Double-entry accounting / GL posting, multi-currency, approval workflow, document relations
  (dropped from the F2 reference).

Possible later, if a real need appears: a live "cash in drawer" figure on the POS header (would
need a DomainVersion/poll scope), and a sequence table for voucher codes if concurrency ever
makes `CashDocument.CodeConflict` retries common.
