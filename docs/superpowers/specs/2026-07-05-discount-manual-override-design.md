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

**Manual wins for the ticket's lifetime.** Once the cashier manually intervenes on a ticket's
discount — applies a policy by hand **or** removes one — auto-apply must never touch that ticket
again.

**Switching policy is a 2-step Remove → Apply** (keep the `AlreadyApplied` guard; the FE
orchestrates remove-then-apply).

Alternatives considered and rejected:
- *Auto only when slot empty* (guard on `DiscountPolicyId is null`): simpler, but a cashier who
  removes to mean "no discount" would still get auto re-applied on the next send.
- *`DiscountSource` enum (NONE/AUTO/MANUAL)*: richer audit, but over-engineered for v1. A single
  boolean captures the required behavior. (YAGNI.)
- *1-step Apply = Replace* (drop the `AlreadyApplied` guard): smoother UX but changes the
  established endpoint contract and its test. Deferred.

## 3. Schema

New column on `Ticket`:

| Field | Type | Default | Meaning |
|---|---|---|---|
| `IsDiscountManual` | bool | `false` | True once the cashier applied/removed a discount by hand. Locks the ticket against auto-apply. |

- Entity: `src/Rpom.Domain/Sales/Ticket.cs`.
- EF config: `TicketConfiguration.cs` — `HasDefaultValue(false)`.
- Migration: `20260705045455_AddIsDiscountManualToTicket` — additive, `NOT NULL DEFAULT false`.
  Existing rows become `false` (treated as auto/unlocked), which is correct.

Set **only** by `ApplyDiscountPolicy` and `RemoveDiscount`. Never set by auto-apply or by
`TicketRecomputeService` (a recompute that clears the discount because the subtotal fell below
threshold must NOT masquerade as a manual choice).

## 4. Behavior

| Step | Action | `DiscountPolicyId` | `IsDiscountManual` |
|---|---|---|---|
| 1 | SendOrder (first) | auto policy (if match) | `false` |
| 2 | Cashier removes | `null` | **`true`** |
| 3 | Cashier applies policy X | X | `true` |
| 4 | SendOrder (again) | X (unchanged — auto skipped) | `true` |

Consequences:
- A cashier who only **removes** (no re-apply) keeps a no-discount ticket; auto never re-attaches.
- While `IsDiscountManual = false`, auto-apply is still free to change its own choice between sends
  (e.g. a bigger bill qualifies for a better auto policy).

## 5. Changes

**Backend**
- `SendOrder.cs` `TryAutoApplyDiscountAsync`: load `IsDiscountManual`; `return false` early if true.
- `ApplyDiscountPolicy.cs`: set `IsDiscountManual = true` when attaching. `AlreadyApplied` guard kept.
- `RemoveDiscount.cs`: set `IsDiscountManual = true` on the real-remove path.

**Frontend (OMS `CashPaymentScreen.tsx`)**
- `handleSelectPolicy`: when switching from an existing discount to another
  (`selectedPolicyId != null`), call `removeDiscount` first, then `applyDiscountPolicy`.

**Tests** (`DiscountIntegrationTests.cs`)
- `Apply_SetsIsDiscountManual`
- `SendOrder_AutoApplies_WhenNoManualIntervention`
- `SendOrder_AfterManualRemove_DoesNotReapplyAuto`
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
