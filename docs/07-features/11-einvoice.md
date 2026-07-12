# 11 — E-Invoice (Hóa đơn điện tử qua MInvoice)

> Status: **implemented, not yet smoke-tested against a live MInvoice tenant** (needs credentials).
> Branch: `feature/einvoice-minvoice`. Spec: `docs/superpowers/specs/2026-07-11-minvoice-einvoice-integration-design.md`.
> Plan: `docs/superpowers/plans/2026-07-12-minvoice-einvoice-integration.md`.
> Last reconciled with source: 2026-07-12.

This document is the full picture of the e-invoice feature at this point in time, including **why** each decision was made (not just what the code does), so the team and future sessions can understand it without re-reading every file.

---

## 1. What it does (one paragraph)

RPOM issues legal Vietnamese VAT e-invoices through the **MInvoice** VAN, following the
"hóa đơn khởi tạo từ máy tính tiền" (cash-register) model of Nghị định 70 / Thông tư 78.
When a ticket is closed, RPOM records a **pending e-invoice request**. After a configurable
grace window (so the customer can supply company tax info if they want a company invoice), a
background worker publishes it to MInvoice, which signs it and obtains the tax-authority code
(MCQT). Closing a bill never waits on MInvoice; publishing is asynchronous and self-healing.

---

## 2. Key design decisions and rationale

