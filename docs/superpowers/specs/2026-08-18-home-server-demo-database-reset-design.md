# Home-Server Demo Database Reset Design

## Goal

Rebuild the production Postgres database as the complete defence-demo dataset without deleting Seq logs or changing long-lived production secrets.

## Safety boundary

- The reset removes only the Compose-managed Postgres container and the volume labelled `com.docker.compose.project=rpom-prod` and `com.docker.compose.volume=rpom-prod-postgres-data`.
- It never uses `docker compose down -v`, because that would also delete `rpom-prod-seq-data`.
- `/etc/rpom/prod.env`, Seq data, Cloudflare configuration and frontend deployments remain unchanged.
- `Seed__Demo` stays `false` in Production.
- The runbook requires an explicit operator confirmation immediately before volume removal.
- This repository provides and verifies the procedure; it does not execute the destructive reset automatically.

## Seed pipeline

The API startup is the seed entry point; there is no HTTP seed endpoint. On the first boot against the empty Postgres volume it performs, in order:

1. EF Core migrations.
2. Essential catalog, account, lookup and configuration seeders.
3. `PresentationBaselineSeeder` when `Seed__PresentationBaseline=true`.
4. `PresentationReportHistorySeeder` when `Seed__PresentationReportHistory=true`.

After both presentation completion messages appear, the two one-time flags are turned off and the API is force-recreated. Non-seedable Azure OpenAI and MInvoice configuration is then applied through the existing private `db-config.sql` file.

## ATC history context

`PresentationReportHistorySeeder` intentionally creates no `Order` or `OrderItem`. The previous `atc_demo_seed.sql` therefore failed on a fresh presentation database because it copied identifiers from an arbitrary pre-existing order item.

The ATC script will instead own one technical context identified by:

- ticket code and notes: `__ATC_SEED_CONTEXT__`;
- order notes: `__ATC_SEED_CONTEXT__`;
- history line notes: `__ATC_SEED__`.

The context is a zero-value cancelled ticket and a terminal `DONE` order attached to the latest seeded drawer at `Quầy Trung Tâm`. It has no invoice, payment or ticket-item summary, so it contributes no revenue and never appears in the KDS queue. A rerun deletes and recreates only records bearing these markers.

## Official demo scripts

After API startup seeding and private configuration, the official five-flow demo uses only:

1. `scripts/atc_demo_seed.sql` for 63 completed timing samples across nine curated BN items.
2. `scripts/atc_demo_scenario.sql` for the five marked open tickets and nine pending BN lines.

`scripts/atc_demo_20orders.sql` is an alternative stress scenario and is excluded. `scripts/seed-ai-lock-suggestion-data.sql` rewrites BOM/stock data and is also excluded.

## Verification contract

The reset is accepted only when:

- API health returns HTTP 200;
- API logs contain both presentation completion messages;
- report history contains 62 `RPT-202607-*` tickets across 31 dates;
- ATC history contains 63 `__ATC_SEED__` rows across nine items;
- the ATC scenario contains nine pending BN rows across nine items, including exactly one rushed row;
- no active unmarked BN detail rows exist;
- both presentation flags and `Seed__Demo` are `false` after seeding.

## Deployment prerequisite

Production deploys only from `main`. Any approved `Long` changes required for the demo must be merged into `main` before the reset so that the API image and migrations used to build the new database match the intended demo code.
