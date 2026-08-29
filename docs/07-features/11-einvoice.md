# 11 — E-Invoice (Hóa đơn điện tử qua MInvoice)

> Status: **implemented, not yet smoke-tested against a live MInvoice tenant** (needs credentials).
> Branch: developed on `feature/einvoice-minvoice`, **now merged into `feature/cashier-pricing`**
> (all local work is consolidated there). Spec: `docs/superpowers/specs/2026-07-11-minvoice-einvoice-integration-design.md`.
> Plan: `docs/superpowers/plans/2026-07-12-minvoice-einvoice-integration.md`.
> Last reconciled with source: 2026-07-12 (after the QuickMasterAPI `TaxCode_Search` parser fix).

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

## MInvoice configuration lives in one un-committed script

Every `einvoice.*` key is **tenant-specific or secret**, so `ConfigValueSeeder` writes them all
**empty** — including `minvoice_base_url` and `ma_dvcs`. Committed code never guesses a tenant
value: a wrong default is worse than an empty one, because it silently overwrites a correct config
on the next reseed instead of failing loudly.

The real values live in exactly one place:

```
scripts/einvoice.local.sh     # gitignored via *.local.sh — NEVER commit
```

```bash
./scripts/einvoice.local.sh            # load config into the dev database
./scripts/einvoice.local.sh --show     # print current state, change nothing
./scripts/einvoice.local.sh --test     # load, then run the live tests
```

The script UPSERTs, so it works whether or not the seeder has run, and it reports state without
echoing the password or API key. `LiveEInvoiceIntegrationTests` reads these values back out of the
database through `ConfigValueService`, which is why a database reset requires re-running it.

**If the file is missing** (new machine, or `git clean -ffdx` removed it) recreate it with these
keys — get the values from the team password manager, not from git:

| Key | Kind |
|---|---|
| `einvoice.enabled` | `true` / `false` |
| `einvoice.minvoice_base_url` | `https://<MST>-<tenant>.minvoice.site` (test) or `.minvoice.app` (prod) |
| `einvoice.username` / `einvoice.password` | MInvoice API account |
| `einvoice.ma_dvcs` | branch code issued by MInvoice |
| `einvoice.invoice_series` | cash-register series — 5th character must be `M` |
| `einvoice.taxlookup_quickmaster_url` | QuickMasterAPI proxy (MInvoice whitelists its IP, not ours) |
| `einvoice.publish_delay_minutes` / `max_retry` | operational tuning |

⚠️ `git clean -ffdx` deletes gitignored files. Keep a copy in the team password manager — the file
in the repo is a convenience, not the backup.

## 2. Key design decisions and rationale

| Decision | What we chose | Why (rationale) |
|---|---|---|
| **Auto-issue at close** | Every closed ticket gets an e-invoice request when the feature is enabled | Cash-register model (NĐ70): a machine-issued invoice per sale, not on-demand only. Matches the entity `EInvoice` being 1:1 with `Ticket`. |
| **Async, not sync** | `CloseTicket` only creates a `PENDING` row and commits; a Quartz worker publishes later | A POS must be able to close a bill even if the VAN is slow or down. Blocking checkout on a third party is unacceptable for a cashier flow. |
| **Poll-worker orchestration** | One self-healing Quartz job every 15s, no domain-event/outbox path | Single mechanism = less code, easier to reason about. It re-scans every tick, so a crashed or failed publish is naturally retried. Matches RPOM's "polling, not WebSocket" philosophy. |
| **Grace window** | Publish is deferred `einvoice.publish_delay_minutes` (default 5) after close | Real restaurant need: a customer who wants a company invoice needs time to give their tax code; walk-ins need nothing and just auto-publish. |
| **Manual publish + cancel buttons** | Cashier can force-publish (skip the wait / retry) and cancel | Fallback when the worker fails; and for customers in a hurry. |
| **Idempotency via a persisted per-request GUID** | `EInvoice.KeyApi` (`Guid("N")`, generated at row creation, stored unique in `e_invoices.key_api`) is sent as `key_api` | MInvoice dedups on `key_api` across the whole tenant, so retries are safe — but the key must be globally unique. It was `TicketId.ToString()` until 2026-08-29, when a production ticket matched an invoice another environment had issued under the same id. **This file is a stale snapshot (2026-08-08); the maintained version is `~/CapstoneProject/docs/07-features/18-e-invoice.md` — read that one.** |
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

