# Rpom Backend — Changelog

Branch: `feature/cashier-pricing`

---

## Presentation resets use one hot kitchen and Restaurant mode (2026-09-02)

The production Presentation seed now creates only `BN` (Bếp Nóng) and `BL` (Bếp Lạnh). Items that
previously targeted `BN2` now target `BN`; drinks, cold dishes and desserts retain their `BL`
routing, while the Set Menu container remains unrouted so its component items determine kitchen
destinations. Postflight validation and July report-history generation now follow this unified
routing instead of reserving `BN` for historical ATC items.

Presentation baseline startup also sets `ticket.allow_multiple_open_per_table=false` inside the
baseline transaction, selecting Restaurant mode without changing the Essential seed's defensive
Quick Service default. A failed baseline rolls the mode change back together with all other seed
writes.

The home-server reset runbook no longer runs ATC history/KDS SQL by default. Existing ATC runtime
features and optional scripts remain available. Because Presentation seeding is create-or-verify,
production must remove and recreate its PostgreSQL volume once after deploying this change.

## A QUANTITY_ITEM policy discounts every item it names (2026-09-01)

`DiscountEvaluator` collapsed a policy to one winning condition, so a policy naming three items
discounted only the highest-scoring one and the other conditions went silently unused — no error, no
warning, and nothing on screen to say the configuration was half-ignored. It now returns the best
condition **per ItemId**, and `DiscountResolver` turns that into a percent per item.
`TicketRecomputeService` needed only to copy the map; the line that reads it was already keyed by
ItemId, so the dictionary that only ever held one entry now holds them all.

Tiered conditions on one item still collapse to their best tier. Summing them would stack
"buy 3 → 10%" and "buy 5 → 15%" into 25% for a customer who bought 5, and `HasDuplicateTriggers` does
not prevent that — tiers are a legitimate configuration, not a duplicate.

Policy ranking follows: `EffectiveDiscountAmount` is now the sum across matched items, because the
number that picks a policy has to equal the money that policy gives away. Ranking a multi-item policy
by its single best condition would let a smaller ticket-wide policy win while handing the customer
less. A multi-item policy can therefore now beat a TICKET_THRESHOLD policy that previously beat it —
a real behaviour change on existing configurations, not only new ones.

The total needs no separate cap: each condition is already clamped to its own item's subtotal, and
each item appears once after grouping, so the sum cannot exceed the ticket.

TICKET_THRESHOLD is unchanged end to end. No stored contract moved either —
`OrderItem.LineDiscountPercent` keeps its shape, so print, e-invoice, customer display, reports,
merge, split and `TicketItemSum` all needed no change, and there is no migration.

Demo seed data is unaffected: `GIAM10` and `GIAM100` are TICKET_THRESHOLD, and `GIAM_BIA` names a
single item, where the sum of one match equals the old max of one.

Ranking ties are deterministic now too. Both comparisons use a strict `>`, so a tie falls to whatever
is iterated first — and neither the policy query nor its `Include` in `SendOrder` had an `OrderBy`, so
that was whatever Postgres returned. Two policies worth the same money could print a different name on
the bill and in the AuditLog from one run to the next. Policies now order by `Id` (oldest wins, and it
survives a code rename the way ordering by `Code` would not) and conditions by `DisplayOrder` then
`Id` — `DisplayOrder` defaults to 0 and is not unique, so it is not a total order on its own.
`ApplyDiscountPolicy` gained the same `ThenBy(Id)` for the same reason. Summing across items makes
ties slightly likelier than a single value did, which is what surfaced this.
=======
## GetMenu hands the order screen an all-in modifier surcharge (2026-08-31)

`Modifier.ExtraPrice` is stored pre-VAT — it feeds `CartItem.ChoicePricePerUnit`, and
`PricingCalculator` folds that into `LineSubtotal` before any VAT is applied. The set-menu modal was
showing that raw figure next to a base price it took from `BasePrice`, so the whole dialog quoted
pre-VAT money while the menu card beside it, the info modal and the note modal all quote
`DisplayPrice` (all-in). Staff read two different numbers for the same dish.

`GetMenu.ModifierSpec` now carries `DisplayExtraPrice` alongside `ExtraPrice`, rounded with the same
`RoundingKeys.MenuDisplay` key as `MenuItem.DisplayPrice`. It is derived with the **set menu's**
VatPercent rather than the option's own, because the line carries a single rate: the surcharge is
taxed at whatever the combo is taxed at. The pre-VAT value stays on the contract — the cart is
written in pre-VAT money and still needs it.

## MinChoice/MaxChoice count portions, and the group limits hold from both sides (2026-08-31)

`SetMenuValidator` judged a choice category's MinChoice/MaxChoice on the number of *distinct*
options ticked, while the cashier screen has always summed quantity. So "chọn 2 món" satisfied by
two portions of one dish passed the FE and was rejected by the API, and the reverse — one dish at
qty 3 inside a max-2 group — passed the API and was blocked by the FE. The limits now count the
group's total selected quantity, which is the reading the cashier UI already shows.

The per-modifier bounds were checked against a running sum as each detail row was folded in, so the
same modifier arriving as two qty-1 rows tripped `MinPerModifier = 2` on the first row even though
the total was right. Quantity is aggregated per modifier before any limit is applied.

Configuration side: the three limit rules lived only in `SetModifiers`, so editing the group's
MaxChoice down underneath an existing modifier, or raising MinChoice past what the modifiers add up
to, silently broke the invariant from the other direction. They now live in
`ChoiceCategoryLimitRules` (Domain) and `UpdateChoiceCategory` re-runs them whenever Min/Max move.
Two gaps closed along the way: nothing checked that MinChoice was *reachable* at all — a required
group with no options, or one whose options top out below MinChoice, made the set menu unorderable
with no error at config time — and the sums counted switched-off modifiers, which `GetMenu` and
`AddCartItem` both filter out, so disabling an option could quietly strand MinChoice. `MaxChoice = 0`
is also rejected now; it rendered a group nobody could pick from.

## The final receipt prints what the customer handed over, and tells change from a refund (2026-08-30)

`GetPrintData` gains `TenderedAmount` and `RefundedAmount` on the KET_THUC payload, and narrows
`ChangeAmount` to change alone. The receipt used to print `Ticket.PaidAmount` under the caption
"Khách trả", but `CloseTicket` refuses to close unless `PaidAmount == TotalAmount`, so that row could
only ever reprint TỔNG CỘNG — and it sat directly above a non-zero "Tiền thối", which reads as
arithmetic that does not add up. The amount the customer actually handed over was never printed.

`Ticket.ChangeAmount` is `|Σ every negative payment row|`, which folds two different events into one
number: change from an over-tender, and money returned after the bill was already settled. A
6,000,000 bill paid in full and then discounted to 1,000,000 printed "Tiền thối 5,000,000". The rows
already tell the two apart — a change row hangs off its tender row via `ParentPaymentDetailId`, a
refund row stands alone — so the receipt now derives all three numbers from the rows and prints
"Hoàn lại" for the second case. `Ticket.ChangeAmount` itself is unchanged; reports still read it.

The payment block is grouped by method and summed net, so it adds up to TỔNG CỘNG. Listing the rows
raw printed the change row as if it were a second payment: "Tiền mặt 500,000" above
"Tiền mặt -50,000". Methods that net to zero drop out instead of printing a 0 line.

Print service side (separate repo): the template binds the new fields, drops the "Khách trả" row, and
hides "Tiền khách đưa" when it equals the total. Deploy the backend first — an older API omits the two
fields, they deserialize to 0, and the rows hide themselves.

## A fully split line keeps its quantity when it flips to CANCELLED (2026-08-30)

Draining the source line to 0 before marking it CANCELLED broke an invariant the rest of the system
relies on: `CancelOrderItem` leaves the quantity in place on a full-line cancel and puts the cancelled
amount on a shadow row for a partial one, so a CANCELLED row always carries a positive quantity meaning
"this many were cancelled". A row at 0 says "none were", and the cashier screen — which sizes the
cancelled row by summed quantity — hid it, which is exactly what keeping the row was meant to prevent.

The line now keeps its quantity and only flips status, matching the full-line cancel shape. Money is
unaffected: `TicketRecomputeService` filters CANCELLED rows out before pricing.

## Split reduces the source line instead of carrying the return across (2026-08-30)

`SplitTicket` loses its full-move branch. The source line is always reduced by the split quantity and
the destination always receives a NEW line; refund lines never leave the source ticket. A source line
emptied by the split — only possible when there is no return and the whole line goes — is marked
CANCELLED with a note naming the destination, so the batch keeps the record that the dish was sent to
the kitchen there.

Taking the whole *net* used to re-parent the source line together with its refund lines. The money was
right either way, since the net is the same, but the records were wrong at both ends. The destination
grew a return that never happened to its customer — and with it the right to return that quantity
again, because `remainingRefundableQty` reads the moved line's gross (6) against the returns already
spent (3). The source ticket lost every trace of the dish: both batches emptied and flipped to DELETED.

Quantities subtract from the gross, not the net: 6 ordered, 3 returned, 3 split leaves 3 on the source
beside the untouched −3, netting zero there and 3 on the destination.

The net-quantity threshold that made this fire arrived with `0846dd6` (2026-08-28), which was itself a
real fix — before it, split validated against the gross and would happily move 6 when only 3 remained,
letting the same return quota be spent on two tickets. That validation stays; only the handling at the
threshold changes.

## Every business date and time-of-day now reads in Vietnamese time (2026-08-30)

`Rpom.Application.Common.VietnamTime` becomes the one place UTC is converted, and ~20 call sites that
derived a calendar date, a time of day, an hour or a weekday straight off a UTC instant now go through
it. `ReservationBusinessDate` — previously the only place doing this correctly — delegates to it, so
there is a single implementation to be right or wrong about. Rule written up as CLAUDE.md §21.2.

The system holds two kinds of time that are not interchangeable: instants are UTC, while `date` and
`time` columns are Vietnamese business values (a shift declared 07:00–15:00, a price window, a work
date). Vietnam is UTC+7, so the two disagree about the day between 00:00 and 07:00 local — hours a
restaurant is still selling — and a time of day read off a UTC instant is 7 hours out all day.

What that was costing, worst first:

- **Pricing charged the wrong price.** `MenuPriceResolver` compared UTC against `PriceVariant`'s time
  window, `PriceTable`'s date window and the day mask, so a 17:00–20:00 happy hour ran 00:00–03:00, a
  price table took effect at 07:00 on its start date, and Monday's prices held for the first seven
  hours of Tuesday. It feeds both `GetMenu` and `AddCartItem`, so display and billing were both wrong.
  Discount day-of-week gates in `SendOrder`, `ApplyDiscountPolicy` and `TicketRecomputeService` were
  off the same way.
- **Reports were a day out.** `ReportFilter` anchored the window to 00:00 UTC, so "revenue for 30/08"
  meant 30/08 07:00 → 31/08 07:00 local and late-night takings landed in the previous day. Fixing that
  one file corrects the window for all 14 report queries; `RevenueReport` also bucketed trend, hourly
  and daily breakdowns by UTC, as did the two AI sales-operations queries.
- **Shift detection picked the wrong shift.** `LockSuggestionTools` and `RunLockSuggestionPipeline`
  matched UTC time-of-day against `Shift.BeginTime`; `HorizonResolver` put the "next 06:00" restock
  edge at 13:00 local. Hour and weekday labels fed to the model were mislabelled by 7 hours.
- **Schedule and swap lead times were off by 7 hours.** `WorkDate.ToDateTime(BeginTime, Utc)` treated a
  local shift start as a UTC instant across the swap and schedule handlers, and "today" in the
  schedule generators was the UTC date.
- **Cash vouchers were dated like the e-invoice bug.** `CreateReceive`/`CreatePayment` stamped
  `Document.DocumentDate` from the UTC date; kitchen history bucketed its day the same way.

Deliberately unchanged: local-only arithmetic (`AssignmentConstraintWarnings`, `ScheduleGenerator`,
`GetReservationSlotsForDate`) never touches UTC, and `DemandForecaster` keeps both its history buckets
and its forecast slots in UTC — they are only ever matched against each other and shown to no one, so
converting one side alone would break the pairing. Both carry a comment saying so.

Tests: new `VietnamTimeTests` covers the conversion itself; the fixtures that encoded UTC day
boundaries were rewritten to express Vietnamese ones rather than relaxed.

## E-invoice date is the Vietnamese sale date, and moves forward when stuck (2026-08-30)

`EInvoicePayloadBuilder.ResolveIssueDate(closedAtUtc, nowUtc)` replaces
`DateOnly.FromDateTime(snapshot.ClosedAt)`, and `EInvoicePublishService` computes it at publish time.

Two rules, both new. **The date is the Vietnamese calendar date**, via the new
`Rpom.Application.Common.VietnamTime`: timestamps are stored UTC and Vietnam is UTC+7, so a bill closed
at 01:30 local sat on the previous UTC day and every invoice issued between 00:00 and 07:00 carried
yesterday's date — hours a restaurant is still selling. **And it moves forward to today when the bill
is older**: invoice numbers within a series run with time, so once today's invoices hold numbers, an
invoice cannot be issued back into yesterday. A bill whose publish failed overnight would otherwise sit
FAILED until `max_retry` gave up. Moving forward is the correct value, not a workaround — it is the real
issuing date. The function only ever moves forward; backdating a tax document is never valid.

=======
## Kitchen menu separates set-menu components from options (2026-08-29)

`GetKitchenMenu` returns `ComponentItemIds` and `ModifierItemIds` as two lists per set menu, so the
lock board keeps a dish's role in each combo. It supersedes the single merged list added earlier the
same day, which delivered the badge and the checkbox but threw away the distinction the warning text
needs.

The union drives what the board shows — badge, and the "áp dụng cả trong combo" checkbox — so any dish
in any combo now gets the prompt. The split drives what it says, because the consequence differs: a
component locks the whole combo, an option only disappears from it, and the combo locks only once
every option of its choice category is locked. Nothing stops one dish from being a component of one
combo and an option of another, so the FE lists those two groups apart.

## Kitchen menu reports modifier options as set-menu children (2026-08-29)

`GetKitchenMenu.ComponentItemIds` now carries both kinds of `SetMenuDetail` child — COMPONENT dishes
and the options of an attached CHOICE_CATEGORY (via `Modifier`, skipping deactivated categories and
options). The station filter follows the same rule, so a combo tied to this station only through an
option now appears on the lock board; that already matched the gate `ItemAreaLockSupport.ResolveAsync`
applies when accepting a lock on a set menu.

Without the option in that list the FE built no parent-set relation, so the lock board hid both the
combo badge and the "Khóa luôn các combo chứa món này" checkbox, sent no `lockContainingSetMenus`, and
`LockItemArea` stored `AppliesToSetMenu = false` — which `GetMenu` ignores, leaving the option
selectable inside the combo on Cashier. For an item that exists only as a modifier it had no
`PriceEntry` either, so the lock changed nothing anywhere at all.

Backend-only; the FE needs no change because both kinds now flow through the path components already
used. What the flag *means* still differs by kind and is unchanged: a component locks the whole combo,
an option locks the combo only when it is the last unlocked one in its choice category.

=======
## E-invoice `key_api` is a persisted GUID, not the ticket id (2026-08-29)

`EInvoice.KeyApi` (`varchar(32)`, NOT NULL, unique — migration `AddEInvoiceKeyApi`) now holds a
`Guid.NewGuid().ToString("N")` generated once when the row is created. `EInvoicePayloadBuilder` and
`GetEInvoicePdf` read it from the row instead of recomputing `TicketId.ToString()`.

`key_api` is MInvoice's dedup key across the whole tenant, and every RPOM environment shares one
tenant while numbering tickets from 1 — so `TK-20260829-75` sent `key_api="75"`, matched an invoice
issued on 2026-08-23 from another database, and MInvoice returned that invoice instead of creating
one. The publish reported success while the sale went uninvoiced.

The migration backfills PENDING rows (never sent to the VAN) with fresh GUIDs and every other status
with `ticket_id::text`, so anything MInvoice may already hold keeps its original key for retries.
Rows already corrupted need a manual repair — see `docs/07-features/18-e-invoice.md` §11 #6.

=======
## Print payload exposes line VAT and discount details (2026-08-24)

`GET /api/print/data` now adds `discountAmount`, `lineDiscountPercent`,
`ticketDiscountPercent`, `vatPercent`, and `vatAmount` to every item line. `TAM_TINH`
maps the live values from `TicketItemSum`; `KET_THUC` maps the immutable close-time
values from `TicketInvoiceLine`, so final-bill reprints remain snapshot-correct.

`BEP` and `KIEM_MON` explicitly return zero for all five fields and keep their
no-money contract. The additive response enables receipt templates to render separate
`Giảm` and `VAT` columns without recalculating pricing in the Windows Print Service.
=======
## Sales operations AI reporting and top ordering staff report (2026-08-23)

Added `GET /api/reports/items/top-order-staff` (`report:item_consumption`) and the corresponding
read-only CQRS report. It returns every eligible item snapshot's signed net quantity and its
deterministic top three ordering staff rows (rank, staff identity, signed quantity, rounded share).
Rows require a closed ticket with inclusive `Ticket.ClosedAt`, non-zero and non-cancelled order item,
and non-null `Order.CreatedByStaffId`; counter/area use the live `Ticket` header. Negative
refund/replacement quantities remain and belong to the creator of their refund order. Percentages use
two decimal places, away-from-zero rounding, and are zero for a zero net denominator. The report is
operational rather than invoice-snapshot based, so `ItemReport` reconciliation is conditional on
staff attribution and compatible ticket/invoice counter-area dimensions. No export endpoint or
export UI was added.

The assistant now exposes exactly fourteen read-only tools:
`getSalesByPeriod`, `compareSalesPeriods`, `getTopSellers`, `analyzeItemPerformance`,
`getIngredientConsumption`, `getCashVariance`, `getStockLevel`, `explainConcept`, `presentReport`,
`getTopOrderStaffByItem`, `getTicketOperations`, `getCartOperations`, `getOrderItemOperations`, and
`getPaymentOperations`. Invoice tools remain for finalized financial questions; the four operational
tools read tickets, draft carts, sent order items, and payment details. Their inclusive event bases
are respectively ticket close/cancel/open, cart update, item sent, and payment processed/created.
Buyer PII, identity/tax data, QR tokens, secrets, and credentials are not projected.

