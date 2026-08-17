# Home-Server Demo Database Reset Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make the ATC seed runnable on a fresh presentation database and provide a safe, exact home-server reset runbook for the complete defence-demo dataset.

**Architecture:** The API remains the migration and seed orchestrator. The SQL seed owns a marker-scoped technical Ticket/Order context instead of borrowing arbitrary operational data, while the runbook deletes only the Compose-managed Postgres volume and preserves Seq and production secrets.

**Tech Stack:** Bash commands, Docker Compose, PostgreSQL 17/psql, .NET 10, EF Core, xUnit, Testcontainers.

## Global Constraints

- Keep `Seed__Demo=false` in Production.
- Never use `docker compose down -v` in the reset procedure.
- Never print or commit values from `/etc/rpom/prod.env` or the private `db-config.sql`.
- Never remove a volume unless both Compose labels match the expected Postgres volume.
- Do not run `atc_demo_20orders.sql` or `seed-ai-lock-suggestion-data.sql` for the official defence demo.
- Do not execute the destructive server reset as part of this implementation.

---

### Task 1: Prove the ATC seed fails on a fresh presentation database

**Files:**
- Create: `tests/Rpom.Application.Tests/Seeding/AtcDemoSqlScriptTests.cs`
- Test: `scripts/atc_demo_seed.sql`

**Interfaces:**
- Consumes: `SeedTestHost.StartAsync(withPresentationBaseline: true, withPresentationReportHistory: true)` and `ApplicationDbContext`.
- Produces: a regression test that executes the real psql script through Npgsql after removing psql-only meta-command lines.

- [x] Add `AtcDemoSeed_RunsOnFreshPresentationDatabaseAndIsIdempotent`.
- [x] Execute the real script against a fresh Testcontainers database.
- [x] Assert 63 marked history rows, nine distinct items, one marked context ticket/order and stable counts after a rerun.
- [x] Run the test and confirm it fails because the old script requires a pre-existing `order_items` row.

### Task 2: Make the ATC seed self-contained

**Files:**
- Modify: `scripts/atc_demo_seed.sql`

**Interfaces:**
- Consumes: presentation counters, tables, shifts, staff, UOMs and report-history drawer sessions.
- Produces: one `__ATC_SEED_CONTEXT__` cancelled ticket, one terminal order and 63 `__ATC_SEED__` completed order items.

- [x] Replace the arbitrary-order-item preflight with explicit presentation dependency checks.
- [x] Delete only the prior marker-owned context in child-to-parent order.
- [x] Insert the technical ticket and order from resolved presentation identities.
- [x] Generate history rows from the marked order while resolving each item's own base UOM.
- [x] Keep the existing 63-row/nine-item invariant report.
- [x] Run the focused regression test and confirm it passes twice.

### Task 3: Document the exact production reset

**Files:**
- Create: `docs/operations/home-server-demo-database-reset.md`
- Modify: `CHANGES.md`

**Interfaces:**
- Consumes: `compose.prod.yaml`, `/etc/rpom/prod.env`, the API startup seed order and the two official ATC scripts.
- Produces: copy-paste commands with preflight, destructive confirmation, seed, configuration and verification phases.

- [x] Document the `main` deployment prerequisite and current branch check.
- [x] Resolve the Postgres volume through Compose labels before removal.
- [x] Stop API/Postgres, remove only the Postgres container and exact volume, then recreate Postgres.
- [x] Enable both presentation flags, start API, verify logs and health, then disable the flags and recreate API.
- [x] Apply private config through stdin without echoing secrets.
- [x] Run `atc_demo_seed.sql` and `atc_demo_scenario.sql` with `ON_ERROR_STOP`.
- [x] Add SQL verification queries and expected invariant values.
- [x] Add recovery guidance for failures before and after volume deletion.

### Task 4: Verify the complete change

**Files:**
- Test: `tests/Rpom.Application.Tests/Seeding/AtcDemoSqlScriptTests.cs`
- Verify: `scripts/atc_demo_seed.sql`
- Verify: `docs/operations/home-server-demo-database-reset.md`

**Interfaces:**
- Consumes: all previous tasks.
- Produces: fresh evidence that the script works on the same fresh seed topology used by production.

- [x] Run the focused ATC SQL regression test.
- [x] Run the existing presentation baseline and report-history seeding tests.
- [x] Run `git diff --check`.
- [x] Review the runbook to confirm no secret values and no command that deletes Seq.
