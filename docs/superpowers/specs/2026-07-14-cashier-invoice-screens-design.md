# Cashier Invoice Screens (Danh sách phiếu / Danh sách hóa đơn) — Design Spec

- **Date**: 2026-07-14
- **Status**: Approved (brainstorm) → implementation plan next
- **Scope**: Backend (3 new APIs + 1 extension) + Frontend (Operations-Management-System-FE, cashier persona)
- **Depends on**: e-invoice backend (`docs/07-features/11-einvoice.md`) — already shipped & live-tested.
- **Reference UI**: F2 QuickCashier "Danh sách phiếu" / "Danh sách hóa đơn" screens (screenshots supplied by dev).

---

## 1. Goal

Give the cashier two screens, reachable from the cashier header:

1. **Danh sách phiếu** — every ticket (default: closed ones), with its e-invoice status, so the cashier
   can pick one and issue the VAT invoice manually.
2. **Danh sách hóa đơn** — every e-invoice with its status and, crucially, whether the tax authority
   code (MCQT) has come back.

Plus a shared **invoice modal** to enter the buyer (tax-code lookup auto-fills company + address),
**publish manually**, and **view the issued PDF**.

## 2. Scope decisions (agreed in brainstorm)

| Decision | Choice | Why |
|---|---|---|
| BE + FE together | **Both, one pass** | The invoice list / PDF view / invoice detail all need APIs that don't exist yet — building FE first would mean mocking then reworking. |
| Which tickets show | **Default `CLOSED`, filter can switch** to All / Open / Cancelled | Closed tickets are the ones that need an invoice; the filter keeps F2's flexibility. |
| Bottom detail panel | **2 tabs only**: Chi tiết hàng hóa · Chi tiết thanh toán | Both have data today. "Thao tác phiếu" needs a ticket-action log RPOM doesn't have (YAGNI); "Lịch sử thao tác hoá đơn" deferred. |
| Invoice modal | **Editable buyer form** + tax-code lookup | Without it you can only ever issue walk-in invoices — company invoices are the whole point. |
| PDF viewing | **BE endpoint streams the PDF** | MInvoice's `PrintInvoice` needs a bearer token; there is no public link. FE renders the returned blob. |
| "Xem" button | **Enabled only when PUBLISHED** | No `InvoiceGuid` before that → nothing to fetch. |
| Business-type tabs | **Dropped** (Restaurant/Retail/Distribution/Order Online) | RPOM is restaurant-only. |
| Delivery ("Giao hàng") | **Dropped** | Out of scope. |

**Explicitly NOT in this scope** (agreed, deferred): Thay thế HĐ · Điều chỉnh HĐ · Kiểm tra HĐ ·
In (thermal) · Bảng kê · "Thao tác phiếu" tab · "Lịch sử thao tác hoá đơn" tab · "Khác" menu.

---

## 3. Backend — what exists vs what we add

**Already shipped:** `ListTickets` (filter Status/FromDate/ToDate/Search + paging),
`GetEInvoiceStatus`, `LookupBuyerByTaxCode`, `UpdateEInvoiceBuyer`, `PublishEInvoiceNow`,
`CancelEInvoice`, and `IEInvoiceGateway.GetPdfAsync` (implemented, **not exposed over HTTP**).

**New in this spec:**

### 3.1 Extend `ListTickets` (existing use case)

`ListTickets.Response` gains 4 fields (LEFT JOIN `EInvoice` on `TicketId`) so the ticket grid can show
the invoice columns:

| New field | Type | Source |
|---|---|---|
| `EInvoiceNumber` | `int?` | `EInvoice.InvoiceNumber` (số hóa đơn) |
| `EInvoiceSeries` | `string?` | `EInvoice.InvoiceSeries` (dãy HĐ / ký hiệu) |
| `EInvoiceStatus` | `string?` | `EInvoice.Status` — NULL = no invoice requested |
| `EInvoiceTaxCode` | `string?` | `EInvoice.TaxCode` (MST khách hàng) |

Also add to the response (already on `Ticket`, just not projected today): `Subtotal`, `DiscountAmount`,
`VatAmount`, `VatPercent`, `ServiceChargeAmount`, `ServiceChargePercent`, `DiscountPercent`,
`GuestCount`, `Notes`, `OpenedAt`, `ClosedAt`, `ShiftId`. (See §4.1 for the exact column mapping.)

### 3.2 `ListEInvoices` — `GET /api/cashier/einvoices`

- **Permission**: `einvoice:view`
- **Query**: `fromDate?`, `toDate?`, `search?`, `status?`, `pageNumber=1`, `pageSize=50`
  - `search` matches: ticket code · invoice number · tax code · customer name · company name.
  - `status` = one of `PENDING|PUBLISHING|PUBLISHED|FAILED|CANCELLED`, null ⇒ all.
  - Date range filters on `EInvoice.CreatedAt` (i.e. when the ticket closed).
- **Returns** `Page<Response>` (existing `Page<T>` wrapper, 1-indexed).

### 3.3 `GetEInvoiceDetail` — `GET /api/cashier/einvoice/{ticketId}/detail`