Each operational envelope calculates full-set summary/breakdowns before returning deterministic detail
rows (default 25; requested range 1..200; hard 200). The shared final serializer enforces 16 KiB by
trimming rows only. Structured invalid-argument/query failures are model-visible rather than reading
`Result.Value` early. Visualization requires an explicit flat `breakdowns.*` path and rejects
truncated rows, envelope-level auto-descent, ambiguous breakdown objects, and nested arrays. The same
bounded payload is audited in `OutputJson`; because PostgreSQL normalizes `jsonb`, verification uses
semantic JSON equality rather than raw-string equality. Logged error messages are bounded to 500
characters.

Per-tool authorization closes a **pre-existing implementation gap**: `REJECTED_PERMISSION` and the
domain/XML audit contract had already promised per-tool permission auditing, but dispatch had not
enforced it. The chat endpoint still requires `ai:ask`, while each tool now also requires its mapped
business permission:

| Permission | Tools |
|---|---|
| `report:revenue` | `getSalesByPeriod`, `compareSalesPeriods`, `getTicketOperations`, `getPaymentOperations` |
| `report:item_consumption` | `getTopSellers`, `analyzeItemPerformance`, `getIngredientConsumption`, `getTopOrderStaffByItem`, `getCartOperations`, `getOrderItemOperations` |
| `report:shift` | `getCashVariance` |
| `inventory:view` | `getStockLevel` |
| no extra business permission | `explainConcept`, `presentReport` |

Permission denial is structured, logged, and never dispatches the underlying query.

---

## Fresh production presentation reset and self-contained ATC seed (2026-08-18)

The official ATC timing script previously required an arbitrary existing `OrderItem` as its
Order/Ticket/UOM template. A fresh production presentation database deliberately has no Orders or
OrderItems, so the first ATC seed failed before creating its 63 timing samples.

`atc_demo_seed.sql` now creates one marker-owned cancelled Ticket and terminal Order, resolves each
curated item's actual base UOM, and recreates only its own technical context on rerun. The new
home-server reset runbook deletes only the labelled Postgres volume (preserving Seq), drives
migrations and presentation seeders through API startup, applies private configuration, runs the two
official ATC scripts and verifies the complete defence-demo invariants.

---

## Cash-drawer expected cash uses closed-ticket revenue consistently (2026-08-17)

`CloseCashDrawer`, `GetCashDrawerSummary`, and `ShiftReport` previously used different recognition
rules. The summary counted CASH only from `TicketInvoice`s closed in the drawer window, while close
counted every successful CASH payment updated in the window, including partial payments on tickets
that remained OPEN. The pre-close summary could therefore disagree with the saved variance.

All three flows now use `CashDrawerFinancialCalculator`: opening cash plus CASH from invoices closed
within the session, plus active receives, minus active payments. Summary and Shift Report recompute
expected cash instead of trusting stored legacy values; Shift Report also recomputes variance from
the counted closing cash, so existing sessions display consistently without a data backfill.

---

## ATC cook-suggestion: VIP-area weight bonus (2026-08-15)

Dishes served in a VIP area now rank higher in the "cook next" list — implemented the ATC weight `w`
that v1 had pinned to 1, NOT a new override layer. `Index = (w/p)·exp(-max(slack,0)/(K·p̄))` with
`w = 1 + α·1[area is VIP]`.

Why a weight, not a Rush/Pin-style override: Rush/Pin are explicit human commands, so they win
absolutely; VIP is a passive attribute of the order (where the guest sits). Folding it into the
multiplicative weight keeps ATC's "Smooth & Stable" property — α scales only the efficiency term
(`w/p`), never urgency (`exp(slack)`), so there is no time-based step and a VIP dish does NOT always
win: a very urgent normal-area dish can still outrank a VIP dish with lots of slack. `p̄` (queue-wide
mean cook time) still averages over all candidates — it represents kitchen tempo, not VIP tempo.

Which areas count as VIP is a first-class flag on the area, not a name-match: added `Area.IsVip`
(bool, NOT NULL default false — migration `AddIsVipToArea`). Survives area renames and toggles per
area in the ERP area screen; α stays a runtime config so ops tune the magnitude separately.

Touchpoints:
- Domain/EF: `Area.IsVip` + `AreaConfiguration` default false + migration.
- Area CRUD: `CreateArea`/`UpdateArea` (command, response, audit diff), `GetArea`/`ListAreas`
  (response + projection), and the Create/Update Area endpoints' Request records now carry `IsVip`.
- `CookSuggestionScorer` — `CookCandidate` gains `IsVipArea`; `Rank(..., double vipWeightBonus = 0)`
  applies `w = 1 + (IsVipArea ? bonus : 0)`.
- `GetCookSuggestions` — query rows carry `Ticket.Table.Area.IsVip`; the handler reads the α config,
  flags candidates, and adds a display-only `VIP` badge (only when the bonus is active).
- Config (runtime-tunable): `kitchen.atc.vip_area_weight_bonus` (NUMBER, default `1.0`; `0` = off).
- ERP: area window (`WinArea`) gets a "Khu VIP (ưu tiên nấu)" toggle + grid column.
- Tests: `CookSuggestionScorerTests` adds VIP lift / non-override / α=0 no-op cases.

---

## Phone / email format validation on write commands (2026-08-15)

User-supplied phone and email were only length-capped (`MaximumLength`), never format-checked — any
string ≤ limit was accepted. Added shared FluentValidation rule-builder extensions
`ContactValidation.PhoneFormat()` / `EmailFormat()` (`src/Rpom.Application/Common/ContactValidation.cs`)
and wired them into every command that takes such input:

- `CreateStaffAccount`, `UpdateStaffAccount` — `Phone`, `Email`.
- `CreateReservation` — `CustomerPhone` (required: kept `.NotEmpty()`, added format).
- `UpdateTicketBuyer` — `Email`, `PhoneNumber`.
- `UpdateEInvoiceBuyer` — **had no `Validator` at all**; added one mirroring `UpdateTicketBuyer`
  (`TicketId`/`CustomerName`/`TaxCode`/`Address`/`Email`/`PhoneNumber`/`Cccd`) with the new format rules.

Rules (format-only; skip null/empty so optional fields still pass when omitted — required-ness stays
on each use case via `.NotEmpty()`):
- Phone: `^(0\d{9,10}|\+84\d{9,10})$` — local `0`+9–10 digits or `+84`+9–10 digits, trimmed. No
  spaces/dashes (handlers only `.Trim()`, so stored value stays canonical).
- Email: `^[^@\s]+@[^@\s]+\.[^@\s]+$`.

Errors surface as FluentValidation messages (Vietnamese) through the existing validation pipeline →
RFC 7807. Covered by `ContactValidationTests`. Purely additive; no schema/migration.

**Follow-up — tax code (MST) + CCCD/CMND format.** Added `ContactValidation.TaxCodeFormat()` /
`CccdFormat()` and wired them into the two buyer commands that carry those fields
(`UpdateTicketBuyer`, `UpdateEInvoiceBuyer`), alongside the existing length caps:
- MST: `^\d{10}(-\d{3})?$` — 10 digits, optional `-`+3-digit branch (e.g. `0312345678-001`).
- CCCD/CMND: `^(\d{9}|\d{12})$` — 12-digit CCCD or legacy 9-digit CMND.
Same skip-when-empty semantics. `ContactValidationTests` now covers all four fields (39 cases).

---

## Reservation hold-window overlap: exclusive boundaries (2026-08-15)

`ReservationWindow.Overlaps` now uses **exclusive** boundaries (`aStart < bEnd && bStart < aEnd`
instead of `<=`). Two hold windows that merely touch at a single instant no longer count as
contention — the earlier hold releases exactly when the later one begins.

Why: with `pre = grace = 30`, a booking at 9:00 holds `[8:30, 9:30]`. The floor-plan projection
(`GetReservationFloorPlanProjection`) compares that window against a hypothetical new booking's window
at the query time, so it was flagging the 9:00 booking for queries at **8:00** (window `[7:30, 8:30]`,
touching at 8:30) and **10:00** (window `[9:30, 10:30]`, touching at 9:30) — i.e. across the full
`±(pre+grace) = ±60 min` span, endpoints included. Exclusive boundaries drop those exact endpoints:
8:00 / 10:00 no longer show the 9:00 booking, while 8:01–9:59 still do.

Scope: affects both call sites of `ReservationWindow.Overlaps` — the projection above and
`CreateReservation` double-booking guard (BR-R1). A new booking whose window only touches an existing
hold at one instant is now allowed. `IsHeld` / `Phase` (hold display, lazy-expire) keep inclusive
boundaries — unchanged. Test `Overlaps_AdjacentTouchingWindows_True` flipped to
`Overlaps_AdjacentTouchingWindows_False`.

---

=======
## Production presentation baseline seeding (2026-08-15)

The presentation database had to be built by hand through NextERP the night before a defence:
two counters, 23 tables, three kitchens, 57 dishes with the nine ATC IDs the KDS scripts hard-code,
prices, discounts, BOMs and opening stock. Any typo surfaced on stage.

`Seed:PresentationBaseline=true` now builds that master data from a single declarative catalog
(`Database/Seeding/Presentation/`). It is off by default and, unlike `Seed:Demo`, it is allowed in
Production — it creates master data only, never a Ticket, Order, Payment, drawer or invoice, so the
five operational flows are still performed live.

- One transaction guarded by `pg_advisory_xact_lock`: several API replicas starting at once
  serialize instead of each posting its own opening stock.
- Create-or-verify, never update. An existing row that disagrees with the catalog throws naming the
  code or ID; opening stock is skipped for any item that already has a movement, so a rerun cannot
  top up or reset balances.
- Postflight refuses to commit unless exactly the nine ATC items route to `BN` (checked over every
  item, not just the seeded ones), all 57 dishes are priced, exactly `GIAM10` and `GIAM100`
  auto-apply, and the objects the presenter creates on stage are still absent.
- `SeedExecutionPolicy.Resolve` decides both flags before any seeder writes, so `Seed:Demo=true` in
  Production aborts startup instead of leaving a half-built baseline behind.
## Cross-counter reservation list (2026-08-13)

`GetReservationList` (`GET /api/reservations`) stays counter/date-required, unchanged — nothing else
reads it that way and touching it would ripple into the existing FE screen for no reason.

Added a separate use case, `GetAllReservations` (`GET /api/reservations/all`), for the new "xem tất cả
quầy" reservation screens: `counterId` is optional (omit to list every counter), `date` stays required
like `GetReservationList`, `status` stays optional. Same BR-R8 lazy no-show expiry as
`GetReservationList`; response items are the same shape plus `note` (`Reservation.Note`, not
previously exposed on the list). No `counterId`/`counterName` per item — deliberately out of scope for
this pass. FE's Danh sách đặt bàn screen (`ReservationListPage.tsx`) now calls this endpoint instead of
the old one, purely to pick up `note` — it still passes its single home `counterId`, no cross-counter
UI wired yet.

## Fix 500 on the cash-document list (2026-08-10)

`ListCashDocuments` filtered on `CashDrawerSessionId`/`CounterId` **after** projecting the join into
the positional `Response` record, leaving EF to translate member access on a constructor-bound
projection. It is the only handler in Application that filters after a join projection — every other
one filters first — and the endpoint had no caller until the POS screen shipped, so the translation
failure had never been reached.

Filters now run on the joined entities before the projection.

## Rushing is limited to dishes still being cooked (2026-08-10)

`RushOrderItem` accepted READY lines, so a dish the kitchen had already finished could still be
hurried — the fire marker appeared next to something waiting to be carried out, not cooked.

Turning rush ON now requires PENDING or PROCESSING (`OrderItem.NotRushable`). Turning it OFF is
deliberately left open to any active line, including READY: a dish rushed while PROCESSING must
still be clearable after it turns READY, otherwise the marker sticks until the line leaves the
board.

## Endpoints now use the permissions declared for them (2026-08-10)

An audit of all 70 authorised endpoints against the 74-entry catalogue found three endpoints
gated on a permission that does not describe what they do, and `ticket:apply_discount` seeded,
granted to Manager and Cashier, and used by nothing:

| Endpoint | Was | Now |
|---|---|---|
| `ApplyDiscountPolicy` | `order:send_kitchen` | `ticket:apply_discount` |
| `RemoveDiscount` | `order:send_kitchen` | `ticket:apply_discount` |
| `GetReservationFloorPlanProjection` | `reservation:create` | `reservation:view` |

The discount pair mattered: Order Staff holds `order:send_kitchen` and not
`ticket:apply_discount`, so it could apply and remove discounts. Manager and Cashier already
hold the correct permission, so nothing they do changes.

`order_item:rush` was added for `RushOrderItem`, which had been borrowing `order:send_kitchen`
for want of anything better. `order:send_kitchen` now guards exactly one endpoint — `SendOrder`.

Existing accounts are backfilled: `AccessSeeder.BackfillRushPermissionAsync` grants the new
permission to everyone already holding `order:send_kitchen`, because only the bootstrap Owner
picks up new catalogue entries automatically and nobody would know to re-apply role defaults.

Still unresolved, listed here rather than changed silently:
- `role:manage` is dead; the role endpoints run on `staff_account:manage`. No role default
  grants `role:manage`, so switching would lock everyone except Owner out.
- `e_invoice:issue` is dead and looks like a duplicate of `einvoice:publish`.
- `ai:view_notifications` is dead.

## Issue an e-invoice by hand when the bill closed without a request (2026-08-10)

`CloseTicket` is the only writer of the `EInvoice` table and only runs when `einvoice.enabled` was
on as the bill closed. Every other use case opened with a lookup that returned
`EInvoice.NotFound`, so a bill closed while the flag was off could never be invoiced — switching
the flag on afterwards does not backfill. The bill content was always available: `TicketInvoice`
is written unconditionally.

`ManualEInvoiceRequest` now creates the row on demand for a CLOSED ticket that has a snapshot:
`GetEInvoiceDetail` renders a draft without writing, `UpdateEInvoiceBuyer` and
`PublishEInvoiceNow` create it when they need it.

Such rows get `ScheduledPublishAt = null` so the worker's `ScheduledPublishAt <= now` filter never
picks them up — opening the dialog must not cause an invoice to be filed on its own.

## Split the e-invoice worker switch from the feature switch (2026-08-10)

`einvoice.enabled` gated two unrelated decisions: whether `CloseTicket` creates an `EInvoice`
request, and whether the background worker publishes pending ones. Turning the feature off
therefore also disabled manual issuing — and since `CloseTicket.cs:204` is the only writer of
that table in the whole codebase, a bill closed while the flag was off could never be invoiced,
even after switching the flag back on.

New `einvoice.auto_publish_enabled` (BOOL, seeded false) now gates the worker alone.
`einvoice.enabled` keeps its original job: create the request at close.

Upgrade note: the seeder is additive, so a database with `einvoice.enabled=true` keeps creating
requests but stops auto-publishing until the new flag is set to true as well.

## pos-settings exposes autoPrintOnClose (2026-08-10)

The POS shows a standalone "In hóa đơn" button that enqueues the final bill without closing. When
`print.auto_print_on_close` is on — the seeded default — `CloseTicket` already enqueues that same
job, so a cashier pressing both printed the bill twice with no way to tell from the UI.

`GET /api/cashier/pos-settings` now returns `AutoPrintOnClose` so the POS can hide the button.

It reads a missing config row as **off**, mirroring `CloseTicket.cs:238-240` (which compares
`FirstOrDefault() == "true"`). Reading it as on would hide the button for a ticket that nothing
ever prints.

## Stock movements now bump the KITCHEN scope (2026-08-10)

`CreateStockMovement` bumped only `MENU`. The kitchen page polls only `KITCHEN`, so an ERP stock
in/out never reached the KDS ingredient panel or the sold-out state on the lock board — which is
why the panel had fallen back to polling its full payload every 1.2s instead of watching a version.

Now bumps `KITCHEN` as well, matching the lock/unlock handlers.

## Kitchen menu returns set-menu composition (2026-08-10)

The KDS lock board needed to know which menu items belong to a combo. `GetKitchenMenu` did not say,
so the board asked `GET /api/items/{id}/set-menu` for **every** item in the area menu on first open —
N parallel requests, mostly 404 (single items have no set-menu spec), against an endpoint gated by
`MasterDataView`, a master-data permission kitchen accounts are not guaranteed to hold.

The relation is already in `SetMenuDetails`, and the lock path itself queries it
(`ItemAreaLockSupport.AddContainingSetMenuLocksAsync`). `MenuItem` now carries `ComponentItemIds`
(empty for single items), so the board builds the combo ↔ component map from the menu payload it
already has and makes no extra calls.

## KDS receives the set-menu parent status instead of deriving it (2026-08-10)

`GetKitchenOrders` sent set components as flat rows carrying only the parent's *name*
(`ParentSetName`), never its status — the set container itself is filtered out of the query
because `OrderItem.KitchenStationId` is NULL for SET_MENU containers. The KDS therefore
re-derived the set's status in the browser, and its rule disagreed with the backend's:

- backend `SetComponentRollup` counts `READY` as progress → `PENDING + READY` = `PROCESSING`
- frontend `deriveSetStatus` checked `some PENDING -> PENDING` before asking whether any
  component had advanced → `PENDING + READY` = `PENDING`

So finishing a component made the badge move backwards from `PROCESSING` to `PENDING`, while
the row's own sub-text ("1 chờ · 1 sẵn sàng") and the database both said otherwise.

Even with matching rules the frontend could not get this right: both queries filter by the
caller's station, so a set spanning several stations is only ever partially visible to one KDS.

`KitchenItem` now carries `ParentStatus` (projected from `d.OrderItem.Status`, NULL for
standalone rows). The frontend renders it as-is and `deriveSetStatus` is gone.
`GetKitchenOrderHistory` is unchanged — its board shows counts, not a status badge.

## Nested commands crashed on a second transaction (2026-08-14)

Approving a lock suggestion returned **500**: `The connection is already in a transaction and
cannot participate in another transaction`.

