# MInvoice E-Invoice Integration — Design Spec

- **Date**: 2026-07-11
- **Status**: **IMPLEMENTED & live-tested (2026-07-12).** This is the original design record — kept
  as-is for history. Some assumptions here were **corrected by live testing**; the up-to-date
  description of what actually ships is **`docs/07-features/11-einvoice.md`** (read that first).
- **Author**: tuyetlangsa
- **Scope**: Backend (Rpom-backend). FE screens covered separately.

> **Corrections made after live testing against the MInvoice tenant — this spec's original text below
> is superseded on these points:**
> 1. **Publish endpoint**: use **`SaveSign`** (one-shot create+sign+submit). `Save` alone only makes a
>    "Chờ ký" draft with no MCQT. (§3.1 originally left this open.)
> 2. **Completion rule**: `trang_thai==4` is **NOT** the success signal for a máy-tính-tiền invoice.
>    SaveSign returns `trang_thai=2` ("Đã ký") **already carrying a valid MCQT**, and stays at 2
>    indefinitely. **An invoice with a MCQT is PUBLISHED.** (§3.4 / §6.1 / §7 below are outdated.)
> 3. **Response parsing**: MInvoice responses contain **duplicate JSON keys** (e.g. `ngayDi` twice),
>    which makes `JsonNode`/`JsonObject` throw. The gateway must parse with `JsonDocument`.
> 4. **Tax-code lookup**: goes through QuickMasterAPI's existing `TaxCode_Search`
>    (`GET {url}?TaxCode={mst}&langId=1`, `[AllowAnonymous]`, response wrapped in `result.Data`) — no
>    API key needed.
> 5. **Money**: the taxable base sent to MInvoice **must include service charge**
>    (`AmountWithoutVat = Subtotal − Discount + ServiceCharge`), else the invoice fails MInvoice's
>    `AmountWithoutVat + VatAmount == TotalAmount` check.
> 6. **`key_api` idempotency confirmed**: publishing the same `key_api` twice returns the SAME invoice
>    (no duplicate) — so the retry/reconcile path is safe.
> 7. **No callback**: MInvoice never pushes status. `GetInfoInvoice` is the only (pull) check, and
>    **PUBLISHED is terminal** — RPOM stops tracking once a MCQT exists (deliberate).

---

## 1. Goal