**Also out of scope: OFFLINE invoicing (decided 2026-07-12).** RPOM is **online-only** — it does not
self-generate the lookup code (`sobaomat`) nor buffer invoices for a network outage, even though the
official máy-tính-tiền model allows it. See §3.0 for the full rationale. The async worker already means
an outage never blocks closing a bill; the invoice simply publishes once connectivity returns.

---

## 3. The cash-register model & state machine

### 3.0 How the máy-tính-tiền flow actually works

MInvoice's official integration diagram ("Mô hình tích hợp hóa đơn điện tử khởi tạo từ Máy tính tiền")
defines the flow. Understanding it explains every design decision below.

**Four parties.** RPOM (phần mềm bán hàng) talks **only** to MInvoice (giải pháp HĐĐT). MInvoice talks
to the T-VAN (tổ chức nhận/truyền/lưu trữ), which talks to the tax authority (CQT). RPOM never contacts
the CQT.

**The flow:**
1. POS sends the sale data to MInvoice to create the invoice → `SaveSign`.
2. MInvoice **immediately issues the tax-authority code (MCQT)** "theo quy định của CQT" and returns it
   to the POS → `macqt`.
3. POS prints the customer's receipt bearing the **lookup code** (MÃ TRA CỨU) → `sobaomat`.
4. MInvoice delivers the invoice XML to the buyer (email/website) if requested.
5. **At end of day**, MInvoice batches, digitally signs and transmits the invoices to the CQT.
6. The T-VAN validates the structure and forwards to the CQT.

**Why this matters (and why `trang_thai` stays at 2):** the CQT submission is a **once-a-day batch**
(step 5), not a per-invoice realtime call. So an invoice sits at `trang_thai=2` ("Đã ký") — *with a
valid MCQT already in hand* — for the rest of the day. The MCQT (step 2) is what makes the invoice
legally valid, and it arrives instantly, because a shop cannot make the customer wait for the CQT.
→ This is exactly why **"MCQT present = PUBLISHED"** (§3.2) and why **PUBLISHED is terminal** (§3.3).

**Two different codes — do not confuse them:**

| | **Lookup code** (`sobaomat`) | **Tax authority code** (`macqt`) |
|---|---|---|
| Purpose | Lets the **customer look their invoice up** | The legal "có mã CQT" marker |
| Shape | ≤16 chars, e.g. `B9836331AB4686BC` | 23 chars, e.g. `M1-26-RV1DV-20000000420` |
| Issued by | MInvoice (or the POS may generate & send it) | MInvoice, per CQT rules (chars 5-9 are CQT-issued) |
| Stored in | `EInvoice.LookupCode` | `EInvoice.Mcqt` |

**Scope decision — ONLINE ONLY (2026-07-12).** The official model also asks the POS to keep selling
while offline (print the receipt with a self-generated lookup code, push to MInvoice when the network
returns — MInvoice supports this by letting the POS supply `sobaomat` itself). **RPOM deliberately does
NOT implement offline invoicing.** We let MInvoice generate `sobaomat` and require connectivity to
publish. Rationale: capstone scope; the async worker already means a network outage never blocks
closing a bill (the invoice just publishes later once connectivity is back). Do not re-open this.

### 3.1 State machine

`EInvoice.Status` (varchar(20)):

```
                    grace window (edit buyer / lookup MST)
                          ┌───────────────┐
[CloseTicket] ──create──▶ │    PENDING    │ ──worker(now≥scheduled) | "Publish now"──┐
 (enabled)                └───────────────┘                                          ▼
                                                                              ┌──────────────┐
   PENDING ──cashier cancel (no VAN call)──▶ CANCELLED                        │  PUBLISHING  │──SaveSign──▶ MInvoice
                                                                              └──────────────┘
                          MCQT present (or trang_thai=4) ──────────▶ PUBLISHED (Mcqt, InvoiceNumber, LookupCode) [locked, terminal]
                          trang_thai=5 / timeout / error ──────────▶ FAILED (RetryCount++, LastError)
                                                                              │
   FAILED ──worker(RetryCount<max) | "Retry"──▶ PUBLISHING ◀─────────────────┘
   PUBLISHED ──cashier cancel──▶ HuyHoaDon ──▶ CANCELLED   (see Open Issue #2 — may be rejected)
```