`TransactionPipelineBehavior` opens a transaction for every `IBaseCommand`, unconditionally.
`ApproveLockSuggestion` is one, and inside its handler it dispatches `LockItemArea.Command` per
approved dish (`ApproveLockSuggestion.cs:53`) — deliberately, so the lock always goes through the
same domain command kitchen staff use manually, never a direct table write. That inner command
reaches the behavior too and tries to begin a second transaction on the same connection.

- The behavior now **joins an existing transaction** instead of opening its own: the outer command
  owns the unit of work and its commit/rollback covers both. Same ownership rule the SQL side
  expresses with `@@TRANCOUNT`.
- Only one call site dispatches a nested command today, so every other command still finds
  `CurrentTransaction == null` and behaves exactly as before.

**Latent since the handler was written** — the feature had no UI, so nobody had ever pressed
approve. Verified end to end after the fix: 200 with four `LOCKED` lines, suggestion moved to
`APPROVED`, and four `item_area_locks` rows carrying the AI note. 680/680 tests pass.

---

## Lock-suggestion reasons are written for cooks, not engineers (2026-08-14)

The per-item `reason` shown on the KDS was leaking internal vocabulary — "Món khai vị dùng bò,
**valueDensity** cao và không thuộc **set/combo** nên khoá". The prompt only said `"reason": "1-2 câu
tiếng Việt"`, so the model reused the terms the surrounding prompt taught it.

- **Rule 5 added to the system prompt**: the per-item reason is shown to a cook on the kitchen
  screen, so it must name dishes and ingredients rather than ids, must never use valueDensity /
  itemId / materialId / knapsack / projectedGain / usableQty / shortfall / keep=, and must state the
  trade-off in restaurant language. The aggregate `reasoning` is explicitly exempt — it stays
  evidence-heavy because it backs the audit trail, not the screen.
- After: *"Tạm dừng Nộm bò khô đu đủ để tiết kiệm thịt bò cho các món chính như Bún bò Huế, vừa đỡ
  tốn bò mà không ảnh hưởng nhiều đến doanh thu chung."* Zero rows match the banned-term regex.

**Also fixed a latent timeout.** `OverallTimeout` was 30s for the whole tool loop, and a real run
took 24.8s across three round trips — so the slightly longer prompt tipped it into
`TaskCanceledException`. The failure is quiet: the pipeline falls back to the bare OR plan and still
publishes a suggestion, just with `LlmVerdict = null` and no item reasons. Raised to 90s; nothing
waits on the Quartz path, and only the manual run-now endpoint has a caller. The regenerated run
came back in 20.7s with verdict MODIFY.

---

## BOM material picker was offering sellable goods (2026-08-14)

The ingredient dropdown on the recipe screen listed every stockable item without a recipe. That is
not what makes something an ingredient — a canned drink is stockable and recipe-free, and it is sold,
not cooked with. Measured on the demo database, **28 of the 31 items on offer were HANG_BAN** (7Up
lon, Bia Heineken lon, Ba chỉ heo nướng…); only 3 were real materials.

- **`GetBomMaterials` now also requires the item's MAIN category to descend from the
  `NGUYEN_VAT_LIEU` root**, the same signal `CreateItem` already uses to decide an item is not
  sellable. The lookup returns 3 rows instead of 31.
- **`CreateBomLine` enforces the same rule** (`BomLine.MaterialNotRawMaterial`). Filtering the
  dropdown only shapes what the UI offers; the endpoint takes any item id, and posting item 213
  ("7Up lon") used to succeed — it now returns 400.
- No data cleanup needed: **0 of 59** stored BOM lines had used a non-material item.

`CategoryCodes.NguyenVatLieu` already existed and its doc comment already said "Raw materials
consumed by recipes. Never ordered or cooked directly" — nothing referenced it outside the seeder.

---

## Item.BaseUomId is now immutable (2026-08-09)

`UpdateItem` accepted a new `BaseUomId` and assigned it, validating only that the UoM existed and was
active. Nothing else reacted — and four kinds of stored data are denominated in that unit without
recording which unit they were written under:

- `ItemUomConversion.FactorToBase` — every factor silently becomes wrong (kg→g turns `bao → 25` from
  25 000 g into 25 g).
- `ItemStock.CurrentQty` — 10 kg becomes "10 g", no rescale.
- `StockMovement.QtyInBase` / `BalanceAfter` — append-only ledger, old rows in kg and new rows in g
  feeding one running balance. **Unrecoverable**: immutable history with no unit column.
- `BomLine.UomId` — validated only at BOM-create time (`CreateBomLine.cs:95`). Afterwards
  `StockMovementService.cs:81-82` falls back to `?? bl.Quantity` ("treat as base if no conversion"), so a
  recipe reading "200 g beef" would deduct **200 kg**. No exception, no log.

- **`UpdateItem` rejects any differing `BaseUomId`** with `Item.BaseUomImmutable`, checked immediately
  after loading the entity, before any other validation or write. A different base unit means a new Item.
  The assignment and the AuditLog diff branch for `baseUom` are gone — both were unreachable.
- **`CreateUomConversion` rejects `UomId == item.BaseUomId`** with `ItemUomConversion.SameAsBaseUom`.
  `UomConverter.FactorAsync` short-circuits on `uomId == baseUomId` before reading the table, so such a
  row could never take effect while still showing in the conversion list as if it did. The ERP tab already
  filtered it out (`ItemUomConversionTab.tsx:67`); this closes the direct-API path.
- **Fixed unrelated 500 found while testing:** `CreateItem.cs:209` and `UpdateItem.cs:225` returned
  `entity.PrepMinutes!.Value` although `Response.PrepMinutes` is `int?`. Every non-sellable item — i.e.
  every raw material, exactly the ones carrying UoM conversions — threw `InvalidOperationException` on
  create and on update. Now passed through as null.
- Tests: `tests/Rpom.Application.Tests/Items/UpdateItemBaseUomTests.cs` (3).

---

## Close, auto-print and reprint split into three mechanisms (2026-08-07)

Closing a ticket, printing its final bill, and reprinting a bill that is already closed used to be entangled
behind one misnamed config and one endpoint that could never reprint. Full design:
`docs/superpowers/specs/2026-08-07-final-bill-print-flow-design.md`.

- **`print.auto_close_after_payment` retired, replaced by `print.auto_print_on_close`.** The old name read as
  "auto-close the ticket once paid," but it never closed anything — its only consumer was, and remains,
  **inside** `CloseTicket` (`CloseTicket.cs:238`), gating whether the `KET_THUC` job gets enqueued after the
  ticket is already closing. Renamed to say what it does. Still seeded `true`
  (`ConfigValueSeeder.cs:68-69`). On an existing database the old row survives as an unread orphan — the
  seeder is additive, never destructive. A deployment that had deliberately set the old flag `false` will
  find auto-print back on and must set `print.auto_print_on_close` to `false` to restore that.
- **New config `pos.auto_close_on_full_payment`** (`ConfigCodes.cs:57`, seeded `false`,
  `ConfigValueSeeder.cs:70-71`) — the flag that actually answers "should the ticket close itself when fully
  paid." Read by the **FE**, not the backend: no payment handler closes a ticket. Seeded off because closing
  is irreversible and there is no reopen handler.
- **`POST /api/print/jobs` is now a pure enqueue.** Deleted the close-then-print branch in
  `EnqueuePrintJobEndpoint.cs` that used to call `CloseTicket` before enqueueing `KET_THUC`. That branch had
  no real caller and made reprint structurally impossible: `CloseTicket.cs:53` rejects any ticket that is not
  `OPEN`, and a reprint target is by definition already `CLOSED`.
- **New `GET /api/cashier/pos-settings`** (`GetPosSettings.cs`, `print:config_manage`) returns
  `{ "autoCloseOnFullPayment": false }`. Exists because `GET /api/configs` needs `config:view`
  (Manager/Owner) and returns all 69 rows, including `azure_openai.api_key`, `einvoice.password` and
  `email.smtp_password` — a cashier reading one boolean should not see every secret in the table.
- **Test**: `Enqueues_KetThuc_for_an_already_closed_ticket` added to `EnqueuePrintJobTests` — a `KET_THUC` job
  against a `CLOSED` ticket now succeeds; this would have failed before the endpoint change.
- **Verified live**: `GET /api/cashier/pos-settings` → `{"isSuccess":true,"data":{"autoCloseOnFullPayment":false}}`;
  both new config rows present with documented defaults; `POST /api/print/jobs` with `KET_THUC` against
  ticket 10029 (status `CLOSED`) → `{"printJobId":3,"printerName":"EPSON_QUAY1"}`, alongside the existing
  auto-print job for the same ticket.
- **FE (Operations, `aa2093c`)**: `printService.ts` gained `getPosSettings()`. The "In kết thúc" button on the
  payment screen was previously dead — present in `PaymentActionBar`'s action list but with `onClick` falling
  through to `undefined` — now wired to a new `onPrintFinal` prop, gated on `print:trigger`, relabelled from
  "In & kết thúc". `TicketDetailPanel` (ticket history) gained an "In lại" reprint button using the same
  enqueue call. Both payment screens auto-close on full payment when the flag is on
  (`CashPaymentScreen.tsx:538`, `QrPaymentScreen.tsx:276` inside `showQrSuccess`).

---

## Print rework: KIEM_MON, invoice-snapshot receipt, templates off the DB (2026-08-06)

- **`PrintType.KiemMon = "KIEM_MON"`** — a fourth print type, the item-check slip (phiếu kiểm món): items and
  quantities, every money field zeroed, no payments. Previously FE-only (`FoodCheckPrintModal.tsx`) with no
  backend counterpart. `EnqueuePrintJob` now accepts it alongside `TAM_TINH`/`KET_THUC`; `GetPrintData` serves
  it from `TicketItemSum`. `ck_print_job_type` / `ck_print_config_type` widened
  (`20260806151719_AddKiemMonPrintType`).
- **`KET_THUC` now renders from the immutable close-time snapshot** — `TicketInvoice` + `TicketInvoiceLine` —
  instead of live `TicketItemSum`/`Ticket` rows, so a reprint always matches what reports show. `TAM_TINH` and
  the new `KIEM_MON` still read live rows since the ticket is still open. `GetPrintData`'s old single
  `HandleFinalBillAsync` split into `HandleProvisionalBillAsync` (live) and `HandleFinalBillAsync` (snapshot);
  payments still come from live `TicketPaymentDetails`. All `GetPrintData` reads are now `.AsNoTracking()`.
- **New `GET /api/kitchen/printers`** (`GetKitchenStationPrinters`, `print:config_manage`) mirrors
  `GetCounterPrinters` for the KDS printer picker, kept as its own use case per the CQRS rule rather than
  generalizing `GetCounterPrinters`. Granted `print:config_manage` to the `KitchenStaff` demo role
  (`DemoStaffSeeder.cs:286`).
- **Deleted the whole DB-side template subsystem**: `PrintTemplate` entity/config/DbSet/errors, the
  `UploadPrintTemplate`/`ListPrintTemplates`/`DeletePrintTemplate`/`GetUpdatedTemplates` use cases, their four
  endpoints, the `print:template_manage` permission, and the `print_templates` table
  (`20260806153513_DropPrintTemplates`). The four `.repx` files now ship on disk with the Windows Print
  Service instead of syncing through the ERP — see design spec §2.8 for the rationale.
- Seeded a `print-service` `StaffAccount` holding exactly one permission, `print:service_access`
  (`AccessSeeder.cs`), so the Print Service has a real account to authenticate as.
- Full rationale for every decision above, plus the accepted trade-offs (duplicate prints on a failed status
  report, no job-state visibility for cashiers, self-declared scope, DevExpress trial watermark): see
  `docs/superpowers/specs/2026-08-06-print-decisions-design.md`.

---

## AI Operations Assistant — sub-project 1.2: revenue tools + rich visualizations + floating dock (2026-08-03)