- **Permission**: `einvoice:view`
- Returns the invoice **header + buyer + money + the ticket's line items**, feeding both modal tabs.
- Lines come from `TicketInvoiceLine` (the immutable close-time snapshot) when a `TicketInvoice`
  exists; that is always the case for a CLOSED ticket.
- 404 (`EInvoiceErrors.NotFound`) when the ticket has no `EInvoice` row.
- Keep the existing lighter `GetEInvoiceStatus` for polling.

### 3.4 `GetEInvoicePdf` — `GET /api/cashier/einvoice/{ticketId}/pdf`

- **Permission**: `einvoice:view`
- Loads `EInvoice`; if `Status != PUBLISHED` or `InvoiceGuid` is null → `Result.Failure(EInvoiceErrors.NotPublished)` (new error).
- Else `IEInvoiceGateway.GetPdfAsync(invoiceGuid, keyApi)` → return `File(bytes, "application/pdf")`.
- New domain error: `EInvoiceErrors.NotPublished` = "Hóa đơn chưa được phát hành — không có bản PDF."

---

## 4. Field-by-field column specs

These are the exact columns each grid renders. Every field is verified to exist on the entities today.

### 4.1 Grid: **Danh sách phiếu** (`ListTickets.Response`)

| # | Column (VI) | Response field | Type | Notes |
|---|---|---|---|---|
| 1 | STT | *(row index)* | — | Client-side, page-relative |
| 2 | Số phiếu | `ticketCode` | string | `Ticket.Code` |
| 3 | Số hóa đơn | `eInvoiceNumber` | int? | blank if not issued |
| 4 | Dãy HĐ | `eInvoiceSeries` | string? | e.g. `1C26MDT` |
| 5 | MST khách hàng | `eInvoiceTaxCode` | string? | |
| 6 | Trạng thái hóa đơn | `eInvoiceStatus` | string? | NULL ⇒ render "Chưa tạo"; else badge (§5.3) |
| 7 | Khu | `areaName` | string | |
| 8 | Bàn | `tableCode` | string | |
| 9 | Tổng tiền | `totalAmount` | decimal | |
| 10 | Đã trả | `paidAmount` | decimal | |
| 11 | Còn lại | `remainingAmount` | decimal | already computed BE-side |
| 12 | Tiền hàng | `subtotal` | decimal | `Ticket.Subtotal` |
| 13 | Giảm | `discountAmount` | decimal | |
| 14 | Thuế | `vatAmount` | decimal | |
| 15 | Phí phục vụ | `serviceChargeAmount` | decimal | |
| 16 | % Giảm | `discountPercent` | decimal | |
| 17 | % VAT | `vatPercent` | decimal | |
| 18 | % Dịch vụ | `serviceChargePercent` | decimal | |
| 19 | Thu ngân | `closedByName` | string? | from `TicketInvoice.ClosedByName`; NULL while OPEN |
| 20 | Phục vụ | `waiterName` | string? | |
| 21 | SL khách | `guestCount` | short | |
| 22 | TG tạo | `openedAt` | datetime | |
| 23 | T.Gian đóng | `closedAt` | datetime? | |
| 24 | Ghi chú | `notes` | string? | |
| 25 | Trạng thái phiếu | `status` | string | OPEN/CLOSED/CANCELLED |

**Dropped from the F2 grid** (no data in RPOM, deliberately): Tiền cọc (no deposit feature),
Khách hàng/Mã KH (RPOM has no customer master on a ticket), Người tạo, Máy tạo, Số lần in, Quản lý.

### 4.2 Grid: **Danh sách hóa đơn** (`ListEInvoices.Response`)

| # | Column (VI) | Response field | Type | Source |
|---|---|---|---|---|
| 1 | Ngày hóa đơn | `invoiceDate` | datetime | `EInvoice.PublishedAt ?? EInvoice.CreatedAt` |
| 2 | Số hóa đơn | `invoiceNumber` | int? | `EInvoice.InvoiceNumber` (shdon) |
| 3 | Danh sách phiếu | `ticketCode` | string | `Ticket.Code` (1:1 today) |
| 4 | Mã số thuế | `taxCode` | string? | |
| 5 | Tên công ty | `companyName` | string? | `EInvoice.CustomerName` when `BuyerType=COMPANY` |
| 6 | Địa chỉ | `address` | string? | |
| 7 | Tiền trước thuế | `amountWithoutVat` | decimal | `TicketInvoice.Subtotal − DiscountAmount + ServiceChargeAmount` (same base sent to the VAN) |
| 8 | Thuế | `vatAmount` | decimal | `TicketInvoice.VatAmount` |
| 9 | Tiền sau thuế | `totalAmount` | decimal | `TicketInvoice.TotalAmount` |
| 10 | **Mã cơ quan thuế** | `mcqt` | string? | **The key field** — blank until issued |
| 11 | Ký hiệu | `invoiceSeries` | string? | |
| 12 | Khách hàng | `customerName` | string | buyer display name |
| 13 | Mã tra cứu | `lookupCode` | string? | sobaomat |
| 14 | Trạng thái | `status` | string | badge (§5.3) |
| 15 | Nội dung | `notes` | string? | `EInvoice.Notes` |