| Decision | What we chose | Why (rationale) |
|---|---|---|
| **Auto-issue at close** | Every closed ticket gets an e-invoice request when the feature is enabled | Cash-register model (NĐ70): a machine-issued invoice per sale, not on-demand only. Matches the entity `EInvoice` being 1:1 with `Ticket`. |
| **Async, not sync** | `CloseTicket` only creates a `PENDING` row and commits; a Quartz worker publishes later | A POS must be able to close a bill even if the VAN is slow or down. Blocking checkout on a third party is unacceptable for a cashier flow. |
| **Poll-worker orchestration** | One self-healing Quartz job every 15s, no domain-event/outbox path | Single mechanism = less code, easier to reason about. It re-scans every tick, so a crashed or failed publish is naturally retried. Matches RPOM's "polling, not WebSocket" philosophy. |
| **Grace window** | Publish is deferred `einvoice.publish_delay_minutes` (default 5) after close | Real restaurant need: a customer who wants a company invoice needs time to give their tax code; walk-ins need nothing and just auto-publish. |
| **Manual publish + cancel buttons** | Cashier can force-publish (skip the wait / retry) and cancel | Fallback when the worker fails; and for customers in a hurry. |
| **Idempotency via `key_api = TicketId`** | Every publish sends `key_api` = the ticket id | MInvoice dedups on `key_api` (returns error `88` if already issued). This makes worker retries safe — the same ticket can be submitted many times without producing duplicate invoices. |
| **Tax-code lookup via QuickMasterAPI** | RPOM does NOT call MInvoice's MST-lookup API directly | MInvoice's `SearchTaxCodeV2` only accepts **IP-whitelisted** callers (F2's QuickMasterAPI IP is already whitelisted). Routing through QuickMasterAPI avoids registering RPOM's IP and reuses F2's approved access. |
| **All settings in `ConfigValue`** | Credentials, URLs, series, delay, retry live in the `ConfigValue` table | Admin-configurable at runtime, no redeploy, no secrets in source. Consistent with how the rest of RPOM is configured. |
| **`SaveSign` (not `Save`)** | Publish calls `POST /api/InvoiceApi78/SaveSign` | `Save` only creates a "Chờ ký" draft with no MCQT — not a legal invoice. `SaveSign` creates + signs + submits in one call and returns the MCQT. Verified against F2's working MCQT integration (`QuickMasterAPI2024/Lib/Invoice/MInvoice.cs:89-93`). |
| **Buyer type derived from tax code** | Has tax code ⇒ COMPANY (legal name + tax code + address); else INDIVIDUAL (display name only) | MInvoice requires different fields per buyer type. Walk-ins have no tax code; company invoices must carry the legal entity fields. |
| **Publish payload built from the immutable `TicketInvoice` snapshot** | Not from live Order/Cart | The bill is frozen at close time; the invoice must reflect exactly what was billed, unaffected by later menu/price changes. |
| **Namespace `EInvoicing`, not `EInvoice`** | Application/Infrastructure feature namespace is `EInvoicing` | The entity type is `Rpom.Domain.Sales.EInvoice`; a namespace named `EInvoice` collides with it (CS0118). Renamed early to avoid qualifying the type everywhere. |

**Out of scope (v2, deliberately deferred):** invoice adjustment (`DieuChinh`) and replacement
(`ThayThe`); merging multiple tickets into one invoice; multi-currency; gold/asset/warehouse
special invoice types; NQ101 VAT-reduction fields. Rationale: restaurant walk-ins rarely need
adjust/replace, and each adds state + screens; keep the capstone lean, leave hooks open.

---

## 3. State machine

`EInvoice.Status` (varchar(20)):

```
                    grace window (edit buyer / lookup MST)
                          ┌───────────────┐
[CloseTicket] ──create──▶ │    PENDING    │ ──worker(now≥scheduled) | "Publish now"──┐
 (enabled)                └───────────────┘                                          ▼
                                                                              ┌──────────────┐
   PENDING ──cashier cancel (no VAN call)──▶ CANCELLED                        │  PUBLISHING  │──SaveSign──▶ MInvoice
                                                                              └──────────────┘
                          trang_thai=4 (success) ─────────────────▶ PUBLISHED (Mcqt, InvoiceNumber, LookupCode) [locked]
                          trang_thai=5 / timeout / error ──────────▶ FAILED (RetryCount++, LastError)
                                                                              │
   FAILED ──worker(RetryCount<max) | "Retry"──▶ PUBLISHING ◀─────────────────┘
   PUBLISHED ──cashier cancel──▶ HuyHoaDon ──▶ CANCELLED
```

MInvoice `trang_thai` → RPOM status mapping (`MInvoiceStatusMapper`):
`4` → PUBLISHED · `5` → FAILED · `0/1/2/3/6` → PUBLISHING · `is_tthdon==1` → CANCELLED.

**Self-healing / recovery:**
- **PENDING & due** (`ScheduledPublishAt <= now`) → publish.
- **FAILED & RetryCount < max_retry** → retry.
- **PUBLISHING stuck > 2 min** (crash mid-call) → re-attempt (see Open Issue #1 for the caveat).
- Idempotency via `key_api` means a re-attempt never double-issues (assuming MInvoice honors it).

---

## 4. Configuration (`ConfigValue`)

Seeded by `ConfigValueSeeder` (defaults below); admin edits at runtime. Catalog in `ConfigCodes`.

| Code | Type | Default | Meaning |
|---|---|---|---|
| `einvoice.enabled` | BOOL | `false` | Master switch for auto-issue. **Off by default** so nothing publishes until configured. |
| `einvoice.minvoice_base_url` | TEXT | `https://0106026495-999.minvoice.site` | MInvoice host (test tenant). |
| `einvoice.username` | TEXT | `""` | MInvoice API username. |
| `einvoice.password` | TEXT | `""` | MInvoice API password. *(plaintext — see Open Issue #3)* |
| `einvoice.ma_dvcs` | TEXT | `VP` | Đơn vị cơ sở. |
| `einvoice.invoice_series` | TEXT | `""` | Ký hiệu HĐ máy tính tiền (e.g. `1C25MYY`). Required; from `GetTypeInvoiceSeries`. |
| `einvoice.payment_method_name` | TEXT | `TM/CK` | Payment method text on the invoice. |
| `einvoice.publish_delay_minutes` | NUMBER | `5` | Grace window before auto-publish. |
| `einvoice.max_retry` | NUMBER | `5` | Worker retry cap for FAILED rows. |
| `einvoice.poll_interval_seconds` | NUMBER | `15` | **Currently inert** — see Open Issue #2. |
| `einvoice.taxlookup_quickmaster_url` | TEXT | `""` | QuickMasterAPI base URL for MST lookup. |
| `einvoice.taxlookup_api_key` | TEXT | `""` | Auth key to QuickMasterAPI (optional). |

---

## 5. Data model — `EInvoice` (1:1 with Ticket, PK = FK = TicketId)

Existing fields kept: `CustomerName`, `TaxCode?`, `Address?`, `Email?`, `IssuedAt?`,
`ExternalInvoiceNumber?`, `Notes?`, `CreatedAt`, `UpdatedAt`.

Added for the lifecycle (migration `AddEInvoiceLifecycle`):
`Status`, `BuyerType`, `PhoneNumber?`, `Cccd?`, `ScheduledPublishAt?`, `Mcqt?`,
`LookupCode?` (sobaomat), `InvoiceGuid?` (hoadon68_id), `InvoiceSeries?`, `InvoiceNumber?` (shdon),
`RetryCount`, `LastError?`, `PublishedAt?`, `Version` (optimistic concurrency token).
Index on `(Status, ScheduledPublishAt)` for the worker's due-query.

Invoice lines are taken from the immutable `TicketInvoice` + `TicketInvoiceLine` snapshot; no
separate e-invoice line table.

---

## 6. Components / files

**Domain** (`Rpom.Domain/Sales/`): `EInvoice.cs`, `EInvoiceStatus.cs`, `EInvoiceBuyerType.cs`, `EInvoiceErrors.cs`.

**Application** (`Rpom.Application/`):
- `Abstraction/EInvoicing/`: `IEInvoiceGateway` + records (`EInvoicePublishRequest`, `EInvoiceLineData`, `EInvoicePublishResult`), `ITaxCodeLookup` + `TaxpayerInfo`, `IEInvoicePublishService`.
- `EInvoicing/EInvoicePayloadBuilder.cs` (pure: snapshot → request), `EInvoicing/MInvoiceStatusMapper.cs` (pure: VAN codes → status).
- `EInvoicing/PublishEInvoice/EInvoicePublishService.cs` (publish-one orchestration).
- `EInvoicing/ProcessPendingEInvoices/` (worker command).
- Use cases: `EInvoicing/{LookupBuyerByTaxCode, UpdateEInvoiceBuyer, PublishEInvoiceNow, CancelEInvoice, GetEInvoiceStatus}/`.
- `Cashier/CloseTicket/CloseTicket.cs` extended to create the PENDING row.

**Infrastructure** (`Rpom.Infrastructure/EInvoicing/`): `MInvoiceGateway.cs`, `QuickMasterTaxCodeLookup.cs`,
`IEInvoiceConfig.cs` + `EInvoiceConfig.cs` (reads ConfigValue), `EInvoicePublishJob.cs` + `ConfigureEInvoicePublishJob.cs` (Quartz).
DI in `DependencyInjection.cs` (`AddEInvoicing`).

**API** (`Rpom.Api/Endpoints/Cashier/EInvoicing/`): 5 endpoints (§7).

---

## 7. HTTP endpoints (persona: Cashier)

| Method + path | Permission | Purpose |
|---|---|---|
| `GET api/cashier/einvoice/lookup?taxCode=` | `einvoice:update_buyer` | Look up company by MST (via QuickMasterAPI) to auto-fill buyer. |
| `PUT api/cashier/einvoice/{ticketId}/buyer` | `einvoice:update_buyer` | Set buyer info (only while PENDING/FAILED). |
| `POST api/cashier/einvoice/{ticketId}/publish` | `einvoice:publish` | Publish now (skip grace window / manual retry). |
| `POST api/cashier/einvoice/{ticketId}/cancel` | `einvoice:cancel` | Cancel (PENDING: local; PUBLISHED: HuyHoaDon). |
| `GET api/cashier/einvoice/{ticketId}` | `einvoice:view` | Status for FE polling. |

---

## 8. MInvoice API integration reference

- Auth: `POST {base}/api/Account/Login` `{username,password,ma_dvcs}` → `{token}`. Header on all
  other calls is literally `Authorization: Bear <token>` — note the non-standard **"Bear"**
  (not "Bearer"); this is MInvoice's actual API quirk, confirmed against F2's integration.
- Publish: `POST {base}/api/InvoiceApi78/SaveSign` (payload built by `MInvoiceGateway.BuildSavePayload`).
- Status: `GET {base}/api/InvoiceApi78/GetInfoInvoice?seri=&number=` or `?keyApi=`.
- Cancel: `POST {base}/api/InvoiceApi78/HuyHoaDon`.
- PDF: `GET {base}/api/InvoiceApi78/PrintInvoice?id={guid}`.
- Persisted from the response: `hoadon68_id` (guid), `macqt`, `sobaomat` (lookup code), `shdon` (number).

**Test-tenant caveat:** on the test tenant MInvoice **overwrites** the buyer tax code / legal name /
address with MInvoice's own company info (to protect real businesses). Printed test invoices will
not show the real customer — this is expected, not a bug.

---

## 9. Money mapping (important — this had a bug)

The taxable base sent to MInvoice **must include service charge**. RPOM's totals are:
`TotalAmount = Subtotal − Discount + ServiceCharge + VAT`, and `VatAmount` already includes VAT
on the service charge. The payload therefore sends:
- `AmountWithoutVat = Subtotal − Discount + ServiceCharge` (header) and
  `LineSubtotal − TotalDiscount + ServiceChargeAmount` (line),
so that `AmountWithoutVat + VatAmount == TotalAmount` — the equality MInvoice validates.

> **Rationale / history:** the first implementation omitted service charge from `AmountWithoutVat`,
> which made the invoice fail MInvoice's balance check (or understate taxable revenue) for any bill
> with a service charge — i.e. most bills, since the default is 5%. Caught in final review and fixed
> (`fix(einvoice): include service charge in taxable base sent to MInvoice`). A regression test with
> non-zero service charge now asserts the balance invariant at both line and header level.

`ma_thue` (tax rate code) is `VatPercent` rounded to an integer string (`"10"/"8"/"5"/"0"`).
Non-standard rates (e.g. 8.5) would round wrong; not guarded today (Open Issue #4).

---

## 10. Concurrency & safety

- `EInvoice.Version` is an EF optimistic-concurrency token. Two writers starting from the same row
  version → the second gets `DbUpdateConcurrencyException`, converted to a `Conflict` result by the
  global pipeline. This handles the naive double-click race.
- `EInvoicePublishService` additionally **skips a row already `PUBLISHING`** unless it has been stuck
  > 2 minutes, and refreshes `UpdatedAt` when it flips to `PUBLISHING`, so a fresh in-flight publish
  isn't mistaken for stuck. This closes the window where the worker and a manual "Publish now" could
  both call the VAN for the same ticket.
  > **Rationale:** `[DisallowConcurrentExecution]` on the Quartz job only prevents overlapping runs of
  > the same job in one process — it does not stop a manual endpoint from racing the worker. The
  > status guard + stuck-threshold is what actually prevents concurrent SaveSign calls.
- On a non-Ok gateway result, MInvoice identifiers (`InvoiceGuid`/`Mcqt`/`LookupCode`/`InvoiceNumber`)
  are still persisted if returned, so a later retry has a local record of an invoice the VAN may
  already hold for that `key_api`.
- The worker batch isolates per-item failures (try/catch per ticket, `Response(Processed, Failed)`),
  so one bad ticket at the head of the queue can't starve the rest of the batch.
- Mutating handlers (`UpdateEInvoiceBuyer`, `CancelEInvoice`) write an `AuditLog` row inline, per
  repo rule §8. `EInvoicePublishService` does **not** — it runs in a background worker with no acting
  staff (there is no `ICurrentStaff` in that context); its transitions are traceable via `Status`,
  `PublishedAt`, `LastError`, `RetryCount` on the row instead.

---

## 11. Open issues / known limitations

1. **Stuck-PUBLISHING recovery re-submits `SaveSign`.** The reconcile path for a row stuck in
   PUBLISHING re-runs the full publish (trusting MInvoice's `key_api` dedup) rather than calling
   `GetInfoInvoice` first. **Safer option (recommended):** query status first and only re-publish if
   MInvoice has no record of the `key_api`. Needs confirmation of MInvoice's idempotency behavior via
   smoke test before deciding. Not changed yet because it depends on unverified vendor behavior and
   the consequence of a wrong guess (duplicate legal invoice) is severe.
2. **`einvoice.poll_interval_seconds` is inert.** Quartz schedules a fixed 15s interval; the config
   key is not read, because `IConfigureOptions<QuartzOptions>.Configure` is synchronous and runs at
   startup while ConfigValue reads are async/DB-backed. **Recommended:** remove the key (YAGNI) or
   relabel it "fixed 15s, not runtime-configurable." Left as-is pending a call from the team.
3. **Password stored in plaintext** in `ConfigValue`. Acceptable for the capstone; a production system
   should encrypt at rest (e.g. `IDataProtector`) or use a secret store.
4. **No domain guard forcing standard VN VAT rates.** A misconfigured item VAT like 8.5 would be sent
   as `"9"`. Low likelihood (rates are policy-fixed); no validation stops it today.

---

## 12. Testing status

- Unit/integration tests: **311/311 passing** (308 Application via Testcontainers Postgres + 3 Domain).
  Covers payload builder (incl. service-charge invariant), status mapper, publish service (success /
  fail / skip-in-flight / stuck-retry / keep-VAN-ids), CloseTicket auto-create (enabled/disabled),
  worker due-selection + per-item fault isolation, update-buyer + cancel guards + audit logs.
- **Not yet done: end-to-end smoke test against a live MInvoice tenant** — blocked on credentials.
  When creds are available, drive: close ticket → PENDING → (lookup MST / set buyer) → worker or
  "publish now" → PUBLISHED with MCQT → get PDF → cancel. Also test double-submit of the same
  `key_api` to confirm the `88` dedup behavior (informs Open Issue #1).

---

## 13. Credentials required to run

Set in `ConfigValue` (see §4): `einvoice.enabled=true`, `einvoice.username`, `einvoice.password`,
`einvoice.ma_dvcs`, `einvoice.minvoice_base_url`, `einvoice.invoice_series` (an "M" series from
`GetTypeInvoiceSeries`), `einvoice.taxlookup_quickmaster_url` (+ `einvoice.taxlookup_api_key` if the
proxy requires it). **Dependency on the F2 side:** QuickMasterAPI must expose an HTTP endpoint that
takes a tax code and returns `{ten_cty, dia_chi}` (RPOM calls `{url}?tax={mst}`). If that endpoint's
response shape differs, `QuickMasterTaxCodeLookup` must be adjusted to match.