Issue legal Vietnamese e-invoices (hóa đơn điện tử) for closed tickets through the
**MInvoice** VAN, following the "hóa đơn khởi tạo từ máy tính tiền" (cash-register) model
of Nghị định 70/123 + Thông tư 78. This activates the integration that `EInvoice`
(`src/Rpom.Domain/Sales/EInvoice.cs`) was scaffolded for ("v1: data captured only;
VNPT/MISA/Viettel integration out of scope").

Provider decision: **MInvoice** (fixed). Test tenant: `https://0106026495-999.minvoice.site`.

## 2. Key decisions (from brainstorm)

| # | Decision | Rationale |
|---|---|---|
| D1 | **Real calls** to MInvoice test tenant (not mock) | End-to-end demo; gateway still swappable via config |
| D2 | **Auto-issue at ticket close** (máy tính tiền model) — every CLOSED ticket gets an e-invoice | NĐ70 cash-register model |
| D3 | **Async** publish via a Quartz worker; `CloseTicket` never blocks on MInvoice | POS must close even if VAN is slow/down |
| D4 | **Poll-worker orchestration** (single self-healing job), not domain-event driven | One mechanism, matches RPOM polling philosophy (§22), self-healing retry/reconcile |
| D5 | Scope = **Publish + Poll/Reconcile + Cancel + Retry + PDF**. Defer **Adjust/Replace** to v2 | Restaurant walk-ins rarely need adjust/replace; keep capstone lean |
| D6 | Ticket is immutable after CLOSE (no void/reopen) → **Cancel is a manual cashier action** for wrong/duplicate invoices | Matches existing RPOM invariant |
| D7 | **Grace window** — publish is deferred `N` minutes after close so the customer can enter company info (tax code) for a company invoice; walk-ins auto-publish with no buyer | Real restaurant need |
| D8 | **Manual "Publish now"** + **"Retry"** button for cashier | Fallback when worker fails; for customers in a hurry |
| D9 | **Tax-code (MST) lookup routed through QuickMasterAPI**, not called directly | MInvoice MST-lookup API requires IP whitelisting; F2 QuickMasterAPI IP is already whitelisted |
| D10 | **All operational config lives in `ConfigValue`** (credentials, URLs, invoice series, delay, QuickMasterAPI URL) | Admin-configurable, no redeploy |

## 3. MInvoice API reference (verified from wiki, 2026-07-11)

Docs: `https://wiki.minvoice.com.vn/s/ebefcf08-59ff-49ce-806e-3ce03cda2d2b`.
Full crawl saved during design (30+ pages). Auth = JWT.

### 3.1 Endpoints used

| Op | Method + Path | Notes |
|---|---|---|
| Login | `POST {base}/api/Account/Login` body `{username,password,ma_dvcs}` → `{code,ok,token}` | Header on all others: `Authorization: Bear <token>` |
| Get invoice series | `GET {base}/api/Invoice68/GetTypeInvoiceSeries?Type=1` | Returns `khhdon`/`value` e.g. `1C25MYY` (`M` = máy tính tiền). Used once to pick/validate series. |
| Publish (create+sign) | `POST {base}/api/InvoiceApi78/Save` (draft "Chờ ký") then Sign; or `SaveSign` one-shot | Payload §3.2. Confirm Save-vs-SaveSign at build; máy tính tiền = SaveSign to reach "cấp mã thành công". |
| Poll status | `GET {base}/api/InvoiceApi78/GetInfoInvoice?seri=&number=` (or `keyApi=`) | Reconcile PUBLISHING/verify success |
| Cancel | `{base}/api/InvoiceApi78/HuyHoaDon` | Only for invoices in "cấp mã thành công" (else error 29441); auto-creates 04/SS |
| PDF | `GET {base}/api/InvoiceApi78/PrintInvoice?id=&keyApi=&inchuyendoi=true` | Returns PDF byteArray |
| **MST lookup** | `GET https://mst.minvoice.com.vn/api/System/SearchTaxCodeV2?tax={mst}` → `{ten_cty,dia_chi,...}` | **IP-whitelisted only** → we call via QuickMasterAPI (D9). CCCD: `SearchCMND?cid={cccd}`. |

### 3.2 Publish payload (key fields — from "Định nghĩa trường input")

```
{ "editmode": 1,
  "data": [{
    "inv_invoiceSeries": "<config>",         // ký hiệu máy tính tiền
    "inv_invoiceIssuedDate": "yyyy-MM-dd",   // = ClosedAt date
    "inv_currencyCode": "VND", "inv_exchangeRate": 1,
    "inv_paymentMethodName": "TM/CK",        // <config>
    // buyer — COMPANY: inv_buyerLegalName + inv_buyerTaxCode + inv_buyerAddressLine (all required if đơn vị)
    //         INDIVIDUAL: inv_buyerDisplayName (required if cá nhân)
    "inv_buyerEmail": "...", "buyerTel": "...", "buyerIdentityCard": "...",  // buyerTel/CCCD for máy tính tiền
    "inv_TotalAmountWithoutVat": 0, "inv_vatAmount": 0, "inv_TotalAmount": 0, "inv_discountAmount": 0,
    "key_api": "<EInvoice.Id>",              // IDEMPOTENCY — dedup on MInvoice (dup → error 88)
    "details": [{ "data": [
      { "tchat": 1, "stt_rec0": 1, "inv_itemCode","inv_itemName","inv_unitCode",
        "inv_quantity","inv_unitPrice","inv_discountPercentage","inv_discountAmount",
        "inv_TotalAmountWithoutVat", "ma_thue": "10|8|5|0|-1|-2", "inv_vatAmount","inv_TotalAmount" }
    ]}]
  }]
}
```

### 3.3 Response fields to persist

`hoadon68_id`/`inv_invoiceAuth_id`/`id` (invoice GUID), `sobaomat` (lookup code / mã tra cứu),
`macqt` (mã cơ quan thuế — null until signed OK), `shdon` (invoice number), `inv_invoiceSeries`.

### 3.4 MInvoice status codes → RPOM `EInvoice.Status`

`trang_thai` (CQT submission): `0` chờ duyệt · `1` chờ ký · `2` đã ký · `3` đã gửi · **`4` thành công** · **`5` lỗi** · `6` đang ký.
`is_tthdon` (invoice type): `0` gốc · `1` hủy · `2` điều chỉnh · `3` thay thế.

~~Mapping: `trang_thai==4` → `PUBLISHED`; `trang_thai==5` (or transport error/timeout) → `FAILED`;
`is_tthdon==1` → `CANCELLED`.~~

> ⚠️ **SUPERSEDED (live-verified 2026-07-12).** A máy-tính-tiền invoice never reaches `trang_thai=4`:
> SaveSign returns `trang_thai=2` ("Đã ký") **already holding a valid MCQT**, and stays there.
> **Actual mapping shipped:** `is_tthdon==1` → `CANCELLED` · `trang_thai==5` → `FAILED` ·
> **`trang_thai==4` OR a present `macqt`** → `PUBLISHED` · otherwise → `PUBLISHING`.
> Rationale + evidence: `docs/07-features/11-einvoice.md` §3.0–3.2.

### 3.5 Notable error codes

`88` trùng key_api (already issued → treat as success + reconcile) · `295/296` invoice-date rules ·
`29441` cancel only when "cấp mã thành công" · `29442` delete only draft/cancelled · `9009` token expired (→ re-login).

### 3.6 Test-tenant caveat

On the test tenant, MInvoice **overwrites** buyer tax code / legal name / address with MInvoice's
own company info (to protect real businesses). Expected — do not treat as a bug.

## 4. Data model

Extend `EInvoice` (1:1 with Ticket, PK=FK=TicketId). Keep existing
`CustomerName/TaxCode/Address/Email/IssuedAt/ExternalInvoiceNumber/Notes`. Add:

| Field | Type | Meaning |
|---|---|---|
| `Status` | varchar(20) | `PENDING` \| `PUBLISHING` \| `PUBLISHED` \| `FAILED` \| `CANCELLED` |
| `BuyerType` | varchar(20) | `INDIVIDUAL` \| `COMPANY` (derived from presence of TaxCode) |
| `PhoneNumber` | varchar(20)? | buyerTel (máy tính tiền) |
| `Cccd` | varchar(20)? | buyerIdentityCard (máy tính tiền) |
| `ScheduledPublishAt` | timestamp(3) | `= ClosedAt + publish_delay_minutes`; worker waits until now ≥ this |
| `Mcqt` | varchar(30)? | tax-authority code (23-char, `M…`) |
| `LookupCode` | varchar(20)? | `sobaomat` |
| `InvoiceGuid` | varchar(40)? | `hoadon68_id` |
| `InvoiceSeries` | varchar(10)? | `inv_invoiceSeries` snapshot |
| `InvoiceNumber` | int? | `shdon` |
| `RetryCount` | int | worker retry counter |
| `LastError` | varchar(500)? | last failure message/code |
| `PublishedAt` | timestamp(3)? | when reached PUBLISHED |
| `Version` | int | optimistic concurrency (worker vs manual button) |

`ExternalInvoiceNumber` reused for `shdon`, or superseded by `InvoiceNumber` (decide at build; prefer `InvoiceNumber` and drop the old placeholder if unused elsewhere).

**Line source**: build the MInvoice `details.data[]` from the immutable `TicketInvoice` +
`TicketInvoiceLine` snapshot (frozen at close), NOT from live Order/Cart. `ma_thue` ← `TicketInvoiceLine.VatPercent`.

## 5. Configuration (`ConfigValue`, seeded by `ConfigValueSeeder`, catalog `ConfigCodes`)

New configs must go through the ConfigCodes-catalog + seeder + migration cycle
(`IConfigValueService.SetAsync` only updates existing rows).

| Code | Type | Default | Meaning |
|---|---|---|---|
| `einvoice.enabled` | BOOL | `false` | Master switch for auto-issue |
| `einvoice.minvoice_base_url` | TEXT | `https://0106026495-999.minvoice.site` | MInvoice host |
| `einvoice.username` | TEXT | `""` | API username |
| `einvoice.password` | TEXT | `""` | API password (consider at-rest encryption — see §9) |
| `einvoice.ma_dvcs` | TEXT | `VP` | Đơn vị cơ sở |
| `einvoice.invoice_series` | TEXT | `""` | Ký hiệu HĐ máy tính tiền (e.g. `1C25MYY`) |
| `einvoice.payment_method_name` | TEXT | `TM/CK` | Default payment method |
| `einvoice.publish_delay_minutes` | NUMBER | `5` | Grace window before auto-publish |
| `einvoice.max_retry` | NUMBER | `5` | Worker retry cap |
| `einvoice.poll_interval_seconds` | NUMBER | `15` | Worker poll cadence |
| `einvoice.taxlookup_quickmaster_url` | TEXT | `""` | QuickMasterAPI base URL for MST lookup |
| `einvoice.taxlookup_api_key` | TEXT | `""` | Auth key to QuickMasterAPI (if required) |

## 6. Architecture

Follows existing gateway pattern (`IQrPaymentGateway` → `SePayQrPaymentGateway`).

- **`IEInvoiceGateway`** (`Rpom.Application/Abstraction/EInvoice/`): `PublishAsync`, `GetStatusAsync`,
  `CancelAsync`, `GetPdfAsync`. Reads config through `IConfigValueService`. `IsConfigured`.
- **`MInvoiceGateway`** (`Rpom.Infrastructure/EInvoice/`): typed `HttpClient`, token cache + auto
  re-login on `9009`/401, payload build (§3.2), response parse (§3.3/3.4).
- **`ITaxCodeLookup`** (`Rpom.Application/Abstraction/EInvoice/`) → **`QuickMasterTaxCodeLookup`**
  (`Rpom.Infrastructure/EInvoice/`): HTTP GET to `taxlookup_quickmaster_url`. Isolated so the lookup
  source can change without touching publish logic.
- **`EInvoicePublishJob`** (`Rpom.Worker`, Quartz): poll every `poll_interval_seconds`.

### 6.1 Worker algorithm (self-healing)

```
if !einvoice.enabled: return
1. PENDING & now >= ScheduledPublishAt:
     set PUBLISHING (optimistic Version guard) → gateway.Publish(key_api = EInvoice.Id)
       trang_thai==4 → PUBLISHED (save Mcqt, Shdon, LookupCode, InvoiceGuid, PublishedAt)
       trang_thai==5 / exception / timeout → FAILED (RetryCount++, LastError)
       error 88 (dup) → reconcile via GetInfoInvoice(key_api) → set real status
2. PUBLISHING older than stuck-threshold (crash mid-call):
     GetInfoInvoice(key_api / seri+number) → set PUBLISHED or FAILED (key_api prevents double-issue)
3. FAILED & RetryCount < max_retry:
     back to step 1
```

Idempotency: `key_api = EInvoice.Id` → MInvoice dedups (error 88), so retries never double-issue.

## 7. Flow & state machine

```
[CloseTicket handler]
   if einvoice.enabled → create EInvoice(Status=PENDING, ScheduledPublishAt=ClosedAt+delay)

PENDING ──(grace window)── cashier: LookupBuyerByTaxCode + UpdateEInvoiceBuyer  (still PENDING)
PENDING ──worker(now≥scheduled) | cashier "Publish now"──▶ PUBLISHING
PUBLISHING ──trang_thai=4──▶ PUBLISHED (locked; buyer no longer editable)
PUBLISHING ──trang_thai=5/timeout──▶ FAILED
FAILED ──worker(retry<max) | cashier "Retry"──▶ PUBLISHING
PENDING ──cashier cancel (not yet issued)──▶ CANCELLED (no MInvoice call)
PUBLISHED ──cashier cancel──▶ HuyHoaDon ──▶ CANCELLED
```

Walk-in (no info entered by deadline): publish as individual with blank/"Khách lẻ" display name.

## 8. Use cases (CQRS, one file each, persona `Cashier`)

- **`CloseTicket`** (extend existing handler): when `einvoice.enabled`, create `EInvoice` PENDING +
  `ScheduledPublishAt`. AuditLog inline.
- **`LookupBuyerByTaxCode`** (query): `GET /api/cashier/einvoice/lookup?taxCode=` → `ITaxCodeLookup`.
- **`UpdateEInvoiceBuyer`** (command): set buyer fields; allowed only while `Status ∈ {PENDING, FAILED}`.
- **`PublishEInvoiceNow`** (command): PENDING/FAILED → mark for immediate publish (clear the wait).
- **`CancelEInvoice`** (command): PENDING→CANCELLED (no call); PUBLISHED→HuyHoaDon→CANCELLED.
- **`GetEInvoiceStatus`** (query): FE polling of `Status` + fields (per §22 polling).

Errors (`Rpom.Domain/Sales/EInvoiceErrors.cs`): `NotConfigured`, `AlreadyPublished`,
`PublishFailed`, `CancelNotAllowed`, `LookupUnavailable`, `LookupFailed`.

Permissions: `einvoice:view`, `einvoice:update_buyer`, `einvoice:publish`, `einvoice:cancel`.

## 9. Dependencies & risks

- **F2 QuickMasterAPI proxy endpoint** for MST lookup (D9) — must exist/be built on F2 side
  (reference `ObjectInvoice_GetByTaxID` / `Utilities.Search`). RPOM only needs the URL. **Owner: F2 team.**
- **MInvoice test credentials + invoice series** must be provisioned and put in ConfigValue before demo.
- **IP whitelist** for direct MST lookup avoided by D9; if QuickMasterAPI route is unavailable, fallback
  = manual buyer entry (no auto-fill).
- **Password at rest**: stored as TEXT in ConfigValue for capstone; note as a security follow-up
  (encrypt value / secret vault) — out of scope v1.
- **Test-tenant buyer overwrite** (§3.6) — QA must expect MInvoice's own company on printed test invoices.

## 10. Out of scope (v2)

Adjust (`DieuChinh`) and Replace (`ThayThe`); multi-ticket merge into one invoice; multi-currency;
gold/asset/warehouse special invoice types; NQ101 VAT-reduction fields.

## 11. Testing

- Unit: payload builder (TicketInvoice → MInvoice JSON), status mapper, worker state transitions.
- Integration: `EInvoicePublishJob` against a stubbed `IEInvoiceGateway`; `CloseTicket` creates PENDING.
- Manual smoke: real publish to test tenant → poll → PDF → cancel, with credentials in ConfigValue.