**Dropped**: Mã KH (no customer master).

### 4.3 Modal tab 2 / bottom panel tab 1: **Chi tiết hàng hóa** (line items)

From `TicketInvoiceLine` (closed) — fields: `itemCode`, `itemName`, `uomName`, `quantity`,
`unitPrice`, `vatPercent`, `amountWithoutVat` (= `LineSubtotal − TotalDiscount + ServiceChargeAmount`),
`vatAmount`, `totalAmount`, `displayOrder`.

### 4.4 Bottom panel tab 2: **Chi tiết thanh toán**

From `TicketPaymentDetail` + `PaymentMethod`: `paymentMethodName` (Phương thức), `amount` (Số tiền),
`status`, `processedAt` (Thời gian), `transactionRef` (Mã giao dịch), `notes`.

> F2's columns "Loại thẻ / Nguyên tệ / Loại tiền / Tỷ giá / Quy đổi" are **dropped** — RPOM is VND-only,
> single-currency (CLAUDE.md §22).

---

## 5. Frontend

### 5.1 Navigation
- Cashier header gains a **"Danh sách phiếu"** button → route `/cashier/danh-sach-phieu`.
- That screen's header has **"Danh sách hóa đơn"** → `/cashier/danh-sach-hoa-don`, and vice-versa.
- Both have **[Làm mới]** and **[Quay về]**. ("Tạm thoát" dropped — RPOM has no such concept.)

### 5.2 Filters (both screens, mirroring F2's bar)
`Tìm kiếm` (text) · `Từ ngày` + time · `Đến ngày` + time · status dropdown (right-aligned).
- Danh sách phiếu default: **status = CLOSED**, date range = today.
- Danh sách hóa đơn default: **status = all**, date range = today.

### 5.3 Status badges
| EInvoice.Status | Label (VI) | Tone |
|---|---|---|
| *(null)* | Chưa tạo | grey |
| `PENDING` | Chờ xuất | blue |
| `PUBLISHING` | Đang xuất | violet |
| `PUBLISHED` | Đã xuất (có MCQT) | green |
| `FAILED` | Xuất lỗi | amber |
| `CANCELLED` | Đã hủy | red |

### 5.4 Invoice modal (shared by both screens; F2 layout)
- **Tab "Thông tin hóa đơn VAT"**
  - Left: the ticket(s) — Số phiếu · Bàn · Tổng tiền.
  - Right *Hóa đơn điện tử*: Ngày tạo HĐ · Số hóa đơn (ro) · **Mã số thuế** (input + 🔍 lookup →
    auto-fills Tên công ty + Địa chỉ) · Tên người mua · Tên công ty · Địa chỉ · Email · Nội dung · Ghi chú.
  - *Thông tin thanh toán* (read-only): Loại thanh toán · Tiền trước thuế · Thuế · Tiền sau thuế.
  - *Thông tin khác* (read-only): **Mã cơ quan thuế** · **Mã tra cứu** · Ngày xuất hóa đơn.
  - When not published: red note **"*Chưa xuất hóa đơn điện tử"**.
  - Buttons: **[Lưu]** (`PUT .../buyer`) · **[Xem]** (`GET .../pdf`, **disabled unless PUBLISHED**) ·
    **[Xuất hóa đơn]** (`POST .../publish`) · **[Đóng]**.
  - Buyer fields are read-only once `PUBLISHED`/`CANCELLED` (BE enforces this too).
- **Tab "Chi tiết hàng hóa đơn"**: the line grid of §4.3.
- **PDF viewer**: sub-modal, `<iframe src={blobUrl}>` + download button.

### 5.5 Conventions
English camelCase identifiers; axios service layer matching the existing `ApiResult`/`Page<T>` contract;
follow the existing page/component structure in `src/pages`.

---

## 6. Error handling

| Case | BE | FE |
|---|---|---|
| Publish while VAN down | `EInvoice.Status = FAILED`, `LastError` set | toast the error; row shows "Xuất lỗi"; the worker keeps retrying |
| Publish an already-published invoice | `EInvoiceErrors.AlreadyPublished` (409) | toast; refresh row |
| Edit buyer after publish | `EInvoiceErrors.BuyerNotEditable` (409) | fields already disabled client-side |
| PDF before publish | `EInvoiceErrors.NotPublished` | button disabled client-side |
| Tax-code lookup fails | `LookupFailed` / `LookupUnavailable` | inline field error; buyer can still be typed manually |

## 7. Testing

- BE: handler tests for `ListEInvoices` (filters: date range, status, search), `GetEInvoiceDetail`
  (with/without invoice), `GetEInvoicePdf` (not-published → failure). Testcontainers Postgres, per repo pattern.
- FE: manual smoke — close a ticket → it appears in Danh sách phiếu with "Chưa tạo"/"Chờ xuất" →
  open modal → lookup a tax code → save → publish → status flips to "Đã xuất" with a MCQT → "Xem" renders the PDF.