- Three new data tools alongside `getSalesByPeriod`: `getTopSellers` (item ranking by revenue/quantity), `compareSalesPeriods` (two-period revenue comparison with `changePct`), `analyzeItemPerformance` (per-item quantity/revenue/discount breakdown) — each wraps an existing report query and caches its result for `presentReport` to reference, same grounding mechanism as 1.1.
- `presentReport` schema grows from chart-only to `chart`/`table`/`kpi`, with `bar`/`pie`/`area` chart types alongside `line`, plus `columns`/`metrics`/`inlineData` — the system prompt now routes each question shape to the right tool and the right visualization kind.
- FE `VisualizationRenderer` now actually renders all five kinds (bar/pie/area charts, tables, KPI metric cards), not just line charts; `AiChatPanel` gained empty-state suggested questions.
- New `AiAssistantDock` — a floating button + slide-out chat panel mounted globally on the desktop shell — replaces the 1.1 desktop window as the assistant's entry point (the window still exists in the registry but no longer appears on the desktop).
- SSE streaming is now permanently out of scope (product doesn't need it), superseding 1.1's "deferred, maybe later" framing. Still deferred: stock/schedule/staff tool clusters, RAG, proactive triggers, the eval harness, and source citation in the FE.

---

## AI Operations Assistant — vertical spine 1.1: sales tool + generative visualization (2026-08-03)

- New `POST /api/ai/chat` (`ai:ask`) drives a bounded Azure OpenAI tool-calling loop (`AgentService`, max 6 rounds) with one data tool (`getSalesByPeriod`) and a presentation-only tool (`presentReport`) — the model asks the UI to render a chart, it never re-emits the numbers.
- Generative visualization ("Cách 1"): `presentReport` args reference prior tool data by `dataRef` (e.g. `r1.daily`); the backend resolves it against a per-turn tool-result cache and injects the real rows before returning, so the chart can never show a hallucinated figure.
- `AzureChatCompletionClient` generalizes the REST shape already proven by `LockSuggestionAdvisor` into a reusable client (same `api-version`, same config codes) — no new Azure infra, and confirms Azure OpenAI (not Anthropic) as the assistant's provider going forward.
- FE: a minimal `WinAiAssistant` desktop window with a chat panel and a line-chart renderer (Syncfusion, reusing existing report charts) — non-streaming, single chart type, no sidebar yet.
- Deferred to later sub-projects: remaining tool clusters (stock/schedule/staff), RAG, proactive triggers, SSE streaming, more chart kinds, and per-tool RBAC gating.

---

## AI lock suggestion — OR pipeline shipped, LLM advisor stubbed (2026-08-01)

- New OR→LLM pipeline (`RunLockSuggestionPipeline`, Quartz every 60s + `POST /api/erp/ai-lock-suggestions/run-now`): forecasts per-dish demand from `TicketItemSums`, detects ingredient scarcity, runs a fractional-knapsack allocation, and gates on enabled/dedup-supersede/min-gain before ever waking an LLM.
- KDS review flow (`GET .../lock-suggestions/pending`, `POST .../approve`, `POST .../reject`) locks approved lines through the existing `LockItemArea` command — never a direct table write; an already ingredient-locked dish counts as success, not failure.
- `ILockSuggestionAdvisor` is registered as `NullLockSuggestionAdvisor` (returns null = "chưa qua AI") — no LLM provider is wired up yet, so every suggestion ships as pure-OR with `LlmVerdict = null`.
- Data model: `LockSuggestion` / `LockSuggestionIngredient` / `LockSuggestionItem` + reused `AiRestaurantContext`/`AiConversation` trace tables — no separate benchmark table; `InOrRecommendation`/`InLlmRecommendation` per line are the benchmark.
- The six `ai_lock_suggestion.*` config codes are defined but not yet seeded, so the feature is disabled out of the box until those rows are added.
- 46 new tests across engine units (22), pipeline gates (11), approve/reject (6), and context/trace (7).

---

## Assignable-roles endpoint (2026-07-31)

- `GET /api/access/roles/assignable` (`staff_account:manage`) returns active roles **without** `MANAGER` and `ADMIN_VENDOR`, for role pickers on staff-account screens. Custom roles are included, so a new role becomes assignable with no code change.
- Deliberately a separate endpoint, not a filter on `ListRoles`: the account window's role tree needs the complete list, or existing Manager accounts would have nowhere to show.
- Covered by `ListAssignableRolesTests` (6 cases, including inactive-role exclusion and an exact-set assertion).

---

## MInvoice config consolidated into one un-committed script (2026-07-31)

- All `einvoice.*` values now come from a single gitignored `scripts/einvoice.local.sh`, replacing the scattered `einvoice-config.local.sql`, `einvoice-credentials.local.md`, `scripts/seed-einvoice-dev.sh` and `scripts/einvoice.env.example`.
- `ConfigValueSeeder` no longer seeds tenant values for `minvoice_base_url` and `ma_dvcs`; both shipped **wrong** for the tenant actually in use. Committed code must not guess a tenant — a wrong default silently overwrites a correct config on the next reseed instead of failing loudly. Both are seeded empty now, like the credentials.
- The script UPSERTs, supports `--show` (read-only) and `--test`, and prints state without echoing the password or API key.

---

## Seed data: bucket fix, prep-time rule, and rule tests (2026-07-31)

- **Fresh demo seeding no longer crashes.** `DemoOperationsSeeder` picked ticket lines at random without dedup, so one dish could land on a ticket twice and produce two `TicketItemSum` rows in the same bucket — violating `ux_ticket_item_sum_bucket` and aborting startup. With `new Random(42)` the failure was fully reproducible: every fresh `Seed:Demo=true` database died mid-seed. Each ticket now takes distinct items and expresses repetition through quantity, the way `TicketRecomputeService` does.
- **`PrepMinutes` now matches the business meaning.** It is required (1..600) for sellable items, which reach the KDS and drive late detection, and must be null for raw materials, which never do. `CreateItem`/`UpdateItem` take it as nullable, range-check a supplied value, and enforce presence in the handler based on whether the item's main category descends from `HANG_BAN`. Adds `CategoryCodes`, `ItemCategoryRules`, `ItemErrors.PrepMinutesRequired`.
- **Seed rules are now tested.** `EssentialSeedRulesTests` (12) and `DemoSeedRulesTests` (34) encode every rule group from the seed separation plan, sharing one Postgres container per class via `IClassFixture`. Seeders bypass FluentValidation, so these are the only thing enforcing the rules.

---

## 0g. Seed data separation — Essential vs Demo (2026-07-29)

- **Goal:** Split 6 seeders into Essential (always runs) and Demo (gated by `Seed:Demo=true`).
- **Deleted:** `LookupSeeder.cs`, `CashierDemoSeeder.cs`, `ReportDemoSeeder.cs` — content migrated to new seeders.
- **New files:**
  - `Seeding/SeedOptions.cs` — `{ bool Demo }` bound from `Seed` config section.
  - `Seeding/Essential/AccessSeeder.cs` — moved (namespace change).
  - `Seeding/Essential/SystemLookupSeeder.cs` — PaymentMethods, Denominations, DocumentTypes.
  - `Seeding/Essential/ConfigValueSeeder.cs` — moved.
  - `Seeding/Essential/RoundingConfigSeeder.cs` — moved.
  - `Seeding/Demo/DemoDataSeeder.cs` — orchestrator, calls Demo seeders in dependency order.
  - `Seeding/Demo/DemoRestaurantSeeder.cs` — Counters, Areas, Tables, KitchenStations, Shifts, Uoms, CancellationReasons.
  - `Seeding/Demo/DemoMenuSeeder.cs` — Categories, Items, ItemCategories, UoMConversions, Choice*, SetMenu*, AreaMenuCategories.
  - `Seeding/Demo/DemoPricingSeeder.cs` — PriceTables, Variants, Entries, DiscountPolicies.
  - `Seeding/Demo/DemoStaffSeeder.cs` — StaffAccounts + permissions + page access.
  - `Seeding/Demo/DemoOperationsSeeder.cs` — 7 days of tickets/invoices/drawers/audit.
- **Pre-existing violations fixed:**
  - V1: All 299 items now have realistic `PrepMinutes` (drinks 1-3, mains 10-25, etc.).
  - V2: Every item has exactly one `IsMain=true` category.
  - V3: Shifts trimmed to 3 non-overlapping (MORN/AFTER/NIGHT); CA_SANG/CA_CHIEU dropped.
- **Config:** `Seed__Demo=true` in `compose.yaml` for local dev. `appsettings.json` defaults to `false`.
- **Ownership rule:** every table seeded by exactly one seeder. No two seeders write the same table.
- **Tests:** 504/504 pass (0 failures).

---

## 0f. Report demo seed fixes (2026-07-28)

- **File**: `src/Rpom.Infrastructure/Database/Seeding/ReportDemoSeeder.cs`
- **Malformed category Path** — categories were written as `"1"`, `"2"`… instead of the `"<parentPath><id>;"` convention, and had no parent. Because `GetMenu` resolves an area's menu by Path prefix, `"1;3;".StartsWith("1")` matched, so any area mapped to them resolved to the ENTIRE catalog. They are now proper children of the `HANG_BAN` root with well-formed paths.
- **Areas had no menu** — this seeder never wrote `AreaMenuCategory`, so its 4 areas returned 0 items and those tables could not be ordered from (CashierDemoSeeder maps only its own areas; it runs first, before these exist). Areas now map to the sellable root explicitly, so the subtree resolves by design rather than by accidental prefix match.
- **Misleading comment** — the placeholder password hash was annotated `// "123"`, implying these accounts could log in; they cannot. Comment now states they are report-data fixtures and points to CashierDemoSeeder for real demo logins.
- Verified by dropping and reseeding: all 6 areas resolve 288 items, report data intact (74 tickets/invoices), 104 related tests pass.

---

## 0e. Managers lookup for accountability picker (2026-07-28)

- **Files**: `src/Rpom.Application/Lookups/GetManagers/GetManagers.cs`, `src/Rpom.Api/Endpoints/System/Lookups/GetManagersEndpoint.cs`
- `GET /api/lookups/managers` (any authenticated) → active + unlocked Owner/Manager accounts as `{ id, fullName, roleCode }`. Deliberately minimal — no username/contact, since every logged-in cashier can read it.
- Purpose: let the cashier NAME the manager accountable for a sensitive action (`CancelTicket.managerStaffId`). It is **not** an authorization check; `ListStaffAccounts` stays behind `staff_account:manage`.
- Same predicate as `CancelTicket`'s manager validation, so every option offered is one the handler accepts.

---

## 0d. Custom-role CRUD (2026-07-20)

- **Files**: `src/Rpom.Application/Access/{CreateRole,UpdateRole,DeleteRole}/`, endpoints under `src/Rpom.Api/Endpoints/System/Access/`, `src/Rpom.Domain/Access/RoleErrors.cs`; `ListRoles` response gains `Description`.
- FR-OWN-10: only `ListRoles` existed; add `POST/PUT/DELETE /api/access/roles` (`staff_account:manage`).
  - Create: non-system only, `Code` unique + UPPER_SNAKE. Update: rename/re-describe, `Code` immutable. Delete: blocked for system roles or roles still referenced by an account.
  - **System roles are fully immutable** — update/delete return `Role.SystemRoleImmutable` (409).
- **Tests**: `tests/Rpom.Application.Tests/Access/RoleManagementTests.cs` — 10 cases (create/uppercase, duplicate code, validator, rename, system-role reject on update + delete, delete unreferenced, delete-in-use).

---

## 0c. Service charge per area — expose read + update (2026-07-19)

- **Files**: `src/Rpom.Application/Areas/GetAreaServiceCharges/GetAreaServiceCharges.cs`, `src/Rpom.Application/Areas/UpdateAreaServiceCharge/UpdateAreaServiceCharge.cs`, endpoints under `src/Rpom.Api/Endpoints/Erp/Areas/`, `AccessSeeder.cs` (enable page `nexterp.service_charge`).
- FR-OWN-02: `Area.ServiceChargePercent` / `ServiceChargeVatPercent` were seeder-only; now editable via a dedicated slice (kept separate from Area CRUD).
  - `GET /api/areas/service-charges` (`MasterDataView`) → flat rows `{ areaId, areaName, counterId, counterName, displayOrder, isActive, serviceChargePercent, serviceChargeVatPercent }`, ordered by counter then displayOrder.
  - `PUT /api/areas/{id}/service-charge` (`MasterDataManage`) → body `{ serviceChargePercent, serviceChargeVatPercent }`, each validated `0..100`. Writes `AuditLog` (`UPDATE_SERVICE_CHARGE`), bumps `FLOOR_PLAN`. No new table (columns already existed).
- **Tests**: `tests/Rpom.Application.Tests/Areas/AreaServiceChargeTests.cs` — 8 cases (list ordered w/ counter name; update persists + audits; unknown area → `Area.NotFound`; validator range/boundary).

---

## 0b. Cancel order item records a reason (2026-07-18)

- **Files**: `src/Rpom.Application/Cashier/CancelOrderItem/CancelOrderItem.cs`, `src/Rpom.Api/Endpoints/Cashier/Tickets/CancelOrderItemEndpoint.cs`, `src/Rpom.Domain/Sales/OrderItemErrors.cs`
- FR-OS-07: `CancelOrderItem.Command` now takes a required `CancellationReasonId` (one reason per batch). Handler validates it exists + `IsActive` (`OrderItem.InvalidCancellationReason`, 400) and stamps `CancellationReasonId` + `CancelledByStaffId` + `CancelledAt` on every cancelled row **and** on partial-cancel shadow rows (columns already existed — no migration).
- **Tests**: `PricingIntegrationTests` — 3 new (full-cancel records reason/actor/time, partial-cancel shadow carries reason, inactive reason → fail with no mutation); 5 existing cancel call-sites updated to pass a reason.

---

## 0. Stock adjustment requires a reason (2026-07-18)

- **File**: `src/Rpom.Application/Inventory/CreateStockMovement/CreateStockMovement.cs:51-54`
- FR-OWN-15: `Reason` is now **mandatory** for `ADJUST_IN` / `ADJUST_OUT` (conditional `.NotEmpty().When(...)`); still optional for `STOCK_IN`. Whitespace-only reason is rejected.
- **Test**: `tests/Rpom.Application.Tests/Inventory/CreateStockMovementValidatorTests.cs` — 6 cases (StockIn no-reason passes; Adjust no-reason / whitespace fails; Adjust with reason passes).

---

## 1. Print Backend (2026-07-01)

### 1.1 New Tables
- `print_jobs` — job queue consumed by the Print Service (polling + status update).
- `print_configs` — printer/auto-print configuration per counter/station.
- `print_templates` — .repx template catalog managed via ERP.

### 1.2 New Endpoints
Corrected 2026-08-06 — the list below is verified against `src/Rpom.Api/Endpoints/`. The routes
originally recorded here (`POST /api/print/jobs/poll`, `POST /api/print/printers/sync`,
`GET/POST/PUT/DELETE /api/erp/print-templates`) never existed; this was drift from an earlier draft
of the design.

| Area | Route | Permission |
|---|---|---|
| Print Service (internal) | `GET /api/print/jobs` | `print:service_access` |
| Print Service (internal) | `POST /api/print/jobs/{id}/status` | `print:service_access` |
| Print Service (internal) | `POST /api/print/printers/register` | `print:service_access` |
| Print Service (internal) | `GET /api/print/data` | `print:service_access` |
| Cashier | `POST /api/print/jobs` | `print:trigger` |
| Cashier | `PUT /api/cashier/print-config` | `print:config_manage` |
| Cashier | `GET /api/cashier/printers` | `print:config_manage` |
| Kitchen | `GET /api/kitchen/printers` | `print:config_manage` |

### 1.3 Triggers
- **SendOrder** → enqueue BEP (kitchen) print job for each kitchen station that has items in the order.
- **CloseTicket** (`POST /api/cashier/tickets/{id}/close`) → enqueues the KET_THUC (final bill) print job,
  gated on the `print.auto_print_on_close` config (renamed 2026-08-07 from `print.auto_close_after_payment`
  — the old name implied it closed the ticket; it only ever gated the print, see the 2026-08-07 entry above).
  Seeded **`true`** (`ConfigValueSeeder.cs:68-69`): closing a ticket prints its receipt, which is what the
  FE's "Kết thúc" button relies on. Set it to `false` to make the cashier trigger `KET_THUC` explicitly
  instead — since 2026-08-07 that trigger (`POST /api/print/jobs`) is a pure enqueue and also works as a
  reprint against an already-`CLOSED` ticket.

### 1.4 New Permissions
| Code | Group | Assigned To |
|---|---|---|
| `print:trigger` | Cashier | Cashier role |
| `print:config_manage` | Cashier | Cashier role |
| `print:service_access` | Access | Owner role (internal service account only) |

Seeded in `AccessSeeder` + granted to demo Cashier accounts in `CashierDemoSeeder`.

---

## 2. Infrastructure

### 2.1 Transaction Pipeline (ACID)
- **File**: `src/Rpom.Application/Abstraction/Behaviors/TransactionPipelineBehavior.cs`
- Mọi `IBaseCommand` handler được auto-wrap trong DB transaction qua `CreateExecutionStrategy` (tương thích Npgsql EnableRetryOnFailure).
- Handler gọi `SaveChangesAsync` nhiều lần → tất cả atomic (all-or-nothing).

### 2.2 ConcurrencyVersionInterceptor
- **File**: `src/Rpom.Infrastructure/Database/ConcurrencyVersionInterceptor.cs`
- `SaveChangesInterceptor`: auto-increment `Version` trên mọi Modified entity.
- `ExceptionHandlingPipelineBehavior` catch `DbUpdateConcurrencyException` → 409.

### 2.3 GetMenu — Ancestor Categories
- **File**: `src/Rpom.Application/Cashier/GetMenu/GetMenu.cs:137-147`
- Sau khi filter visible categories, extract ancestor IDs từ `Path` của mỗi category.
- Include các ancestor còn thiếu vào response để FE build được drill-down tree.
- VD: "Bia" (DOUONG_BIA) path="1;3;4;" → ancestors [1,3] → thêm "Hàng bán" + "Đồ uống".

---

## 2. Cash Drawer

### 2.1 ShiftId trên CashDrawerSession
- **Entity**: `src/Rpom.Domain/Sales/CashDrawer/CashDrawerSession.cs`
- **FK**: `ShiftId → Shifts.Id` (Restrict)
- **Migration**: `20260607232923_AddShiftIdToCashDrawerSession`
- Mở ca (`OpenCashDrawer`) yêu cầu `ShiftId`, validate shift tồn tại + active.
- `GetCurrentCashDrawer` response trả `shiftId` + `shiftName`.

### 2.2 OpenTicket — ShiftId từ Drawer
- **File**: `src/Rpom.Application/Cashier/OpenTicket/OpenTicket.cs`
- Bỏ `ShiftId` khỏi request. Server tự suy từ OPEN cash drawer.
- `CashDrawerSessionId` và `ShiftId` được set từ drawer đang mở.

---

## 3. Order Item Lifecycle (4 APIs mới)

Tất cả handler trong `src/Rpom.Application/Cashier/{Action}OrderItem/`, endpoint trong `src/Rpom.Api/Endpoints/Cashier/Tickets/`.

| API | Route | Transition | Permission |
|---|---|---|---|
| **StartCook** | `POST .../order-items/start-cook` | PENDING → PROCESSING | `order_item:start_cooking` |
| **MarkReady** | `POST .../order-items/mark-ready` | PROCESSING → READY | `order_item:mark_ready` |
| **MarkDone** | `POST .../order-items/mark-done` | READY → DONE | `order_item:mark_done` |
| **Cancel** | `POST .../order-items/cancel` | PENDING → CANCELLED | `order_item:cancel_pending` |

### Business rules:
- **StartCook**: chỉ từ PENDING. Nếu Order đang SENT → bump lên PROCESSING.
- **MarkReady**: chỉ từ PROCESSING. No side effects.
- **MarkDone**: chỉ từ READY. Nếu TẤT CẢ OrderItem trên ticket đã terminal (DONE/CANCELLED) → đóng Order → DONE.
- **Cancel**: chỉ từ PENDING (đã nấu → refund, không cancel). Nếu tất cả terminal → đóng Order → DONE. Gọi `TicketRecomputeService` để cập nhật totals.
- Tất cả request body: `{ orderItemIds: number[] }` — batch support.
- Tất cả require table lock + ticket OPEN.

---

## 4. Set Menu Validator

### 4.1 SetMenuValidator — fixed duplicate qty bypass
- **File**: `src/Rpom.Application/Cashier/AddCartItem/SetMenuValidator.cs:69-82`
- Aggregate qty by modifier trước khi check `MinPerModifier ≤ qty ≤ MaxPerModifier`.
- Trước đây: gửi 2 dòng cùng modifier (mỗi dòng qty=1) → từng dòng pass, tổng qty=2 > MaxPerModifier=1 → bypass.
- Nay: `qtyByMod[itemId]` aggregate → check tổng.

### 4.2 SetModifiers — cross-validation
- **File**: `src/Rpom.Application/ChoiceCategories/SetModifiers/SetModifiers.cs:78-100`
- `MinPerModifier ≤ MaxPerModifier` (mỗi modifier)
- `MaxPerModifier ≤ MaxChoice` (của ChoiceCategory)
- `Σ MinPerModifier ≤ MaxChoice` (tổng min không vượt max của CC)
- Lỗi trong `ChoiceCategoryErrors.cs`.

---

## 5. GetTicketDetails — OrderingItem.vatPercent
- **File**: `src/Rpom.Application/Cashier/GetTicketDetails/GetTicketDetails.cs`
- `OrderingItem` record: thêm `VatPercent`.
- Cart item projection: thêm `c.VatPercent`.
- FE hiển thị % VAT trên mỗi dòng cart.

---

## 6. ListItems — isSetMenu flag
- **File**: `src/Rpom.Application/Items/ListItems/ListItems.cs`
- `Item` record thêm `bool IsSetMenu`.
- Projection: `IsSetMenu = x.SetMenu != null`.
- ERP filter "Đã là Set Menu" dùng flag này.

---

## 7. Permissions
- **File**: `src/Rpom.Application/Access/Permissions.cs`
- Thêm: `OrderItemMarkDone = "order_item:mark_done"` (POS group)
- Seed trong `AccessSeeder` + grant cho Cashier role trong `CashierDemoSeeder`.

---

## 8. Seed Data (CashierDemoSeeder + LookupSeeder)

### 8.1 Discount Policies (5 policies)
| Code | Type | Auto? | Condition | Apply |
|---|---|---|---|---|
| GIAM10 | TicketThreshold | Yes | Bill ≥200k/500k | 10%/15% PERCENT |
| GIAM100 | TicketThreshold | Yes | Bill ≥1M | 100k FIXED |
| GIAM_BIA | QuantityItem | No | 5 Heineken | 20% PERCENT |
| GIAM_PHO | QuantityItem | No | 3 Phở | 30k FIXED |
| GIAM_TUAN | TicketThreshold | No | Bill ≥500k Mon-Fri | 5% PERCENT |

### 8.2 VAT-included Items
- **Trà đá**: 5,000đ, VAT 10% included → basePrice ≈ 4,545đ
- **Cà phê đen**: 20,000đ, VAT 8% included → basePrice ≈ 18,519đ

### 8.3 Service Charge
- **Khu VIP**: `ServiceChargePercent = 5%`, `ServiceChargeVatPercent = 8%`

### 8.4 Set Menu
- **Combo Gà xối mỡ** (Cơm + Coca-Cola + Choice "Đổi nước")
- **Combo Phở bò tái** (Phở + Choice "Thêm món")

---

## 9. Tests

### 9.1 PricingIntegrationTests (7 tests)
- **File**: `tests/Rpom.Application.Tests/Cashier/PricingIntegrationTests.cs`
- `VatExcludedItem_HasCorrectPricing` — Phở 50k + 8% VAT = 108k
- `VatIncludedItem_HasCorrectPricing` — Trà đá 5k incl 10% = 5k
- `VatIncludedItem_MixedWithExcluded_SendOrder_TotalsMatch` — Phở + Trà đá = 113k
- `DiscountPercent_AutoApply_BillAboveThreshold` — 6 Phở ≥200k → 10% → 291.6k
- `DiscountFixed_AutoApply_BillAboveThreshold` — 20 Phở ≥1M → -100k → 972k
- `CancelOrderItem_RecomputesTicket` — Cancel 1/3 → 108k
- `PartialSend_KeptItemsInNewDraft` — Gửi partial → món còn lại ở draft mới

### 9.2 OrderingLoopTests (existing, updated)
- Cập nhật `OpenTicket.Command` bỏ ShiftId, drawer set `ShiftId`.

---

## 10. API Routes Summary

### Auth
| Method | Path | Auth |
|---|---|---|
| POST | `/api/auth/login` | AllowAnonymous |
| GET | `/api/auth/me` | Any authed |

### Lookups (pre-login)
| Method | Path | Auth |
|---|---|---|
| GET | `/api/lookups/counters` | AllowAnonymous |
| GET | `/api/lookups/kitchen-stations` | AllowAnonymous |
| GET | `/api/lookups/denominations` | Any authed |
| GET | `/api/lookups/shifts` | Any authed |

### Cash Drawer
| Method | Path | Auth |
|---|---|---|
| POST | `/api/cash-drawers` | `cash_drawer:open` |
| GET | `/api/cash-drawers/current?counterId=` | Any authed |

### Floor Plan & Tables
| Method | Path | Auth |
|---|---|---|
| GET | `/api/cashier/floor-plan?counterId=` | `cashier:floor_plan` |
| POST | `/api/cashier/tables/{id}/lock` | `ticket:open` |
| DELETE | `/api/cashier/tables/{id}/lock` | `ticket:open` |

### Tickets — CRUD
| Method | Path | Auth |
|---|---|---|
| POST | `/api/cashier/tickets` | `ticket:open` |
| GET | `/api/cashier/tickets/{id}` | `ticket:view_detail` |
| GET | `/api/cashier/tables/{id}/tickets` | `ticket:view_detail` |

### Cart — Order
| Method | Path | Auth |
|---|---|---|
| POST | `/api/cashier/tickets/{id}/cart-items` | `order:add_items` |
| PUT | `/api/cashier/tickets/{id}/cart-items/{cid}` | `order:add_items` |
| DELETE | `/api/cashier/tickets/{id}/cart-items/{cid}` | `order:add_items` |
| POST | `/api/cashier/tickets/{id}/send-order` | `order:send_kitchen` |

### Order Item Lifecycle
| Method | Path | Auth |
|---|---|---|
| POST | `/api/cashier/tickets/{id}/order-items/start-cook` | `order_item:start_cooking` |
| POST | `/api/cashier/tickets/{id}/order-items/mark-ready` | `order_item:mark_ready` |
| POST | `/api/cashier/tickets/{id}/order-items/mark-done` | `order_item:mark_done` |
| POST | `/api/cashier/tickets/{id}/order-items/cancel` | `order_item:cancel_pending` |

### Discount
| Method | Path | Auth |
|---|---|---|
| POST | `/api/cashier/tickets/{id}/apply-discount` | `ticket:apply_discount` |
| DELETE | `/api/cashier/tickets/{id}/discount` | `ticket:apply_discount` |

### Menu
| Method | Path | Auth |
|---|---|---|
| GET | `/api/cashier/menu?tableId=` | `cashier:view_menu` |

### Sync
| Method | Path | Auth |
|---|---|---|
| GET | `/api/sync/versions?scopes=` | Any authed |

---

## 11. Version Scopes

| Scope | Bumped by |
|---|---|
| `MENU` | Item, Category, Price thay đổi |
| `PRICING` | Discount apply/remove |
| `FLOOR_PLAN` | Ticket open/send/cancel/transfer/merge/split, Table lock/unlock, OrderItem lifecycle |
| `KITCHEN` | StartCook, MarkReady, MarkDone, CancelOrderItem |
| `ACCESS` | Staff/Permission changes |
| `CONFIG` | System config changes |

---

## 12. Transfer Table (E2)

- **Spec**: `~/CapstoneProject/docs/superpowers/specs/2026-06-13-transfer-table-design.md`
- **Use case**: `src/Rpom.Application/Cashier/TransferTable/TransferTable.cs`
- **Endpoint**: `POST /api/cashier/tickets/{ticketId:long}/transfer-table` body `{ targetTableId }`, perm `ticket:transfer`.
- Chuyển ticket OPEN sang bàn khác **cùng counter**; lock bàn nguồn; bàn đích → OCCUPIED, bàn nguồn giữ nguyên (defer free-bàn).
- **SENT OrderItem giữ nguyên giá** (snapshot, giống F2). Đổi Area → **clear sạch DRAFT cart** + service charge theo config.
- **Config mới** `transfer.use_target_area_service_charge` (BOOL, default `true`): true = re-snapshot SC từ Area đích + `TicketRecompute`; false = giữ SC của phiếu.
- **Errors mới**: `Ticket.TransferSameTable`, `Ticket.TransferCrossCounter`.
- **Tests**: `tests/Rpom.Application.Tests/Cashier/TransferTableTests.cs` (8 cases: same-area, cross-area SC true/false, not-open, same-table, cross-counter, no-lock, target-not-found).

---

## 13. Order rollup fix (Cancel/MarkDone)

- **Bug**: roll-up Order→DONE query item-status bằng projection **trước** `SaveChangesAsync` → item vừa đổi đọc ra state cũ → order kẹt SENT/PROCESSING. Thêm: check phạm vi cả ticket thay vì per-order.
- **Fix**: `src/Rpom.Application/Cashier/OrderRollup.cs` (helper per-order). `CancelOrderItem` + `MarkDoneOrderItem` SaveChanges trước rồi mới roll-up.
- **Tests**: +3 trong `PricingIntegrationTests.cs` (one-by-one cancel/markdone, multi-order batch).

---

## 14. Cancel Ticket (OPEN → CANCELLED)

- **Use case**: `src/Rpom.Application/Cashier/CancelTicket/CancelTicket.cs`
- **Endpoint**: `POST /api/cashier/tickets/{ticketId:long}/cancel` body `{ managerStaffId, cancellationReasonId, cancellationNote? }`, perm `ticket:cancel`.
- Huỷ nguyên phiếu OPEN khi **bill rỗng** (mọi OrderItem đã CANCELLED) và **không có payment** PENDING/SUCCESS. Manager (Owner/Manager, active) bắt buộc duyệt qua `managerStaffId`.
- Side effects: auto-drop DRAFT cart (order DRAFT → DELETED), set `CancelledAt`/`CancellationReasonId`/`CancellationNote`/`ManagerStaffId`, ghi AuditLog `CANCEL`, release table lock, bump `FLOOR_PLAN`. **Không** refund (đã chặn payment SUCCESS).
- **Errors mới**: `Ticket.HasActiveItems`, `Ticket.HasPendingPayment`, `Ticket.HasSuccessfulPayment`, `Ticket.InvalidCancellationReason`, `Ticket.InvalidManager`.
- **Permission**: grant `ticket:cancel` cho role **Cashier** (người giữ table lock gọi endpoint; manager duyệt trong body).
- **Tests**: +8 trong `PricingIntegrationTests.cs` (empty cancel + lock release + audit, active item blocked, after-all-cancelled OK, pending/success payment blocked, draft cart dropped, non-manager blocked, inactive reason blocked).

---

## 15. Discount Engine → Percent-Based (F2-style)

- **Spec**: `~/CapstoneProject/docs/superpowers/specs/2026-06-14-discount-percent-engine-design.md`
- Chuyển discount engine từ **frozen per-line amount** sang **percent-based**, re-derive mỗi recompute. Nguồn sự thật = `Ticket.DiscountPolicyId`.
- **`DiscountResolver`** (`src/Rpom.Application/Cashier/Pricing/DiscountResolver.cs`): pure, fixed→% (`fixedValue/currentSubtotal`), re-check điều kiện, cap ≤100.
- **`TicketRecomputeService`**: mỗi recompute re-derive % của policy đang gắn (attached-policy only, **không** re-select); tụt dưới ngưỡng → gỡ `DiscountPolicyId`; dòng net-âm → discount 0. **`PricingCalculator`** percent-only (bỏ `ForcedLineDiscountAmount`/`ForcedTicketDiscountAmount`).
- **`ApplyDiscountPolicy`** + **`SendOrder` auto-apply**: chỉ **chọn + gắn** policy; recompute lo toàn bộ math. Auto-apply vẫn ghi AuditLog `APPLY_DISCOUNT`.
- **Schema**: discount-percent cột nới `decimal(5,2)` → `decimal(9,6)` (migration `WidenDiscountPercentPrecision`). VAT%/SC% giữ `(5,2)`.
- **Behavior change**: refund/cancel làm subtotal tụt dưới ngưỡng → discount **tự gỡ** (trước đây giữ nguyên). FIXED discount giữ đúng số tiền khi bill đổi (vd order thêm → % co lại, tiền giảm vẫn ~100k).
- **Docs**: CLAUDE.md §12 (bỏ exact-amount guarantee) + §5 (precision discount %).
- **Tests**: +5 unit `DiscountResolverTests.cs`, +2 integration (re-derive giữ amount, gỡ khi dưới ngưỡng). Full suite 169 pass; assertion exact cũ (291,600 / 972,000) không đổi.

---

## 16. Refund Line (trả hàng)

- **Spec**: `~/CapstoneProject/docs/superpowers/specs/2026-06-14-discount-percent-engine-design.md` §10.
- Trả món đã/đang nấu = **dòng OrderItem qty ÂM** trỏ về dòng gốc qua `OriginalOrderItemId`. Cơ chế: `AddRefundLine` tạo CartItem DRAFT âm → **SendOrder** (sẵn có) materialize thành OrderItem âm. KHÔNG có endpoint `/refund` gửi riêng.
- **Use case**: `src/Rpom.Application/Cashier/AddRefundLine/AddRefundLine.cs`.
- **Endpoint**: `POST /api/cashier/tickets/{ticketId:long}/order-items/{orderItemId:long}/refund-line` body `{ quantity, cancellationReasonId, cancellationNote? }` (`quantity` dương, server lưu âm), perm `order_item:refund_line`.
- **Guards**: ticket OPEN + giữ lock; gốc thuộc ticket; gốc PROCESSING/READY/DONE (PENDING dùng Cancel) → `OrderItem.NotRefundable`; gốc là dòng dương non-refund → `OrderItem.CannotRefundRefund`; reason active → `Ticket.InvalidCancellationReason`; `quantity ≤ gốc − (đã refund committed + draft)` → `OrderItem.RefundQuantityExceeded`.
- **Snapshot** từ OrderItem gốc (ItemCode/Name, Uom*, UnitPrice, ChoicePrice, VAT%, SC%). Dòng refund qua SendOrder → status **PENDING** (chạy lifecycle bếp), ghi AuditLog `REFUND` (EntityId = OrderItem gốc) lúc gửi.
- **Schema**: thêm `OriginalOrderItemId`, `CancellationReasonId`, `CancellationNote` vào `CartItem` (migration `AddRefundFieldsToCartItem`).
- **AddCartItem**: note-free merge loại dòng refund (`OriginalOrderItemId == null`) để add món thường không gộp nhầm vào dòng âm.
- **Tiền/discount**: do percent-engine lo (dòng âm → tiền âm, net-negative cleanup). VD trả 1/3 phở → bill còn net 2 = 108,000.
- **Permission**: grant `order_item:refund_line` cho role **Cashier**.
- **Tests**: +6 integration (tạo dòng âm linked, PENDING-original/exceed/inactive-reason blocked, SendOrder materialize+audit+credit, không merge nhầm). Full suite 175 pass.

---

## 17. Merge Ticket (E3 — Gộp hoá đơn)

- **Use case**: `src/Rpom.Application/Cashier/MergeTicket/MergeTicket.cs`
- **Endpoint**: `POST /api/cashier/tickets/merge` body `{ sourceTicketId, destinationTicketId }`, perm `ticket:merge`.
- Chuyển toàn bộ Orders (SENT/PROCESSING/DONE) + Payments (non-Deleted) từ source → dest. Cả 2 OPEN, cùng Area, CashDrawer OPEN, không PENDING payment.
- Sau khi move: tạo bản copy CANCELLED của mọi Orders/Items/Payments trên source (audit trail). Source → CANCELLED với reason `MERGE`. Guest count source cộng vào dest. Nếu source table không còn OPEN ticket nào → table → Available. Giải phóng table lock source.
- Audit: `MERGE` trên source + `MERGE_RECEIVE` trên dest. Bump `FLOOR_PLAN`, `KITCHEN`, `PRICING`.
- **Errors**: `MergeSameTicket`, `MergeDifferentArea`.
- **Permission**: grant `ticket:merge` cho role **Cashier**, **Order Staff**.

---

## 18. Split Ticket (E4 — Tách hoá đơn)

- **Use case**: `src/Rpom.Application/Cashier/SplitTicket/SplitTicket.cs`
- **Endpoint**: `POST /api/cashier/tickets/split` body `{ sourceTicketId, destinationTicketId?, destinationTableId?, guestCount?, items: [{ orderItemId, quantity }] }`, perm `ticket:split`.
- Chuyển selected OrderItems từ source → dest. 2 mode dest: ticket có sẵn (OPEN, cùng Area, không PENDING payment, không bị staff khác giữ) hoặc mở ticket mới trên bàn (cùng Area, snapshot SC% từ Area).
- Full qty → re-parent dòng; partial → giảm source, tạo dòng copy ở dest (copy toàn bộ snapshot: giá, bếp status, modifier details). Món giữ nguyên trạng thái bếp.
- Tạo Order mới trên dest với notes `"Tách từ hoá đơn {code}"`. Source Orders: hết active item → DELETED; còn item → roll up.
- **Payment không di chuyển** — chỉ chuyển món. Source phải `PaidAmount = 0` và không PENDING payment.
- Recomputed cả 2 ticket. Audit `SPLIT` trên source. Bump `FLOOR_PLAN`, `KITCHEN`, `PRICING`.
- **Errors**: `SplitDestinationInvalid` (cần đúng 1 trong 2 mode), `SplitSameTicket`, `SplitDifferentArea`, `SplitItemInvalid` (món không thuộc ticket/đã huỷ/trùng id), `SplitQuantityExceeds`, `SplitNoItems`, `SplitSourcePaid`.
- **Permission**: grant `ticket:split` cho role **Cashier** (seed: `AccessSeeder`).

---

## 19. Split Ticket Preview (dry-run, không ghi DB)

- **Spec**: `~/CapstoneProject/docs/superpowers/specs/2026-06-20-split-ticket-cashier-spec.md`.
- **Mục đích**: FE màn tách (2-pane) chỉ quản số lượng, **không tính tiền ở client** (CLAUDE.md §12). Tổng tiền 2 phiếu "sau khi tách" lấy từ endpoint preview real-time khi cashier chỉnh số lượng.
- **Use case**: `src/Rpom.Application/Cashier/SplitTicketPreview/SplitTicketPreview.cs` (**Query**, không qua TransactionPipeline auto-commit).
- **Endpoint**: `POST /api/cashier/tickets/split/preview` body y hệt `/split`, trả `{ sourceTotalAmount, destinationTotalAmount, movedItemCount }`, perm `ticket:split`.
- **Cơ chế dry-run**: tái dùng **handler `SplitTicket` thật** (gọi trực tiếp qua `IRequestHandler<...>`, không qua MediatR pipeline) trong 1 transaction rồi **ROLLBACK** → số preview == số commit tuyệt đối, không công thức song song, không temp table.
  - Bọc trong `IExecutionStrategy.ExecuteAsync` (Npgsql retry yêu cầu); `ChangeTracker.Clear()` đầu mỗi lần retry (rollback không revert change tracker).
  - **Không** side-effect: AuditLog / version bump / outbox đều nằm trong transaction → rollback xoá sạch.
  - Lưu ý: mode "mở phiếu mới" tiêu hao sequence `Ticket.Id` (Postgres sequence không rollback) — chỉ tạo lỗ hổng id.
- **IDbContext**: thêm `ChangeTracker` vào abstraction (phục vụ retry-safety của dry-run).
- **GetTicketDetails**: thêm `TotalDiscountAmount` vào `OrderedItem` (cột "Giảm" của pane trái).
- **Tests**: +2 integration `SplitTicketPreviewTests.cs` (preview không ghi DB + số khớp split thật; propagate lỗi `SplitSourcePaid`). Full suite **177 pass**.

---

## 20. Module/Page UI Authorization (2026-06-20)

- **Spec**: `~/CapstoneProject/docs/superpowers/specs/2026-06-20-module-page-ui-authorization-design.md`. **Plan**: `docs/superpowers/plans/2026-06-20-module-page-ui-authorization.md`.
- Tầng phân quyền **điều hướng** (Module → Page, per-account), **độc lập** với permission. Permission vẫn là cổng server cho mọi API; Module/Page chỉ phục vụ FE route-guard + sidebar. Server **không** hard-enforce page access trên data API (chủ ý — non-goal trong spec §1).
- **Entities** (mirror bộ ba Permission): `Module` / `Page` / `StaffAccountPageAccess` ở `src/Rpom.Domain/Access/`. Grant ở mức Page (atomic); module "thấy được" khi có ≥1 page. Migration `AddModulePageAuthorization` (3 bảng).
- **Catalog code**: `Modules.cs` (4 module), `Pages.cs` (25 page), `RolePageDefaults.cs` (template page mặc định theo role) ở `src/Rpom.Application/Access/`.
- **Seeder**: `AccessSeeder` seed 4 module + 25 page + permission mới `page_access:assign`; bootstrap Owner nhận **toàn bộ page** (+ `SyncOwnerPageAccessAsync` lúc restart).
- **Endpoints** (`.WithTags("Access")`):
  - `GET /api/access/my-menu` — auth bất kỳ staff; trả cây module→page account hiện tại truy cập được (nguồn cho sidebar + route guard).
  - `GET /api/access/staff-accounts/{id}/page-access` — perm `page_access:assign`; full catalog + cờ `granted` cho 1 account (lưới checkbox admin).
  - `PUT /api/access/staff-accounts/{id}/page-access` — perm `page_access:assign`; **full-replace** tập page, ghi `AuditLog` (UPDATE/StaffAccount), bump `VersionScopes.Access`.
  - `GET /api/access/role-page-defaults/{roleCode}` — perm `page_access:assign`; template page mặc định theo role (pre-fill grid, reset-to-default).
- **Invalidate**: FE poll `GetVersions`; `ACCESS` đổi → fetch lại `my-menu`. Chỉ PUT page-access bump version.
- **Integration point (chưa làm)**: `CreateStaffAccount` sau này gọi `RolePageDefaults.ForRole(...)` để seed page access khởi tạo.
- **Tests**: +10 integration (`PageAccessTests`) — my-menu lọc theo grant, full grid + granted flags, full-replace add/remove + persist, unknown page/account, version bump, role default. Full suite **187 pass**.

---

## 21. Account Management & Authorization Admin — Backend (2026-06-21)

- **Spec**: `~/CapstoneProject/docs/superpowers/specs/2026-06-20-account-management-authorization-admin-design.md`. **Plan**: `docs/superpowers/plans/2026-06-20-account-management-authorization-admin.md`.
- API backend cho màn ERP quản lý account + cấp quyền (Role-filtered navigation + permission). **Không thêm entity/migration** — tái dùng `StaffAccount`/`Role`/`Permission`/`Module`/`Page` + bộ ba page-access. FE (NextERP) ở phase riêng.
- **Use cases mới** (`src/Rpom.Application/Access/`), endpoint `.WithTags("Access")`:
  - `GET /api/access/roles` — list role + số account mỗi role (cây trái + selector). Perm `staff_account:manage`.
  - `GET /api/access/staff-accounts?roleId=&search=&pageNumber=&pageSize=` — grid account (paged). Perm `staff_account:manage`.
  - `GET /api/access/staff-accounts/{id}` — chi tiết account. Perm `staff_account:manage`.
  - `POST /api/access/staff-accounts` — tạo account (BCrypt hash, AuditLog CREATE, bump ACCESS). Perm `staff_account:manage`.
  - `PUT /api/access/staff-accounts/{id}` — sửa fullname/phone/email/role/isActive/isLocked (username immutable; AuditLog UPDATE, bump ACCESS). Perm `staff_account:manage`.
  - `PUT /api/access/staff-accounts/{id}/password` — reset mật khẩu (BCrypt, AuditLog RESET_PASSWORD, KHÔNG bump). Perm `staff_account:manage`.
  - `GET /api/access/staff-accounts/{id}/permissions` — full permission catalog + cờ granted (mirror page-access). Perm `permission:assign`.
  - `PUT /api/access/staff-accounts/{id}/permissions` — full-replace permission grants (AuditLog UPDATE, bump ACCESS). Perm `permission:assign`.
  - `GET /api/access/role-permission-defaults/{roleCode}` — template permission mặc định theo role. Perm `permission:assign`.
- **Catalog/Errors mới**: `RolePermissionDefaults.cs` (template permission theo role); `AccessErrors.UsernameDuplicate` / `RoleNotFound` / `UnknownPermissionCode`.
- **AuditLog append-only**: `CreateStaffAccount` save account trước (lấy id) rồi mới insert AuditLog (không UPDATE), 2 save trong cùng transaction.
- **Tests**: +21 integration (`AccountManagementTests`). Full suite **208 pass** (Application). Route smoke: 3 endpoint mới trả 401 (đã register + auth).

---

## 22. Reservation Redesign (2026-06-27)

- **Spec**: `~/CapstoneProject/docs/superpowers/specs/2026-06-27-reservation-redesign-design.md`. **Plan**: `docs/superpowers/plans/2026-06-27-reservation-redesign.md`.
- Phone booking feature for Cashier + Order Staff, counter-scoped. Multi-table reservations via new `ReservationTable` junction table.
- **Schema changes**:
  - **Migration**: `AddReservationRedesign` — drops legacy `Reservation.TableId` + `Reservation.LinkedTicketId` columns; adds `Reservation.CounterId` (FK, scoped), `Reservation.Version` (optimistic concurrency), new junction `ReservationTable` (FK pair → Reservation + Table), new nullable FK `Ticket.ReservationId`.
- **New status**: `NOT_ARRIVED` (set lazily on list read — no background cron). Hold window is non-blocking (walk-ins permitted).
- **5 endpoints** under `POST/GET /api/reservations/...`:
  - `CreateReservation` (UC-R1) — creates phone booking.
  - `ListReservations` (UC-R2) — list counter-scoped, auto-mark late NOT_ARRIVED.
  - `GetReservationDetails` (UC-R3) — projection; read-only, no mutation.
  - `SeatReservation` (UC-R4) — link tables + open seated ticket (one-shot; tables become OCCUPIED).
  - `CancelReservation` (UC-R5) — mark CANCELLED; release table locks.
- **Use cases** in `src/Rpom.Application/Reservations/<UseCase>/<UseCase>.cs` (per-file pattern per CLAUDE.md §2).
- **Permissions** (4 new): `reservation:view`, `reservation:create`, `reservation:seat`, `reservation:cancel` (seeded in `AccessSeeder`).
- **AuditLog**: `CREATE` (UC-R1), `SEAT` (UC-R4), `CANCEL` (UC-R5). Bump `FLOOR_PLAN` (tables, tickets).
- **⚠️ Doc Reconciliation Pending**: Canonical docs (`RPOM_Glossary.md` §4.8/§6.7/§7.5, `RPOM_Business_Flows.md` F6, `RPOM_Features_and_Screens.md`, `RPOM_Requirements.md`, Logical ERD) still describe pre-redesign single-table model. Reconciliation deferred post-merge.

---

## 23. Process Return — per-ingredient restock + set menu components (2026-07-01)

- **Mục đích**: bếp xử lý trả hàng được phép hoàn kho theo **từng nguyên liệu với số lượng cụ thể** (thay vì chỉ hoàn full theo BOM), và hỗ trợ **set menu/combo hoàn theo từng component**.
- **API** `POST /api/kitchen/order-items/{orderItemId}/process-return` — body mới:
  - `RestockFull` (bool): `true` → BE tự hoàn theo BOM × số lượng (bỏ qua `Ingredients`). `false` → hoàn đúng `Ingredients` đã gửi.
  - `Ingredients: [{ itemId, quantity }]`: từng nguyên liệu/hàng stockable + số lượng (base UoM). Mỗi loại **≤ định mức BOM × qty** (cap); rỗng = không hoàn kho.
  - `Components: [{ orderItemDetailId, restockFull, ingredients }]`: cho set menu — danh sách component thuộc **khu bếp đang xử lý**. Một lần gọi phải gửi **đầy đủ** component đang chờ của station đó.
- **Set menu**:
  - `AddRefundLine` giờ copy component gốc (`OrderItemDetail`) sang `CartItemDetail` của refund line → `SendOrder` tạo refund `OrderItemDetail` (kèm snapshot station). Pricing không đổi (parent đã mang `ChoicePricePerUnit`).
  - Set chỉ chuyển `DONE` khi **mọi component kitchen-routed (kể cả khác station)** đã hoàn; chưa đủ → parent `PROCESSING`.
- **Restock cap**: số lượng nhập tay mỗi ingredient không vượt BOM × qty (`OrderItem.ReturnQuantityExceedsBom`); ingredient không thuộc món → `ReturnIngredientInvalid`.
- **StockMovementService**: thay `RestockReturnAsync` bằng `GetReturnBreakdownAsync` + `RestockReturnLinesAsync` (line) và `GetComponentReturnBreakdownAsync` + `RestockReturnComponentLinesAsync` (component). Movement `RETURN_IN`, idempotent theo reference.
- **Reference type mới**: `ORDER_RETURN_COMPONENT` (ReferenceId = refund `OrderItemDetail.Id`).
- **KDS**: `GetKitchenOrders` loại bỏ dòng/refund component (`OriginalOrderItemId != null`) khỏi màn nấu — refund chỉ xử lý ở process-return.
- **Errors mới** (`OrderItemErrors`): `ReturnIngredientInvalid`, `ReturnQuantityExceedsBom`, `ReturnQuantityInvalid`, `ReturnNotSetMenu`, `ReturnIsSetMenu`, `ReturnComponentsIncomplete`.
- **Không có migration** (không đổi schema — tái dùng `OrderItemDetail`/`CartItemDetail`, ReferenceType là giá trị chuỗi).
- 

---

## 24. Tách SetItemAreaLock → LockItemArea + UnlockItemArea (2026-07-04)
- Tách use case `SetItemAreaLock` (dùng `Lock: bool`) thành 2 use case riêng để dễ thêm logic tình huống về sau:
  - `POST /api/kitchen/items/{itemId}/lock` → `LockItemArea` (kèm `lockContainingSetMenus` + cascade set menu).
  - `POST /api/kitchen/items/{itemId}/unlock` → `UnlockItemArea` (chỉ gỡ chính món, không cascade).
- Logic chung (gate station + set-menu involvement, resolve target area, serving-area lookup, phát notification + audit) gom vào helper `ItemAreaLockSupport`.
- Bỏ endpoint/use case cũ `SetItemAreaLock`. Không đổi schema.

---

## 25. Ingredient lock toàn hệ thống (global, qua BOM) (2026-07-04)

- **Mục đích**: khoá/mở "hết hàng" NGUYÊN LIỆU ở phạm vi toàn hệ thống (kho dùng chung, không theo Area/Station). Khoá 1 nguyên liệu → mọi món HasRecipe dùng nó (qua BomLine) bị khoá lây → luồng order chặn tự động.
- **Lưu trạng thái** (theo dev chốt):
  - `IngredientLock` (bảng mới, PK=ItemId, global) — khoá của chính nguyên liệu.
  - Món HasRecipe bị cascade → lưu vào `ItemAreaLock` (tái dùng cơ chế F5) với cờ mới `IsIngredientLock=true`, ở TẤT CẢ area phục vụ món. Nhờ đó AddCartItem/SendOrder/GetMenu chặn/hiển thị tự động, không cần sửa.
- **3 API** (persona Kitchen, quyền `item:toggle_availability`):
  - `GET /api/kitchen/ingredient-locks?search=` — list nguyên liệu (material qua BOM active) + `isLocked` + danh sách món HasRecipe bị ảnh hưởng.
  - `POST /api/kitchen/ingredients/{itemId}/lock` — validate item là material (BomLine.MaterialItemId active) → INSERT IngredientLock + cascade ItemAreaLock.
  - `POST /api/kitchen/ingredients/{itemId}/unlock` — DELETE IngredientLock; gỡ cascade cho các món KHÔNG còn nguyên liệu nào khác đang khoá; chỉ gỡ dòng `IsIngredientLock=true`.
- **UnlockItemArea** (F5) chỉ gỡ dòng `!IsIngredientLock` — F5 không vô tình mở món đang thiếu nguyên liệu.
- **Error mới**: `Item.NotAnIngredient`. **Migration** `AddIngredientLock` (bảng `ingredient_locks` + cột `is_ingredient_lock`).
- Chưa gửi StaffNotification cho ingredient lock (có thể thêm sau).

### 25.1 Lock/Unlock Item & Ingredient — luật đầy đủ (2026-07-04)

Model: `item_area_locks` 1 dòng/(Item,Area) + 1 cờ `IsIngredientLock` (true=ingredient cascade, false=F5); `ingredient_locks` global. Mỗi (Item,Area) chỉ 1 nguồn sở hữu (đảm bảo bởi luật reject). Giữ nguyên format Notification (qua `ItemAreaLockSupport.NotifyAsync`).

- **Notify = availability transition per (Item/SetMenu, Area)**: chỉ báo khi dòng khoá ĐẦU TIÊN cho (item,area) được tạo (bất kể F5/ingredient), và khi dòng khoá bị gỡ. LockItemArea/UnlockItemArea (EmitAsync), LockIngredient/UnlockIngredient (NotifyAsync) — cùng format.
- **LockItemArea**: **reject** `Item.LockedByIngredient` nếu item đang có dòng `IsIngredientLock=true`. Giữ option `LockContainingSetMenus` (COMPONENT auto; MODIFIER khi mọi option đã khoá).
- **LockIngredient**: mặc định lock recipe item ở **All Area** + **cascade set menu** (dùng chung `AddContainingSetMenuLocksAsync`), bỏ qua (item,area) đã khoá bởi nguồn khác, **notify** dòng mới. `IsIngredientLock=true`.
- **UnlockItemArea (item thường)**: **reject** `Item.IngredientsNotAvailable` (+ list material đang khoá) nếu item còn ingredient-locked; ngược lại gỡ dòng F5 + notify.
- **UnlockItemArea (set menu)**: guard per-area — mọi COMPONENT available + mỗi CHOICE_CATEGORY còn ≥1 option available (available = không có dòng khoá bất kể nguồn); fail → **reject** `Item.SetMenuComponentsLocked` (+ list); pass → gỡ dòng set menu (bất kể cờ) + notify.
- **UnlockIngredient**: gỡ dòng ingredient của recipe item khi mở ingredient cuối + **notify** dòng vừa gỡ. Không đụng set menu (unlock thủ công).
- Shared: `ItemAreaLockSupport.NotifyAsync` (tách khỏi EmitAsync) + `AddContainingSetMenuLocksAsync` (multi-item, dùng chung Lock F5 + LockIngredient). Không đổi schema/migration.

### 25.2 UnlockItemArea set menu — partial per-area (2026-07-04)
- Đổi guard set menu từ all-or-nothing (reject) sang **partial per-area**: area PASS (mọi COMPONENT available + mỗi CHOICE_CATEGORY còn ≥1 option available tại area đó) → unlock + notify; area bị chặn → **không** reject mà đưa vào `BlockedAreas`.
- Response `UnlockItemArea` thêm `BlockedAreas: [{ areaId, components:[{id,name}], choiceCategories:[{id,name}] }]` (rỗng với item thường). FE biết chính xác area nào unlock được, area nào chưa + lý do. Hỗ trợ AllArea.
- Item thường giữ nguyên: reject `Item.IngredientsNotAvailable` khi còn ingredient-locked.

## 26. Discount manual-override — lock chỉ khi áp tay (2026-07-05)

- **Vấn đề**: `SendOrder.TryAutoApplyDiscountAsync` đè `DiscountPolicyId` mỗi lần send, không có guard → cashier gỡ discount auto / chọn tay policy khác thì lần send sau bị auto ghi đè lại.
- **Quyết định**: cột mới `Ticket.IsDiscountManual` (bool, default false). **Chỉ khoá khi áp tay**: `ApplyDiscountPolicy` set `true` (auto không đè policy cashier chọn); `RemoveDiscount` set `false` (mở khoá — send sau auto áp lại nếu đủ điều kiện). Auto-apply không set flag, bị skip khi flag `true`. (Bản đầu chốt "manual thắng vĩnh viễn" cho cả remove, nhưng test thực tế thấy nghịch trực giác → đổi.)
- **Đổi policy** = 2 bước Remove → Apply (giữ guard `AlreadyApplied`); FE orchestrate. Cashier áp tay được **mọi** policy active kể cả auto.
- **3 sửa BE**: `SendOrder.cs` (guard `IsDiscountManual` đầu `TryAutoApplyDiscountAsync`), `ApplyDiscountPolicy.cs` (flag = true), `RemoveDiscount.cs` (flag = false).
- **FE OMS**: `CashPaymentScreen` — đổi policy remove-rồi-apply + bỏ filter `!isAutoApply` (list hiện mọi policy); `PaymentVoucherSection` — thêm nút **"Gỡ"** trên banner policy đang áp.
- **Migration** `AddIsDiscountManualToTicket` (cột `is_discount_manual`, additive, default false).
- **Test**: 4 case trong `DiscountIntegrationTests` (auto-apply khi chưa can thiệp, remove mở khoá → send sau auto áp lại, apply tay không bị auto đè, apply set flag). Spec: `docs/superpowers/specs/2026-07-05-discount-manual-override-design.md`.

---

---

## 27. SendOrder — low-stock gate trước khi gửi bếp (2026-07-08)

- Thêm `IStockAvailabilityService.CheckCartAsync` (impl `StockAvailabilityService`, read-only) chạy TRƯỚC khi gửi. Target = nguyên liệu BOM của các món **HasRecipe** + hàng **IsStockable** trực tiếp trong cart (kể cả component set menu). Tồn khả dụng mỗi target = `ItemStock.CurrentQty − Σ demand mọi dòng PENDING` (line OrderItem + set-menu component, **mọi khu bếp** — pool chung). Deduct thật vẫn ở StartCook nên PENDING = nhu cầu đã cam kết chưa trừ.
- **Gate theo định mức tồn tối thiểu**: `available = CurrentQty − Σ pending − demand của cart đang gửi`; block khi `available < Item.LowStockThreshold` (null → 0). Tính cả lượng batch đang gửi → gửi xong tồn không tụt dưới định mức. Expand đổi về base UoM giống `StockMovementService`.
- Thiếu bất kỳ target nào → **chặn toàn bộ, KHÔNG gửi gì**, trả **409** `Order.InsufficientStock` với message liệt kê từng món + nguyên liệu dưới định mức (`Tên(#id): Vật liệu(#id) còn X/định mức Y`). Không mở rộng Response (giữ `{ orderId, orderNumber, itemCount, totalAmount }`).
- Đặt sau bước chặn món out-of-stock lock, trước mọi mutation → không side-effect khi thiếu. Test `SendOrderStockCheckTests` (block khi tồn < định mức / cho qua khi ≥ định mức).

---

## 28. Phiếu thu / Phiếu chi (Cash Receive/Payment Voucher) (2026-07-12)

- **Spec**: `docs/superpowers/specs/2026-07-05-cash-receive-payment-voucher-design.md`. **Plan**: `docs/superpowers/plans/2026-07-12-cash-receive-payment-voucher.md`.
- **Aggregate mới** `Documents` (`src/Rpom.Domain/Documents/`): `DocumentType` (catalog RECEIVE/PAYMENT, Owner-managed, seed 6 type — CRUD Owner deferred Phase 2), `Document` (header dùng chung, `Code` = `PT-yyyyMMdd-NNN`/`PC-yyyyMMdd-NNN`, `Direction`, `Status` ACTIVE/VOIDED), `Receive`/`Payment` (detail 1:1 shared-PK với `Document.Id`, mang `Amount`/`CashDrawerSessionId`/`CounterId`).
- **Use case mới** (`src/Rpom.Application/CashDocuments/`, `src/Rpom.Application/Lookups/GetDocumentTypes/`): `CreateReceive`, `CreatePayment` (bắt buộc có drawer OPEN tại quầy, tự suy `CashDrawerSessionId` qua `CashDocumentFactory`), `VoidCashDocument` (chỉ khi ACTIVE + session còn OPEN — soft-cancel, giữ nguyên detail row), `ListCashDocuments`, `GetCashDocument`, `GetDocumentTypes` (lookup).
- **Endpoint**: `POST /api/cash-documents/receive`, `POST /api/cash-documents/payment`, `POST /api/cash-documents/{id}/void`, `GET /api/cash-documents`, `GET /api/cash-documents/{id}`, `GET /api/lookups/document-types`. Permission mới: `cash_document:create_receive|create_payment|void|view` (nhóm Cashier, `Permissions.cs:69-72`).
- **CloseCashDrawer đổi công thức variance**: `Expected = OpeningCash + cashRevenue + ΣReceive − ΣPayment` (chỉ tính voucher ACTIVE) — `src/Rpom.Application/CashDrawers/CloseCashDrawer/CloseCashDrawer.cs:132-140`.
- **ShiftReport.Response** thêm `TotalReceive`/`TotalPayment` (`ShiftReport.cs:32-33,70-75`).
- **Migration** `AddCashReceivePaymentVouchers` (4 bảng `document_types`/`documents`/`payments`/`receives`, additive).
- **Biết trước, chưa fix**: `CashDocumentFactory.NextCodeAsync` sinh `Code` kiểu count-then-format, không an toàn concurrency — unique index trên `documents.code` chặn được trùng dữ liệu nhưng va chạm cùng ngày hiện trả về lỗi 500 thô thay vì lỗi retry sạch (theo dõi ở task follow-up T15).
- **Docs**: `~/CapstoneProject/docs/07-features/07-shift-cash-drawer.md` thêm mục "Cash Vouchers (Receive / Payment)" (mục 8, renumber 8→15) — file này nằm ở repo docs ngoài, cập nhật riêng qua quy trình docs của dev.

---

## 29. Hóa đơn điện tử qua MInvoice (E-Invoice, máy tính tiền) (2026-07-12)

Tự động phát hành HĐĐT cho mỗi ticket đã đóng, qua VAN **MInvoice**, theo mô hình
**hóa đơn khởi tạo từ máy tính tiền** (NĐ70/TT78). Chi tiết đầy đủ + rationale:
`docs/07-features/11-einvoice.md`.

### 28.1 Luồng
- `CloseTicket` (khi `einvoice.enabled`) tạo `EInvoice` **PENDING** + `ScheduledPublishAt = ClosedAt + publish_delay_minutes`
  (grace window để khách kịp đưa MST xuất HĐ công ty) — `src/Rpom.Application/Cashier/CloseTicket/CloseTicket.cs:186-199`.
- Quartz `EInvoicePublishJob` (15s) → `ProcessPendingEInvoices` → `EInvoicePublishService.PublishAsync`
  → `MInvoiceGateway` (**SaveSign**, idempotent qua `key_api = TicketId`).
- Đóng bill **không chờ** MInvoice. Worker self-healing: publish khi đến hạn, retry FAILED, dò row PUBLISHING kẹt >2 phút.

### 28.2 Bảng / Migration
- `e_invoices` thêm lifecycle: `status`, `buyer_type`, `scheduled_publish_at`, `mcqt`, `lookup_code`,
  `invoice_guid`, `invoice_series`, `invoice_number`, `retry_count`, `last_error`, `published_at`,
  `version`, `phone_number`, `cccd` + index `(status, scheduled_publish_at)`.
- Migration `AddEInvoiceLifecycle`; thêm `ReconcileEInvoiceSnapshot` (Up/Down **rỗng**, chỉ để đồng bộ
  ModelSnapshot sau khi merge nhánh e-invoice vào cashier-pricing).

### 28.3 Endpoints (persona Cashier)
| Route | Permission |
|---|---|
| `GET /api/cashier/einvoice/lookup?taxCode=` | `einvoice:update_buyer` |
| `PUT /api/cashier/einvoice/{ticketId}/buyer` | `einvoice:update_buyer` |
| `POST /api/cashier/einvoice/{ticketId}/publish` | `einvoice:publish` |
| `POST /api/cashier/einvoice/{ticketId}/cancel` | `einvoice:cancel` |
| `GET /api/cashier/einvoice/{ticketId}` | `einvoice:view` |

### 28.4 Config (`ConfigValue`, KHÔNG hardcode)
`einvoice.enabled` · `minvoice_base_url` · `username` · `password` · `ma_dvcs` · `invoice_series` ·
`payment_method_name` · `publish_delay_minutes` · `max_retry` · `taxlookup_quickmaster_url` ·
`taxlookup_api_key` (không cần) · `poll_interval_seconds` (**hiện vô tác dụng** — Quartz hardcode 15s).

### 28.5 Phát hiện khi test LIVE (quan trọng — đều đã fix)
- **Hóa đơn máy tính tiền KHÔNG bao giờ lên `trang_thai=4`.** SaveSign trả `trang_thai=2` ("Đã ký")
  nhưng **đã kèm MCQT hợp lệ** (`M1-26-RV1DV-...`) và đứng yên ở 2. → Luật chốt: **có `macqt` = PUBLISHED**.
  Nếu chờ `4` thì mọi HĐ đã xuất sẽ kẹt mãi ở PUBLISHING (`MInvoiceStatusMapper.cs`).
- **Response MInvoice có key JSON trùng** (`ngayDi` xuất hiện 2 lần) → `JsonNode`/`JsonObject` **ném
  exception** → *mọi* lần publish crash. Đổi sang `JsonDocument` (dung thứ key trùng) — `MInvoiceGateway.ReadAsync`.
- **Service charge phải nằm trong taxable base**: `AmountWithoutVat = Subtotal − Discount + ServiceCharge`,
  nếu không sẽ vi phạm ràng buộc `AmountWithoutVat + VatAmount == TotalAmount` của MInvoice (bill có SC = đa số).
- **`key_api` dedup là thật**: publish 2 lần cùng key → trả về **cùng 1 hóa đơn** (cùng `shdon`, cùng guid).
  → Đường retry/reconcile an toàn.
- **Tra MST** đi qua QuickMasterAPI `TaxCode_Search` (`?TaxCode=&langId=1`, AllowAnonymous, response bọc
  `result.Data`) — vì API tra MST của MInvoice chỉ nhận IP đã whitelist.

### 28.6 Quyết định thiết kế
- **PUBLISHED là terminal** — MInvoice **không có callback**; `GetInfoInvoice` là cách pull duy nhất, và
  RPOM **ngừng theo dõi** sau khi có MCQT (bill đã in, khách đã về). Job reconcile định kỳ cho row
  PUBLISHED đã cân nhắc và **cố ý hoãn**.
- **ONLINE-ONLY** — KHÔNG làm offline invoicing. Mô hình máy tính tiền chính thức cho phép POS tự sinh
  mã tra cứu (`sobaomat`) để in phiếu khi mất mạng rồi đẩy sau; RPOM **cố ý không làm** (ngoài scope
  capstone). Worker async vốn đã đảm bảo mất mạng không chặn việc đóng bill — HĐ sẽ phát hành khi có mạng lại.
- **Biết trước, chưa fix**: `HuyHoaDon` từ chối hủy HĐ đang ở `trang_thai=2` (đã ký, có MCQT) → gateway
  trả `CancelNotAllowed` (không crash). Cần xác nhận điều kiện hủy với MInvoice trước khi dựa vào Cancel.

### 28.7 Test
- Unit/integration: **367/367 pass**.
- **Live tests** (`LiveEInvoiceIntegrationTests`, gate `RPOM_LIVE_EINVOICE=1`, không chạy CI): tra MST
  (hợp lệ/sai) · publish → **PUBLISHED có MCQT thật** · idempotency `key_api`. Config đọc từ DB dev.
- Script nạp config: `einvoice-config.local.sql` (git-ignored, UPSERT, không đụng seeder).

## 29. Unlock set menu 1 khu/lần + isLocked cho modifier trong GetMenu (2026-07-10)
- **UnlockItemArea**: set menu bỏ AllArea — ép đúng **1 khu/lần** (nếu `AllServingAreas` hoặc >1 khu → 400 `SetMenu.UnlockSingleArea`). Nhờ đó tín hiệu rõ ràng: mở được → 200, còn component khoá → 409 (`SetMenu.ComponentsLocked`), hết partial-báo-thành-công. Món thường vẫn cho AllArea/nhiều khu (không có partial).
- **GetMenu** (`api/cashier/menu`): `ModifierSpec` thêm `IsLocked` — out-of-stock lock của item modifier tại area của bàn (mirror `MenuItem.IsLocked`, per (Item, Area)). Query `ItemAreaLocks` theo area cho tập modifier item ids trong `LoadSetMenuSpecsAsync`.

## 30. Staff Scheduling P1 — Schedule Template foundation (2026-07-14)
- Domain area mới `Scheduling`: `ScheduleTemplate` + `ScheduleTemplateLine` (1 dòng = headcount cho (weekday × shift × role)); unique `(templateId, dayOfWeek, shiftId, roleId)`; FK Restrict→shifts/roles, Cascade→template. Migration `AddScheduleTemplate` (2 bảng).
- 5 use case + endpoint (Erp, tag `ScheduleTemplates`): `POST/PUT/GET/GET{id}/DELETE api/schedule-templates`. Create/Update/Delete quyền `schedule:template_manage`; List/Get quyền `schedule:view`. Guard: trùng dòng (`ScheduleTemplate.DuplicateLine`), shift/role không active (`InvalidShift`/`InvalidRole`), soft-delete + chặn xoá template đang gắn auto-generate (`IsAutoTemplate`, đọc config `schedule.auto_generate_template_id`).
- Nền cho P2–P5: scope version `SCHEDULE`; 6 permission (`schedule:*`, `swap:*`) seed vào catalog (master_data/common); 10 config key `schedule.*` (C1–C4 constraint, auto template id, run/publish time, lead-time swap/edit) + default seed.
- Test `ScheduleTemplateHandlerTests` (8) pass: create/duplicate, update/notfound, get, list, delete-soft, delete-auto-blocked.

## 31. Staff Scheduling P2 — Generation & Lifecycle (2026-07-16)
- Entity `Schedule` (WeekStartDate=Monday, Status DRAFT/PUBLISHED/DELETED, SourceTemplateId, GenerationType) + `ScheduleAssignment` (slot per (WorkDate, ShiftId, RoleId), `StaffAccountId` NULL = understaffed, `Version` optimistic token). Migration `AddScheduleAndAssignment`: filtered unique `ux_schedule_week_live` (`status <> 'DELETED'`) = 1 lịch sống/tuần; check constraint status; FK Restrict→shift/role/staff, Cascade→schedule.
- **`ScheduleGenerator`** (pure, không DB, `Application/Scheduling/Generation/`): greedy most-constrained-first; chọn nhân viên **ít giờ nhất** (tie-break: ít ca → id nhỏ); hard constraint C1 ca/ngày, C2 giờ/tuần, C3 ngày liên tiếp, C4 nghỉ tối thiểu (tính overnight qua `IsNextDay`); không đủ điều kiện → để slot NULL. `ScheduleWeek` helper (MondayOf/NextMonday/IsMonday).
- 7 use case + endpoint (tag `Schedules`): `POST api/schedules/generate` (tuần phải là Monday ≥ N+1, 1 lịch/tuần), `GET api/schedules/{id}`, `GET api/schedules`, `GET api/schedules/mine` (staff, chỉ PUBLISHED — quyền `schedule:view_own`), `POST api/schedules/{id}/publish` (raise `SchedulePublishedDomainEvent` cho P3), `DELETE api/schedules/{id}` (scrap draft → free tuần), `PUT api/schedules/assignments/{id}` (fill/clear; vi phạm constraint chỉ **warning** cho manager override; published chỉ sửa khi còn ≥ `published_edit_lead_time_hours`; `expectedVersion` → 409 `Schedule.ConcurrencyConflict`).
- `IDbContext` thêm `Entry<TEntity>()` (cần set OriginalValue của concurrency token) + 2 DbSet.
- Test: `ScheduleGeneratorTests` (6, pure) + `ScheduleLifecycleHandlerTests` (12) pass.

## 32. Staff Scheduling P3 — Email (SMTP) + first domain-event handler (2026-07-16)
- `IEmailSender` (Application/Abstraction/Email) + `SmtpEmailSender` (Infrastructure, built-in `System.Net.Mail`, config-driven, best-effort — never throws; no-op khi `email.enabled=false` hoặc host rỗng). 8 config key `email.*` (enabled/host/port/user/pass/ssl/from_address/from_name) + seed default (disabled).
- **Handler domain-event đầu tiên của repo.** `SchedulePublishedEmailHandler` → email mọi nhân viên được phân công (distinct, có email) khi lịch publish. `ScheduleAssignmentReassignedEmailHandler` → email nhân viên bị gỡ + nhân viên mới khi sửa assignment của lịch ĐÃ published. Cả hai gửi qua Outbox (raise trong PublishSchedule/EditScheduleAssignment → `ProcessOutboxJob` dispatch).
- **QUAN TRỌNG — khác plan & CLAUDE.md §7:** `DomainEventHandlersFactory` scan `AssemblyReference.Assembly` = **Rpom.Application** rồi resolve **concrete type**. Nên handler PHẢI ở `Rpom.Application` (đặt ở Infrastructure sẽ không bao giờ được phát hiện), và `IdempotentDomainEventHandler<T>` (Infrastructure, internal) **không compose** được — bỏ. Không cần idempotency riêng: `ProcessOutboxJob` `[DisallowConcurrentExecution]` + mark `ProcessedOnUtc` đúng 1 lần/message. Event là **class** (không record) vì `DomainEvent` là abstract class.
- Test `SchedulePublishedEmailHandlerTests` (2) pass: publish → email đúng 2 người có email (bỏ qua slot NULL + người không email); reassign → email cả người cũ + mới.

## 33. Staff Scheduling P4 — Automation (Quartz) (2026-07-16)
- **`WeeklyMoment`** parse `"DOW HH:mm"` (`MON 00:00`, `SAT 18:00`) + `MomentInWeekOf(monday)` → thời điểm cụ thể trong tuần. Timing nằm ở **DB config**, không phải cron lúc startup (Quartz dùng in-memory store).
- **`IScheduleDraftService`/`ScheduleDraftService`** — tách logic "template + tuần → chạy greedy → assignments" ra khỏi `GenerateSchedule` (P2) để manual + auto dùng chung (DRY). `GenerateSchedule.Handler` giờ inject service này thay `IConfigValueService`.
- **`AutoGenerateSchedule`**: nếu đã qua `schedule.auto_generate_run_at` và tuần N+1 chưa có lịch sống → tạo DRAFT `GenerationType=AUTO` từ `schedule.auto_generate_template_id`. Skip khi: chưa tới giờ / chưa cấu hình template / template inactive / tuần đã có lịch / đụng race (bắt `DbUpdateException` từ unique index).
- **`AutoPublishSchedule`**: nếu đã qua `schedule.auto_publish_deadline` và lịch N+1 vẫn DRAFT → publish + raise `SchedulePublishedDomainEvent` (P3 gửi email). Skip khi chưa tới deadline / không có lịch / không còn là draft.
- 2 Quartz job (`AutoGenerateScheduleJob`, `AutoPublishScheduleJob`) chạy **mỗi 15 phút**, chỉ `sender.Send(...)`; command tự quyết có tới giờ chưa → **idempotent**, re-fire an toàn. Theo pattern `MarkLateOrderItemsJob`. Không ghi AuditLog (system-initiated, không có staff actor — giống `MarkLateOrderItems`).
- Test: `WeeklyMomentTests` (4, pure) + `ScheduleAutomationHandlerTests` (9) pass. Toàn bộ scheduling 41/41 pass.

## 34. Staff Scheduling P5 — Shift Swap (2026-07-20)
- Entity `ShiftSwapRequest` (+ `SwapStatus` PENDING/APPROVED/REJECTED/CANCELLED/EXPIRED, errors, 2 domain event). Migration `AddShiftSwapRequest`: check constraint status, index `(Status, EarliestShiftStartAt)` cho job quét, FK Restrict → assignment ×2 + staff ×2.
- `EarliestShiftStartAt` denormalize (MIN giờ bắt đầu của 2 ca) → dùng chung cho lead-time, escalation, expiry. **`RequesterAssignmentVersion`/`TargetAssignmentVersion` chụp lúc tạo** → duyệt thất bại nếu ca bị sửa trong lúc chờ.
- 6 use case + endpoint (tag `SwapRequests`): `POST api/swap-requests` (quyền `swap:request`; guard: đúng ca của mình, khác người, **cùng role**, lịch đã published, đủ lead-time, không trùng pending), `POST .../{id}/cancel` (chỉ người tạo, còn pending), `POST .../{id}/approve` (quyền `swap:approve`; **hoán đổi staff của 2 assignment**; 409 `Swap.AssignmentChanged`), `POST .../{id}/reject` (kèm note), `GET api/swap-requests?status=` (manager), `GET api/swap-requests/mine?status=` (staff, là requester hoặc target).
- Email: `SwapRequestCreatedEmailHandler` → tất cả Manager; `SwapReviewedEmailHandler` → cả 2 nhân viên (kèm lý do khi từ chối). Cùng nằm ở **Rpom.Application** như P3.
- `RunSwapMaintenance` + `SwapMaintenanceJob` (Quartz, **mỗi 60 phút**): (a) escalate — pending sắp tới hạn trong `schedule.swap_escalation_lead_time_hours` → email Manager + A + B **đúng 1 lần** (chốt bằng `EscalationEmailSentAt`); (b) expire — pending mà ca sớm nhất đã tới → `EXPIRED`.
- `CreateSwapRequest` dùng **two-phase save** (save → raise event → save) vì `swap.Id` = 0 trước lần save đầu.
- Test: `SwapRequestHandlerTests` (15) + `SwapMaintenanceTests` (5) pass. Toàn bộ scheduling **61/61**.

## 35. Staff Scheduling — Duplicate schedule (2026-07-20)
- Use case `DuplicateSchedule` + endpoint `POST api/schedules/duplicate` (quyền `schedule:manage`), body `{ sourceScheduleId, weekStartDate }`. Copy toàn bộ assignment của 1 schedule nguồn (status != DELETED) sang tuần đích, **giữ nguyên staff/shift/role**, dịch `WorkDate` sang cùng thứ của tuần mới (offset theo Monday). Kết quả DRAFT, `GenerationType=MANUAL`, giữ `SourceTemplateId` lineage; độc lập với nguồn sau khi tạo.
- Cùng luật tuần như manual generate: Monday ≥ N+1 (`WeekNotMonday`/`WeekNotFutureEnough`), 1 lịch sống/tuần (`WeekAlreadyHasSchedule`); nguồn không tồn tại/đã xoá → `Schedule.NotFound`. AuditLog `DUPLICATE`, bump SCHEDULE.
- Test: `ScheduleLifecycleHandlerTests` +3 (copy giữ staff + dịch ngày; tuần đích đã có lịch; nguồn không tồn tại) — pass 15/15.

## 36. POS terminal — bỏ ràng buộc counter cố định (2026-07-21)
- **Vấn đề**: `PosTerminal` gắn cứng `CounterId` (FK → counter) → 1 máy POS chỉ phục vụ 1 quầy. Thực tế quầy vận hành đã được suy runtime từ `CashDrawerSession` của cashier + ticket, nên cột này chỉ mang tính tổ chức, gây cứng nhắc.
- **Thay đổi**: bỏ hẳn `CounterId` + nav `Counter` khỏi entity `PosTerminal`. Máy POS giờ là máy thuần (name + `DeviceToken`); quầy do runtime quyết. EF config bỏ FK `fk_pos_terminals_counters_counter_id` + index `ix_pos_terminal_counter`. Migration `DropPosTerminalCounter` drop cột `counter_id` (+ FK + index).
- Use case + endpoint cập nhật: `RegisterPosTerminal` (`Command(Name)`, bỏ validate/kiểm tra counter tồn tại + audit "tại quầy X"), `UpdatePosTerminal` (`Command(Id, Name)`, bỏ logic chuyển quầy + audit), `ListPosTerminals`/`GetPosTerminal` (bỏ `CounterId`/`CounterName` khỏi Response, sort theo Name), bỏ query param `counterId`.
- Consumer đọc quầy qua terminal cũng gỡ chiều counter: `GetCustomerDisplay`, `ListCustomerDisplays`, `GetDeviceStatus` (bỏ filter/sort/projection theo counter, bỏ param `counterId`).
- `PollCustomerDisplayState`: `CounterName` không lấy từ terminal nữa mà **suy động từ ticket đang hiển thị** (`Ticket.Counter.Name`) — QR: ticket đang chờ thanh toán; PAID: ticket vừa trả; IDLE: rỗng.
- Build toàn solution 0 error. Không có test cũ chạm PosTerminal/CustomerDisplay/Device.

## 37. Shift — chặn chồng thời gian giữa các ca (2026-07-21)
- `CreateShift` + `UpdateShift` thêm check: khoảng `[BeginTime, EndTime)` không được chồng lên bất kỳ ca nào khác (**cả active lẫn inactive**) → lỗi `Shift.TimeOverlap` (409). Update loại trừ chính nó theo `Id`. So sánh full-precision `TimeOnly` nên bắt trùng đến cả **phút/giây** (không chỉ giờ).
- Logic tách ra helper domain `ShiftSchedule.Overlaps` (dùng chung 2 handler). Ca qua đêm (`IsNextDay`, hoặc `End ≤ Begin`) tách thành 2 cung trong ngày `[Begin, 24:00)` + `[00:00, End)` rồi so cắt từng cặp cung — bắt đúng ca đêm chồng đuôi sang ca sáng. Chạm nhau ở đúng mốc (vd 14:00–22:00 và 22:00–06:00) **không** tính là chồng (half-open interval).
- Compare in-memory (bảng shift nhỏ, logic vòng khó viết bằng SQL).

## 38. KDS Cook Suggestion — advisory "cook next" ranked by ATC (2026-07-20)

Gợi ý món nên nấu tiếp cho từng trạm bếp, xếp hạng bằng thuật toán **ATC (Apparent Tardiness Cost)** tính từ dữ liệu vận hành lịch sử. **Additive hoàn toàn** — board KDS, 2 tầng sort và toàn bộ lifecycle giữ nguyên; đầu bếp vẫn là người bấm Start Cook.

- **Thuật toán**: `Index = (w/p)·exp(−max(d−p−t,0)/(K·p̄))` với `p` = median lịch sử `ReadyAt−StartCookAt` theo `ItemId`, `d = SentAt + Item.PrepMinutes`, `w = 1` (rush/pin là override thứ tự, không phải trọng số). Tự chuyển giữa hành vi SPT (còn dư địa) và EDD (gần/quá hạn).
- **Endpoint mới**: `GET /api/kitchen/cook-suggestions` (`kds:view`) — read-only, không ghi AuditLog, **không bump version scope**; trạm lấy từ JWT.
- **Ứng viên**: PENDING + đúng trạm + order SENT/PROCESSING + ticket OPEN, **loại refund line**; component set-menu dùng `SentAt`/`IsRushed` của cha nhưng `IsLate`/`PrepMinutes` của chính nó.
- **Config mới** (`kitchen.atc.*`, 9 key, seed idempotent — không cần migration): `enabled` (feature flag), `k`, `top_n`, `estimator.{min_samples,window_days,outlier_cap_minutes,refresh_minutes}`, `near_due_minutes`, `quick_minutes`. Fallback prep dùng chung `kitchen.late_threshold_minutes` với job đánh dấu trễ (không tạo config riêng).
- **PrepMinutes bắt buộc** trên `CreateItem`/`UpdateItem` (validator `InclusiveBetween(1,600)`; cột giữ `int?` cho dòng cũ, không migration) — nuôi cả `d` (hạn) lẫn `p` (khi chưa đủ lịch sử). Kèm field trên ERP `WinItem`.
- **Override strip**: `rush → pin → score` (rush trên pin — ngược board `pin → rush`, có chủ đích); response trả `IsPinned` + badge `PINNED`. Estimator loại refund khỏi pool mẫu; `window_days` clamp `[1,90]`.
- **Deferred (v2)**: reorder tích hợp board, batching theo `ItemId`, `p` theo trạm/khung giờ; estimator chưa xử lý cache stampede.

Docs: `docs/07-features/08-kitchen-kds.md` §15; spec `docs/06-design-history/specs/2026-07-20-kds-atc-cook-suggestion-spec.md`.

## 39. swap "mine" — tách 2 list swap (2026-07-21)
- `GET api/swap-requests/mine` chuyển sang use case mới `ListMySwapRequests` (Response `{ Created, Incoming }`): `Created` = đơn user hiện tại tạo (requester), `Incoming` = đơn user là target account. `ListSwapRequests` (manager view, param `Mine`) giữ nguyên.
- `GetMySchedule` thêm `RoleId` + `RoleName` (role của current user) vào mỗi row để hiển thị trên UI lịch làm việc.
- `GetMySchedule` thêm field `Status` tính runtime (không lưu DB) từ giờ ca + swap lead-time + swap pending, cho FE render 5 chip: `OFF_SHIFT` (tan ca), `IN_SHIFT` (đang trong ca), `UPCOMING_LOCKED` (chưa vào ca, quá hạn tạo swap), `UPCOMING_SWAPPABLE` (chưa vào ca, còn được tạo swap), `UPCOMING_PENDING_SWAP` (chưa vào ca, đã có swap pending cho assignment này). Ca qua đêm (`IsNextDay`) cộng 1 ngày vào EndTime khi tính. Pending ưu tiên hơn swappable.
- Use case + endpoint mới `ListSwapCandidates` (`GET api/swap-requests/candidates?requesterAssignmentId=`, quyền `swap:request`): trả danh sách assignment (kèm tên staff) mà ca nguồn có thể swap — mirror guard của `CreateSwapRequest` (cùng role, khác staff đã gán, lịch published, đủ lead-time, không đang pending). Ca nguồn không thuộc user → `Swap.NotOwnAssignment`; ca nguồn quá sát giờ / đã pending → list rỗng.
- Use case + endpoint mới `PreviewScheduleAssignment` (`GET api/schedules/assignments/{assignmentId}/preview?staffAccountId=`, quyền `schedule:manage`): **dry-run**, trả cảnh báo không-block khi gán 1 staff vào 1 slot mà **không ghi DB** — để FE hiện lỗi/cảnh báo trước khi commit edit. Check đầy đủ C1–C4 + role + overlap: `STAFF_INVALID`/`ROLE_MISMATCH`/`SHIFT_OVERLAP` (ERROR), `MIN_REST`/`MAX_SHIFTS_PER_DAY`/`MAX_HOURS_PER_WEEK`/`MAX_CONSECUTIVE_DAYS` (WARNING). Bỏ trống `staffAccountId` = preview xoá slot → không cảnh báo. Logic tách ra helper thuần `AssignmentConstraintWarnings.Evaluate` (dùng lại C1–C4 như `ScheduleGenerator`).
- `EditScheduleAssignment` (ghi thật) giờ **dùng chung** helper `AssignmentConstraintWarnings` → trả bộ cảnh báo đầy đủ y hệt preview (trước đây chỉ role + same-day). `Response.Warnings` đổi từ `IReadOnlyList<string>` → `IReadOnlyList<Warning>` (Code/Severity/Message) — **breaking** với client cũ. Warning tính theo state DB + đúng slot đang sửa (không gồm các edit khác chưa lưu).
- Job mới `ExpireSwapsOnWorkDate` + `ExpireSwapsOnWorkDateJob` (Quartz cron `0 0 0 * * ?` — mỗi ngày 00:00 UTC): expire mọi swap PENDING mà WorkDate của assignment requester **hoặc** target trùng ngày hiện tại (kể cả khi giờ ca chưa tới). Idempotent (chỉ đụng PENDING), không email/audit — theo pattern job hệ thống. Bổ sung cho expiry theo `EarliestShiftStartAt` của `RunSwapMaintenance` (hàng giờ).
- Test: thêm `ListMine_SplitsCreatedAndIncoming`, `Candidates_SameRoleOtherStaff_ExcludesSelfDifferentRoleAndPending`, `Candidates_RejectsNotOwnAssignment`, `ExpireOnWorkDate_ExpiresPendingWhoseAssignmentIsToday`; cập nhật assert role ở `GetMySchedule_ReturnsOnlyOwnPublishedAssignments`. Swap 19/19 pass.

## 40. Kitchen — unlock all items (bulk, no notify) (2026-07-21)
- Use case + endpoint mới `UnlockAllItemAreas` (`POST api/kitchen/items/unlock-all`, quyền `item:toggle_availability`): bếp gỡ HÀNG LOẠT mọi khoá F5 (`ItemAreaLock` IsIngredientLock=false) của các món thuộc **kitchen station hiện tại**, trên **tất cả area**.
- **Check ingredient**: món còn nguyên liệu (BOM material) đang bị `IngredientLock` thì **bỏ qua** (không gỡ), trả về `Skipped[]` kèm material chặn. Không đụng khoá cascade nguyên liệu (IsIngredientLock=true). Set menu (KitchenStationId=null) ngoài phạm vi.
- **KHÔNG bắn `StaffNotification`** tới Cashier/Order Staff (khác unlock từng món). Chỉ ghi 1 AuditLog `ITEM_UNLOCK_ALL` + bump MENU/FLOOR_PLAN. Idempotent (không có gì để gỡ → success rỗng, không audit/bump).
- Test: `UnlockAllItemAreasTests` (gỡ đúng F5 của station + bỏ qua món kẹt nguyên liệu + giữ món station khác + 0 notification; idempotent) — 2/2 pass.

## 41. Lock item — phân biệt scope "chỉ à-la-carte" vs "áp cả set menu" (2026-07-29)
- **Vấn đề**: trước đây bất kỳ `ItemAreaLock` nào cũng chặn món khi là component/modifier trong set menu (AddCartItem/SendOrder), và GetMenu ẩn mọi option bị khoá — không phân biệt được "khoá bán lẻ" với "khoá cả set menu".
- **Thêm cột** `ItemAreaLock.AppliesToSetMenu` (bool, default false) + migration `AddItemAreaLockAppliesToSetMenu` (backfill `true` cho dòng `is_ingredient_lock=true`; F5 cũ → false).
  - `LockItemArea`: mọi dòng tạo ra mang `AppliesToSetMenu = LockContainingSetMenus`. Vì cascade set menu chỉ chạy khi cờ true nên khi false chỉ khoá đúng item (bán lẻ), set menu không bị đụng. Khoá lại kèm set menu → nâng cấp cờ dòng F5 cũ (à-la-carte→set menu).
  - `LockIngredient`: dòng cascade luôn `AppliesToSetMenu=true` (hết nguyên liệu = hết thật).
  - Cascade `AddContainingSetMenuLocksAsync` (MODIFIER): chỉ đếm option lock có `AppliesToSetMenu=true` khi xét "mọi option đã khoá → khoá set menu".
- **GetMenu**: `ModifierSpec.IsLocked` và **mới** `SetMenuMainComponent.IsLocked` chỉ tính khoá `AppliesToSetMenu=true` (khoá bán lẻ không ẩn option/component trong set menu). `MenuItem.IsLocked` (bán lẻ) vẫn theo mọi khoá.
- **AddCartItem/SendOrder**: chặn component/modifier của set menu **chỉ** khi dòng khoá `AppliesToSetMenu=true`; món cấp cart (kể cả set menu cha bị cascade) vẫn chặn bởi mọi khoá. → set menu vẫn Add Cart/Send Order được với item chỉ bị khoá bán lẻ.
- Hành vi theo thiết kế: lock item không kèm set menu → set menu dùng bình thường; kèm set menu → component khoá set menu / modifier ẩn option (khoá cả set menu nếu là option cuối của choice category).
- Test: `LockItemAreaSetMenuScopeTests` (3) — modifier no-option/with-option-not-last/last; toàn bộ Kitchen+SetMenu 59/59 cũ vẫn pass.

## 42. EditScheduleAssignmentsBatch — sửa nhiều slot 1 lần, transactional (2026-07-29)
- Use case + endpoint mới `EditScheduleAssignmentsBatch` (`PUT api/schedules/{scheduleId}/assignments/batch`, quyền `schedule:manage`) cho luồng FE gom nhiều drag-drop rồi Lưu 1 lần.
- **All-or-nothing**: 1 `SaveChanges` = 1 transaction → chỉ cần 1 item `expectedVersion` stale là toàn bộ rollback (409 `Schedule.ConcurrencyConflict`, không ghi gì). Guard chặn trước: item trùng (`Schedule.DuplicateBatchAssignment`), assignment không tồn tại/không thuộc schedule (`Schedule.AssignmentNotFound`), schedule deleted/không có (`Schedule.NotFound`), published quá gần giờ (`Schedule.PublishedEditTooLate`).
- **Cảnh báo tính theo CẢ lô**: build post-batch picture (state DB + mọi edit trong lô) rồi mỗi item tính warning qua `AssignmentConstraintWarnings` → "vượt giờ tuần" cộng dồn đúng (single-slot chỉ thấy DB nên bị thiếu). Warning non-blocking, trả per-item `{ assignmentId, staffAccountId, version, warnings }`.
- Published + đổi người → raise `ScheduleAssignmentReassignedDomainEvent` per item (email P3); audit per item; bump SCHEDULE 1 lần. Giữ nguyên endpoint single-slot `EditScheduleAssignment`.
- Test: `ScheduleLifecycleHandlerTests` +4 (apply cả lô; stale version → rollback cả lô; cảnh báo giờ tuần cộng dồn; assignment ngoài schedule) — 28/28 pass.

## 43. Kitchen — auto unlock all item đầu ngày (toggle, no notify) (2026-08-01)
- Config toggle mới `kitchen.auto_unlock_all_on_new_day` (Bool, default false; seed idempotent) — Owner/Admin bật/tắt qua UpdateConfigValue.
- Use case `AutoUnlockAllItems` (system job, không actor): nếu bật → gỡ **TẤT CẢ** `ItemAreaLock` (F5 + cascade nguyên liệu) trên mọi khu, **không quan tâm** IngredientLock (khác `UnlockAllItemAreas` thủ công vốn bỏ qua món kẹt nguyên liệu). **Giữ** các dòng `IngredientLock` (chỉ reset khoá cấp món). KHÔNG bắn StaffNotification; ghi 1 AuditLog `ITEM_UNLOCK_ALL_AUTO` (actor SYSTEM) + bump MENU/FLOOR_PLAN. Idempotent (tắt hoặc không có khoá → no-op, không audit/bump).
- Quartz `AutoUnlockAllItemsJob` + `ConfigureAutoUnlockAllItemsJob` (cron `0 0 0 * * ?` — mỗi ngày 00:00 UTC), `[DisallowConcurrentExecution]`, đăng ký DI.
- Test: `AutoUnlockAllItemsTests` (bật → gỡ cả F5 lẫn cascade + giữ IngredientLock + 0 notification + 1 audit; tắt → no-op; bật nhưng rỗng → idempotent) — 3/3 pass.

## 44. Lookup — mốc giờ đặt bàn sinh từ ca (2026-08-01)
- Config mới `reservation.time_slot_gap_minutes` (Number, default 30; seed idempotent) — khoảng cách phút giữa các mốc, Owner chỉnh được.
- Use case + endpoint `GetShiftReservationSlots` (`GET /api/lookups/shifts/{shiftId}/reservation-slots`, chỉ cần đăng nhập, tag Lookups): sinh mốc giờ ("HH:mm") từ Begin/End của 1 ca, bước = gap. Mốc chạy từ BeginTime, mỗi bước + gap, **chỉ giữ mốc < EndTime** → mốc cuối luôn thoả `mốc + gap >= EndTime` (chia chẵn → mốc cuối + gap = EndTime). Ca qua đêm (IsNextDay/End≤Begin) tính theo tổng thời lượng + cuộn vòng 24h. gap ≤ 0 → 400 `Reservation.TimeSlotGapInvalid`; ca không tồn tại → 404 `Shift.NotFound`.
- Test: `GetShiftReservationSlotsTests` (chia chẵn; gap lẻ loại mốc chạm/vượt end; qua đêm cuộn vòng; gap invalid; ca not found) — 5/5 pass.
