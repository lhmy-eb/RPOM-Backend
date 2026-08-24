# Print Line VAT and Discount Design

**Date:** 2026-08-24

## Goal

Expose the existing per-line discount and VAT breakdown through `GET /api/print/data` so the Windows Print Service can render separate `Giảm` and `VAT` columns on provisional and final receipts.

## Scope

- Extend the existing `GetPrintData.ItemLine` response additively.
- Populate the new fields for `TAM_TINH` from live `TicketItemSum` rows.
- Populate the new fields for `KET_THUC` from immutable `TicketInvoiceLine` snapshot rows.
- Keep all new fields zero for `BEP` and `KIEM_MON`, which must not expose monetary information.
- Update automated tests and printing documentation.
- Provide a handoff prompt for updating the separate Windows Print Service model and `.repx` receipt templates.

No endpoint, database schema, migration, print queue behavior, ticket closing behavior, or payment behavior changes are in scope.

## API Contract

`GET /api/print/data` keeps its current route and response envelope. Five non-null decimal properties are added to every `items[]` element:

```json
{
  "itemName": "Bia Saigon",
  "quantity": 3,
  "uomCode": "cai",
  "unitPrice": 50000,
  "totalAmount": 166420,
  "discountAmount": 5000,
  "lineDiscountPercent": 0,
  "ticketDiscountPercent": 3.333333,
  "vatPercent": 10,
  "vatAmount": 14220,
  "displayOrder": 1,
  "setMenuName": null,
  "notes": null
}
```

Field semantics:

| Field | Meaning |
|---|---|
| `discountAmount` | Total discount amount allocated to the aggregated item line. It includes line-level and ticket-level discount amounts; under the one-level discount rule, only the winning discount contributes. |
| `lineDiscountPercent` | Effective line-level discount percentage for the line bucket. |
| `ticketDiscountPercent` | Effective ticket-level discount percentage for the line bucket. |
| `vatPercent` | Item VAT percentage snapshotted on the line. This is the percentage displayed in the receipt's `VAT` column. |
| `vatAmount` | Total VAT amount allocated to the line, including item VAT and any VAT on the line's service charge. It is returned for auditability and future template changes but is not the default `VAT` column display. |

The new fields are additive, so existing Print Service consumers that ignore unknown JSON properties remain compatible.

## Data Mapping

### `TAM_TINH`

The provisional receipt continues to read live `TicketItemSum` rows:

| API field | Source |
|---|---|
| `discountAmount` | `TicketItemSum.TotalDiscount` |
| `lineDiscountPercent` | `TicketItemSum.LineDiscountPercent` |
| `ticketDiscountPercent` | `TicketItemSum.TicketDiscountPercent` |
| `vatPercent` | `TicketItemSum.VatPercent` |
| `vatAmount` | `TicketItemSum.TotalVat` |

### `KET_THUC`

The final receipt continues to read immutable close-time `TicketInvoiceLine` rows so reprints never depend on live ticket data:

| API field | Source |
|---|---|
| `discountAmount` | `TicketInvoiceLine.TotalDiscount` |
| `lineDiscountPercent` | `TicketInvoiceLine.LineDiscountPercent` |
| `ticketDiscountPercent` | `TicketInvoiceLine.TicketDiscountPercent` |
| `vatPercent` | `TicketInvoiceLine.VatPercent` |
| `vatAmount` | `TicketInvoiceLine.VatAmount` |

### `BEP` and `KIEM_MON`

All five fields are returned as `0`. These print types keep their existing no-money behavior and do not use receipt VAT or discount columns.

## Pricing and Display Rules

The Print Service must not recompute any pricing value. Backend values are authoritative.

- Item VAT is calculated on the item amount after discount.
- VAT on service charge is calculated separately by the backend and included in `vatAmount`.
- The receipt item columns are ordered as: `Món | SL | Đơn giá | Giảm | VAT | Thành tiền`.
- `Giảm` binds to `discountAmount` and uses VND formatting with no currency suffix inside the cell.
- `VAT` binds to `vatPercent` and renders as a percentage, for example `10%`.
- Zero discount renders as `0`; zero VAT renders as `0%`.
- The existing ticket-level discount and VAT summary rows remain unchanged.

## Error Handling and Compatibility

- Existing invalid print type and entity-not-found behavior remains unchanged.
- No fields are nullable, preventing template expression errors caused by missing numeric values.
- The API returns explicit zeroes for non-bill print types.
- Existing field names and meanings are unchanged.

## Testing

Application integration tests will prove:

1. `TAM_TINH` maps all five new properties from `TicketItemSum`.
2. `KET_THUC` maps all five new properties from `TicketInvoiceLine`, not the live `TicketItemSum` row.
3. `BEP` and `KIEM_MON` return zero for all new properties and preserve their no-money contracts.
4. Existing `BEP`, entity-not-found, ticket header, payment, and snapshot behavior remains covered by the current test suite.

## Documentation and Print Service Handoff

The implementation updates the backend changelog and the project printing feature document. The final handoff includes a copy-ready prompt instructing the Print Service agent to:

- extend its `ItemLine`/print payload model with the five JSON properties;
- update payload parsing tests;
- add separate `Giảm` and `VAT` columns to both `TAM_TINH` and `KET_THUC` `.repx` templates;
- preserve kitchen and item-check templates;
- bind values directly without recalculation;
- verify formatting, narrow paper width, totals, overflow, and receipt rendering tests.
