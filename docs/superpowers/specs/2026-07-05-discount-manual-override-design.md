# Discount Manual-Override — Design Spec

> **Date:** 2026-07-05
> **Status:** Implemented
> **Related:** `2026-06-14-discount-percent-engine-design.md`, feature doc `docs/07-features/09-discount-policies.md`

## 1. Problem

`SendOrder.TryAutoApplyDiscountAsync` (`SendOrder.cs`) auto-selects the best-matching
`IsAutoApply` policy and attaches it to the ticket on every send. There was no way for the
cashier to override that choice durably:

1. **No intent record** — the only source of truth is `Ticket.DiscountPolicyId`. Nothing
   recorded *how* the discount got there (auto vs cashier), so auto-apply could not know to
   step aside.
2. **Auto clobbers manual** — `TryAutoApplyDiscountAsync` had no guard. After a cashier removed
   the auto discount or picked a different policy by hand, the **next** `SendOrder` re-evaluated
   auto policies and overwrote `DiscountPolicyId` again.
3. **FE could not switch policies** — `CashPaymentScreen.handleSelectPolicy` called
   `applyDiscountPolicy` directly when changing to a different policy, but the backend rejects
   apply while a discount is already attached (`Discount.AlreadyApplied`), so switching failed.

## 2. Decision

**Lock only on manual apply; remove unlocks (revised 2026-07-05).** The `IsDiscountManual` lock
exists for one purpose: protect a policy the cashier *chose by hand* from being overwritten by
auto-apply. Therefore:

- **Manual apply** (`ApplyDiscountPolicy`) sets `IsDiscountManual = true` — auto never overrides the
  cashier's chosen policy.
- **Remove** (`RemoveDiscount`) sets `IsDiscountManual = false` — it only clears the discount and
  **unlocks** the ticket, so the next `SendOrder` is free to auto-apply a qualifying policy again.
- **Auto-apply** never sets the flag and is skipped while the flag is `true`.

Rationale: an earlier version locked on *both* apply and remove ("manual wins forever"). In
practice that was counter-intuitive — after a cashier removed a discount, a qualifying ticket would
never get an auto discount again even though nothing was applied by hand. Locking only on the
positive choice (apply) matches the cashier's mental model: "an empty discount slot should auto-fill."

**Switching policy is a 2-step Remove → Apply** (keep the `AlreadyApplied` guard; the FE
orchestrates remove-then-apply — the final apply re-locks). **The cashier can manually apply any
active policy, including `IsAutoApply = true` ones** — the OMS payment-screen list is NOT filtered by
apply mode (`ApplyDiscountPolicy` only requires `IsActive`).

Alternatives considered and rejected:
- *Manual wins forever* (remove also locks): kept a qualifying ticket discount-free, but auto never
  returned after a remove — rejected as counter-intuitive (see above).
- *`DiscountSource` enum (NONE/AUTO/MANUAL)*: richer audit, but over-engineered for v1. A single
  boolean captures the required behavior. (YAGNI.)
- *1-step Apply = Replace* (drop the `AlreadyApplied` guard): smoother UX but changes the
  established endpoint contract and its test. Deferred.
- *Keeping a "no discount" ticket permanently* (auto suppressed after remove): dropped; if a cashier
  wants no discount on a qualifying ticket they re-remove, or a dedicated "no discount" toggle is a
  v2 concern.

## 3. Schema

New column on `Ticket`:

| Field | Type | Default | Meaning |
|---|---|---|---|
| `IsDiscountManual` | bool | `false` | True once the cashier applied/removed a discount by hand. Locks the ticket against auto-apply. |

- Entity: `src/Rpom.Domain/Sales/Ticket.cs`.
- EF config: `TicketConfiguration.cs` — `HasDefaultValue(false)`.
- Migration: `20260705045455_AddIsDiscountManualToTicket` — additive, `NOT NULL DEFAULT false`.
  Existing rows become `false` (treated as auto/unlocked), which is correct.

Set **only** by `ApplyDiscountPolicy` (→ true) and `RemoveDiscount` (→ false). Never set by
auto-apply or by `TicketRecomputeService` (a recompute that clears the discount because the subtotal
fell below threshold must NOT masquerade as a manual choice, nor unlock the ticket).

## 4. Behavior

| Step | Action | `DiscountPolicyId` | `IsDiscountManual` |
|---|---|---|---|
| 1 | SendOrder (first) | auto policy (if match) | `false` |
| 2 | Cashier removes | `null` | **`false`** (unlocked) |
| 3 | SendOrder (again) | auto policy re-attaches (if qualifies) | `false` |
| 4 | Cashier applies policy X by hand | X | **`true`** (locked) |
| 5 | SendOrder (again) | X (unchanged — auto skipped) | `true` |
| 6 | Cashier removes X | `null` | `false` (unlocked again) |

Consequences:
- After a **remove**, auto-apply is free to re-attach on the next send — an empty discount slot
  auto-fills.
- A manually **applied** policy is protected: auto-apply is skipped while the flag is `true`.
- While `IsDiscountManual = false`, auto-apply may also change its own choice between sends (e.g. a
  bigger bill qualifies for a better auto policy).

## 5. Changes

**Backend**
- `SendOrder.cs` `TryAutoApplyDiscountAsync`: load `IsDiscountManual`; `return false` early if true.
- `ApplyDiscountPolicy.cs`: set `IsDiscountManual = true` when attaching. `AlreadyApplied` guard kept.
- `RemoveDiscount.cs`: set `IsDiscountManual = false` on the real-remove path (unlock).

**Frontend (OMS)**
- `CashPaymentScreen.tsx` `handleSelectPolicy`: switching from an existing discount to another
  (`selectedPolicyId != null`) calls `removeDiscount` first, then `applyDiscountPolicy`.
- `CashPaymentScreen.tsx` policy load: dropped the `!isAutoApply` filter — the list shows **all**
  active policies so any policy (incl. auto) can be (re-)applied by hand.
- `PaymentVoucherSection.tsx`: explicit **"Gỡ"** button on the applied-policy banner (removes the
  current discount — works for auto- and manually-applied policies alike); empty-state text updated.

**Tests** (`DiscountIntegrationTests.cs`)
- `Apply_SetsIsDiscountManual`
- `SendOrder_AutoApplies_WhenNoManualIntervention`
- `Remove_UnlocksTicket_SoAutoReappliesOnNextSend`
- `SendOrder_AfterManualApply_DoesNotOverrideWithAuto`
- Auto-apply policy seeded via a per-test helper (`SeedAutoPolicyAsync`), not the shared seed, so
  the existing manual-apply tests keep their auto-free ticket state.

## 6. Known scope boundaries

- **Idempotent remove is not a lock.** `RemoveDiscount`'s early-return path (no discount present)
  does not set the flag — a "preemptive no-discount" click before any discount exists is not
  captured. The FE only calls `removeDiscount` when a discount is applied, so this is not hit in
  practice.
- No `DiscountSource` history/audit beyond the existing `APPLY_DISCOUNT` / `REMOVE_DISCOUNT`
  AuditLog rows; the flag is state, not history.