MInvoice `trang_thai` → RPOM status mapping (`MInvoiceStatusMapper`):
`is_tthdon==1` → CANCELLED · `5` → FAILED · **`4` OR a present MCQT** → PUBLISHED · `0/1/2/3/6` (no MCQT) → PUBLISHING.

### 3.2 The máy-tính-tiền completion rule (verified live 2026-07-12)

This is the single most important behavioural difference from a normal e-invoice, and it is deliberate:

| | Normal e-invoice (`T` series) | **Cash register (`M` series)** |
|---|---|---|
| How the tax code is granted | Submitted to the CQT, wait for approval → `trang_thai` reaches **4** | **MCQT is issued immediately** on SaveSign |
| What "issued" means | `trang_thai == 4` | **`macqt` is present** |
| Why | The CQT must approve first | A shop cannot make the customer wait for the CQT; NĐ70 allows on-the-spot code issuance, with data forwarded to the CQT in batches afterwards |

MInvoice's own docs state it plainly: *"Sau khi phần mềm bán hàng gửi dữ liệu lên M-Invoice, M-invoice sẽ
sinh mã cơ quan thuế để phần mềm bán hàng lưu và hiển thị lên bill cho khách hàng"* (wiki, "Mã cơ quan thuế cấp").

Observed on the live tenant: SaveSign returns `trang_thai=2` ("Đã ký") **with a valid 23-char MCQT**
(e.g. `M1-26-RV1DV-20000000420`, whose 5 middle chars are CQT-issued), and the invoice **stays at
`trang_thai=2` indefinitely** — re-checked minutes later, four invoices were all still `2`. So:

- **An invoice carrying a MCQT is legally issued → RPOM marks it PUBLISHED and prints the MCQT on the bill.**
- Requiring `trang_thai=4` would leave every issued invoice stuck in PUBLISHING forever.

### 3.3 There is no callback — status is pull-only

MInvoice does **not** push/webhook anything back. The only way to learn an invoice's state is to call
`GET /api/InvoiceApi78/GetInfoInvoice?seri=&number=` (or `?keyApi=`), exposed as
`IEInvoiceGateway.GetStatusAsync`.

**Design decision (2026-07-12): PUBLISHED is terminal — RPOM does not keep polling after a MCQT is
obtained.** `EInvoicePublishService.PublishAsync` returns early for PUBLISHED/CANCELLED rows, and the
worker's due-query never selects them. Rationale: once the MCQT exists the sale is done, the bill is
printed and the customer has left; the subsequent CQT batch-reporting is MInvoice's responsibility.
**Consequence (accepted):** if MInvoice/the CQT later flips the invoice (e.g. `trang_thai=5` because a
summary report was rejected), RPOM will not notice. A periodic re-reconcile job for PUBLISHED rows was
considered and **deliberately deferred** as unnecessary for this scope.

