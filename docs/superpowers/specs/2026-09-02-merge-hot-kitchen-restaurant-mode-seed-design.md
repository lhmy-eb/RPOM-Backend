# Merge Hot-Kitchen Presentation Seed and Default to Restaurant Mode

## Goal

The production presentation seed must create one hot kitchen instead of separating normal operations and the historical ATC demo. A fresh presentation reset must also select Restaurant ticket/table mode.

## Approved behavior

- Seed exactly two kitchen stations: `BN` (`Bếp Nóng`) and `BL` (`Bếp Lạnh`).
- Remove `BN2` (`Bếp Nóng 2`) from the presentation catalog.
- Route every sellable item currently assigned to `BN2` to `BN`.
- Keep all drinks, cold dishes, and desserts currently assigned to `BL` unchanged.
- Keep the Set Menu container without a kitchen station; its children retain their own routing.
- Keep ATC runtime functionality and optional SQL scripts out of this change. Presentation validation must no longer reserve `BN` exclusively for the nine historical ATC items.
- Keep report-history generation free of `Order` and `OrderItem` rows, but validate its five operational items against the unified `BN` station.
- During presentation baseline seeding, set `ticket.allow_multiple_open_per_table` to `false`, which selects Restaurant mode. Do this inside the baseline transaction so a failed seed cannot leave a partial mode change.
- Essential seeding remains unchanged: a non-presentation installation still defaults to Quick Service.

## Implementation boundaries

`PresentationSeedCatalog` remains the single source of station and item-routing data. `PresentationRestaurantSeeder` and `PresentationMenuSeeder` continue consuming that catalog without special cases.

`PresentationValidationSeeder` will verify the unified routing contract rather than the former ATC isolation contract. `PresentationReportHistorySeeder` will require its operational items at `BN`. `PresentationBaselineSeeder` will update the existing essential configuration row to Restaurant mode before committing the presentation baseline.

## Tests

- Catalog contract: station codes are exactly `BN` and `BL`; no sellable item references `BN2`.
- Routing contract: every hot item is at `BN`; all seeded drink items remain at `BL`; the Set Menu container remains unassigned.
- Integration contract: a fresh presentation baseline finishes with Restaurant mode (`ticket.allow_multiple_open_per_table=false`).
- Report-history seeding still produces 62 tickets over 31 dates with the unified station.
- Existing optional ATC SQL tests may remain only if they continue to pass without requiring `BN` exclusivity.

## Deployment consequence

The presentation seed is create-or-verify and does not rewrite an existing restaurant. After the backend change is deployed, the production PostgreSQL volume must be reset once for the merged station topology and Restaurant mode to take effect.