**Self-healing / recovery:**
- **PENDING & due** (`ScheduledPublishAt <= now`) → publish.
- **FAILED & RetryCount < max_retry** → retry.
- **PUBLISHING stuck > 2 min** (crash mid-call) → re-attempt (safe: `key_api` dedup, see Open Issue #1).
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
| `einvoice.ma_dvcs` | TEXT | `VP` | Mã đơn vị cơ sở. ⚠️ Value is ambiguous: the MInvoice wiki login example shows `"VP"` (default đơn-vị-cơ-sở), but F2's working integration sends the **restaurant's tax code** (`S_EInvoiceTaxCode`) here. The correct value depends on how the tenant's đơn-vị-cơ-sở is configured — confirm on the portal. Login sends this under **both** `ma_dvcs` and `madvcs` keys (see §8). |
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

**Migrations:** `AddEInvoiceLifecycle` adds all the columns above. A second, **empty** migration
`ReconcileEInvoiceSnapshot` exists only to fix the EF `ModelSnapshot` after merging the e-invoice
branch into `cashier-pricing` (the merge took cashier-pricing's snapshot, which lacked these columns;
the empty Up/Down avoids re-adding them while the regenerated snapshot brings the model back in sync).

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

- Auth: `POST {base}/api/Account/Login` `{username, password, ma_dvcs, madvcs}` → `{token}`.
  We send the đơn-vị-cơ-sở under **both** `ma_dvcs` (wiki spelling) and `madvcs` (the spelling F2's
  working integration actually uses, `QuickMasterAPI2024/Lib/Invoice/MInvoice.cs:25`) so it carries
  regardless of which key MInvoice reads. Header on all other calls is literally
  `Authorization: Bear <token>` — the non-standard **"Bear"** (not "Bearer") is MInvoice's real quirk,
  confirmed against F2.
- Publish: `POST {base}/api/InvoiceApi78/SaveSign` (payload built by `MInvoiceGateway.BuildSavePayload`).
- Status: `GET {base}/api/InvoiceApi78/GetInfoInvoice?seri=&number=` or `?keyApi=`.
- Cancel: `POST {base}/api/InvoiceApi78/HuyHoaDon`.
- PDF: `GET {base}/api/InvoiceApi78/PrintInvoice?id={guid}`.
- Persisted from the response: `hoadon68_id` (guid), `macqt`, `sobaomat` (lookup code), `shdon` (number).
- **Response parsing gotcha (verified live):** MInvoice responses contain **duplicate property names**
  (e.g. `ngayDi` twice). `System.Text.Json` `JsonNode`/`JsonObject` THROW on duplicate keys, which
  crashed every publish. The gateway reads responses via `JsonDocument` (which tolerates duplicates)
  instead — see `MInvoiceGateway.ReadAsync`.

**Test-tenant caveat:** on the test tenant MInvoice **overwrites** the buyer tax code / legal name /
address with MInvoice's own company info (to protect real businesses). Printed test invoices will
not show the real customer — this is expected, not a bug.

### 8.1 Tax-code lookup via QuickMasterAPI (verified 2026-07-12)

RPOM does not call MInvoice's MST-lookup directly (IP-whitelisted). It calls QuickMasterAPI's
`TaxCode_Search` endpoint, which proxies the upstream `http://mst.minvoice.com.vn/api/System/SearchTaxCode`
(F2's server IP is whitelisted). No auth/API key required — the endpoint is `[AllowAnonymous]`.

- **Call:** `GET {taxlookup_quickmaster_url}?TaxCode={mst}&langId=1`
  (param name is **`TaxCode`**, not `tax`; `QuickMasterAPI2024/Controllers/UtilityController.cs:40`).
- **Response** (QuickMasterAPI wraps the upstream in `result.Data`):
  ```json
  { "resultCode": "...", "msg": "...",
    "result": { "Data": {
      "ma_so_thue": "0106026495",
      "ten_cty": "CÔNG TY TNHH HÓA ĐƠN ĐIỆN TỬ M-INVOICE",
      "dia_chi": "Số nhà 16, ngõ 269/1, ... Hà Nội",
      "cqthue_ql": "...", "nguoi_dai_dien": null, "ngay_thanh_lap": null } } }
  ```
- RPOM (`QuickMasterTaxCodeLookup`) reads **`result.Data.ten_cty`** + **`result.Data.dia_chi`**, with a
  fallback to top-level `ten_cty`/`dia_chi` in case the configured URL points straight at the upstream.

> **Rationale / history:** the first parser sent `?tax=` and read top-level `ten_cty`/`dia_chi` — both
> wrong for the QuickMasterAPI proxy (it wraps in `result.Data`, and the param is `TaxCode`). Fixed after
> reading `UtilityController.TaxCode_Search` → `SearchCodeTax.Search` and confirming the upstream field
> names by calling `mst.minvoice.com.vn/api/System/SearchTaxCode` directly (ground truth). The
> `result.Data` wrapper shape is derived from F2 source, not yet confirmed by calling QuickMasterAPI's
> own endpoint live — the top-level fallback covers a mismatch; verify during smoke test.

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
- **Where `GetStatusAsync` is actually used:** only inside `MInvoiceGateway.PublishAsync` when MInvoice
  answers `code=88` (duplicate `key_api`) — it then reconciles to find the invoice already issued for
  that key. The worker itself never polls status, because PUBLISHED is terminal (§3.3).

---

## 11. Open issues / known limitations

1. **Stuck-PUBLISHING recovery re-submits `SaveSign`** — trusting MInvoice's `key_api` dedup rather
   than querying `GetInfoInvoice` first. **RESOLVED / verified acceptable (2026-07-12):** a live test
   published the same `key_api` twice and got back the **same invoice** (same `shdon`, same guid) — no
   duplicate. MInvoice's `key_api` dedup is real, so the re-submit path is safe. (Could still be made
   marginally cheaper by calling `GetInfoInvoice` first, but not required for correctness.)
2. **Cancel of a just-signed máy-tính-tiền invoice can fail.** `HuyHoaDon` rejected an invoice at
   `trang_thai=2` (Đã ký, with MCQT) in the live test → the gateway returns `CancelNotAllowed`
   (handled gracefully, no crash). Cancel likely needs `trang_thai=4` (Thành công) or a different flow
   for máy tính tiền — **verify the exact cancel precondition with MInvoice before relying on Cancel.**
3. **`einvoice.poll_interval_seconds` is inert.** Quartz schedules a fixed 15s interval; the config
   key is not read, because `IConfigureOptions<QuartzOptions>.Configure` is synchronous and runs at
   startup while ConfigValue reads are async/DB-backed. **Recommended:** remove the key (YAGNI) or
   relabel it "fixed 15s, not runtime-configurable." Left as-is pending a call from the team.
4. **Password stored in plaintext** in `ConfigValue`. Acceptable for the capstone; a production system
   should encrypt at rest (e.g. `IDataProtector`) or use a secret store.
5. **No domain guard forcing standard VN VAT rates.** A misconfigured item VAT like 8.5 would be sent
   as `"9"`. Low likelihood (rates are policy-fixed); no validation stops it today.

---

## 12. Testing status

- Unit/integration tests: **367/367 passing** (364 Application via Testcontainers Postgres + 3 Domain).
  Covers payload builder (incl. service-charge invariant), status mapper (incl. MCQT-means-published),
  publish service (success / fail / skip-in-flight / stuck-retry / keep-VAN-ids), CloseTicket
  auto-create (enabled/disabled), worker due-selection + per-item fault isolation, update-buyer +
  cancel guards + audit logs.
- **Live integration tests DONE (2026-07-12)** — `LiveEInvoiceIntegrationTests`, gated by
  `RPOM_LIVE_EINVOICE=1` (skips in CI; creates real test invoices). Run against the real tenant with
  the real gateway classes + config from the dev DB. Results:
  - ✅ QuickMasterAPI tax lookup — valid MST returns company name/address; invalid MST → `LookupFailed`.
  - ✅ MInvoice publish (SaveSign) — real invoice issued, **PUBLISHED with a real MCQT** (`M1-26-...`).
  - ✅ `key_api` idempotency — double publish returns the SAME invoice (no duplicate).
  - ⚠️ Cancel — `HuyHoaDon` rejected an invoice at `trang_thai=2` (see Open Issue #2).
  - Two live bugs were found and fixed here: JsonDocument dup-key parsing (§8) and MCQT-means-published (§3).
- **Still not driven end-to-end through the HTTP layer / worker**: the live tests exercise the gateway
  directly; a full `CloseTicket → worker → PUBLISHED` run through the API + Quartz job is the remaining
  smoke test.

---

## 13. Credentials required to run

Set in `ConfigValue` (see §4): `einvoice.enabled=true`, `einvoice.username`, `einvoice.password`,
`einvoice.ma_dvcs` (see §4 note — wiki `VP` vs F2 restaurant-MST), `einvoice.minvoice_base_url`,
`einvoice.invoice_series` (an "M" series from `GetTypeInvoiceSeries`),
`einvoice.taxlookup_quickmaster_url`. `einvoice.taxlookup_api_key` is **not needed** — QuickMasterAPI's
`TaxCode_Search` is `[AllowAnonymous]`.

**Dependency on the F2 side:** the tax lookup uses QuickMasterAPI's existing `TaxCode_Search` endpoint
(`GET {host}/v1/Utility/TaxCode_Search?TaxCode={mst}&langId=1`), which already exists and needs no
auth. `einvoice.taxlookup_quickmaster_url` should be set to the full path up to `TaxCode_Search`. See
§8.1 for the exact response shape the parser expects.

A fill-in template for all of the above lives at repo root as `einvoice-credentials.local.md`
(git-ignored via `*.local.md`) — fill values there, then load into `ConfigValue`.
