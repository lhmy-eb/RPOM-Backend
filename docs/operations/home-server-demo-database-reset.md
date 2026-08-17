# Home-Server Defence-Demo Database Reset

This runbook rebuilds the complete RPOM defence-demo database on the production home server. It intentionally destroys the existing Postgres data and preserves the Seq volume, `/etc/rpom/prod.env`, tunnel configuration and frontend deployments.

The operator has explicitly chosen not to retain a database backup. After the Postgres volume is removed, the old data cannot be recovered through this procedure.

## Resulting dataset

The completed reset contains:

- essential access, account, lookup and configuration catalogs;
- the presentation restaurant baseline: two counters, four areas, 23 tables, three kitchen stations, menu, pricing, BOM and opening stock;
- the fixed July 2026 report history: 31 dates and 62 closed tickets;
- 63 completed ATC timing samples across nine curated `BN` dishes;
- the marked KDS scenario: five open tickets and nine pending `BN` lines, including one rushed line.

It does not run the alternative 20-order stress scenario or the legacy AI-lock stock/BOM rewrite.

## 1. Deploy the intended code first

Production deploys only from `main`. Merge the approved `Long` changes into `main` and wait for the `Deploy` GitHub Actions workflow to pass before resetting the database.

On the home server, enter the Actions checkout used by the deployment and verify that it is exactly current `origin/main`:

```bash
cd "$HOME/actions-runner/_work/RPOM-Backend/RPOM-Backend"
git fetch origin main
test "$(git rev-parse HEAD)" = "$(git rev-parse origin/main)"
test -f scripts/atc_demo_seed.sql
grep -q '__ATC_SEED_CONTEXT__' scripts/atc_demo_seed.sql
```

Every command below is run from that backend checkout unless stated otherwise.
Keep sections 2–10 in the same shell session so the task-specific variables and `rpom_wait_for_api` helper remain available.

## 2. Preflight the Compose project and seed flags

```bash
set -Eeuo pipefail

export RPOM_ENV_FILE=/etc/rpom/prod.env
export RPOM_COMPOSE_FILE=compose.prod.yaml

rpom_wait_for_api() {
  local RPOM_API_READY=false
  for RPOM_HEALTH_ATTEMPT in $(seq 1 90); do
    if curl -fsS http://127.0.0.1:8080/health >/dev/null; then
      RPOM_API_READY=true
      break
    fi
    sleep 2
  done
  test "$RPOM_API_READY" = true
}

docker compose --env-file "$RPOM_ENV_FILE" -f "$RPOM_COMPOSE_FILE" config >/dev/null
test "$(grep -Ec '^Seed__(Demo|PresentationBaseline|PresentationReportHistory)=' "$RPOM_ENV_FILE")" -eq 3
grep -E '^Seed__(Demo|PresentationBaseline|PresentationReportHistory)=' "$RPOM_ENV_FILE"
test "$(grep -Ec '^Seed__(Demo|PresentationBaseline|PresentationReportHistory)=false$' "$RPOM_ENV_FILE")" -eq 3
docker compose --env-file "$RPOM_ENV_FILE" -f "$RPOM_COMPOSE_FILE" ps
```

The initial values must be:

```text
Seed__Demo=false
Seed__PresentationBaseline=false
Seed__PresentationReportHistory=false
```

Resolve the volumes by Compose labels. There must be exactly one Postgres volume and one Seq volume:

```bash
mapfile -t RPOM_PG_VOLUMES < <(
  docker volume ls \
    --filter label=com.docker.compose.project=rpom-prod \
    --filter label=com.docker.compose.volume=rpom-prod-postgres-data \
    --format '{{.Name}}'
)
mapfile -t RPOM_SEQ_VOLUMES < <(
  docker volume ls \
    --filter label=com.docker.compose.project=rpom-prod \
    --filter label=com.docker.compose.volume=rpom-prod-seq-data \
    --format '{{.Name}}'
)

test "${#RPOM_PG_VOLUMES[@]}" -eq 1
test "${#RPOM_SEQ_VOLUMES[@]}" -eq 1

export RPOM_PG_VOLUME="${RPOM_PG_VOLUMES[0]}"
export RPOM_SEQ_VOLUME="${RPOM_SEQ_VOLUMES[0]}"

docker volume inspect "$RPOM_PG_VOLUME" \
  --format 'postgres={{.Name}} project={{index .Labels "com.docker.compose.project"}} volume={{index .Labels "com.docker.compose.volume"}}'
docker volume inspect "$RPOM_SEQ_VOLUME" \
  --format 'seq={{.Name}} project={{index .Labels "com.docker.compose.project"}} volume={{index .Labels "com.docker.compose.volume"}}'
```

Expected labels:

```text
project=rpom-prod volume=rpom-prod-postgres-data
project=rpom-prod volume=rpom-prod-seq-data
```

Do not continue if a count or label differs.

## 3. Enable one-time presentation seeding

Keep the forbidden Production demo seeder off and enable only the two presentation seeders:

```bash
sudo sed -i 's/^Seed__Demo=.*/Seed__Demo=false/' "$RPOM_ENV_FILE"
sudo sed -i 's/^Seed__PresentationBaseline=.*/Seed__PresentationBaseline=true/' "$RPOM_ENV_FILE"
sudo sed -i 's/^Seed__PresentationReportHistory=.*/Seed__PresentationReportHistory=true/' "$RPOM_ENV_FILE"

grep -E '^Seed__(Demo|PresentationBaseline|PresentationReportHistory)=' "$RPOM_ENV_FILE"
test "$(grep -Ec '^Seed__Demo=false$|^Seed__PresentationBaseline=true$|^Seed__PresentationReportHistory=true$' "$RPOM_ENV_FILE")" -eq 3
```

Do not proceed unless the output is exactly:

```text
Seed__Demo=false
Seed__PresentationBaseline=true
Seed__PresentationReportHistory=true
```

## 4. Remove only Postgres

This is the destructive boundary. It does not stop or remove Seq.

```bash
read -r -p "Type DELETE-RPOM-POSTGRES to remove $RPOM_PG_VOLUME: " RPOM_RESET_CONFIRM
test "$RPOM_RESET_CONFIRM" = 'DELETE-RPOM-POSTGRES'

docker compose --env-file "$RPOM_ENV_FILE" -f "$RPOM_COMPOSE_FILE" stop api postgres
docker compose --env-file "$RPOM_ENV_FILE" -f "$RPOM_COMPOSE_FILE" rm -f postgres
docker volume rm "$RPOM_PG_VOLUME"
```

Confirm that the Postgres volume is gone and the Seq volume remains:

```bash
test -z "$(docker volume ls \
  --filter label=com.docker.compose.project=rpom-prod \
  --filter label=com.docker.compose.volume=rpom-prod-postgres-data \
  --format '{{.Name}}')"
docker volume inspect "$RPOM_SEQ_VOLUME" >/dev/null
```

Never substitute `docker compose down -v`; that command also removes the Seq volume.

## 5. Recreate Postgres and seed through API startup

```bash
docker compose --env-file "$RPOM_ENV_FILE" -f "$RPOM_COMPOSE_FILE" up -d postgres
docker compose --env-file "$RPOM_ENV_FILE" -f "$RPOM_COMPOSE_FILE" up -d --build api
```

The API does not expose an HTTP seed endpoint. Before it begins serving requests, startup runs EF migrations, essential seeders, the presentation baseline and report history.

Wait up to three minutes for startup to finish:

```bash
rpom_wait_for_api
```

Verify both completion messages before turning the flags off:

```bash
docker compose --env-file "$RPOM_ENV_FILE" -f "$RPOM_COMPOSE_FILE" logs --since=10m api \
  | grep -F 'Presentation baseline seed completed.'
docker compose --env-file "$RPOM_ENV_FILE" -f "$RPOM_COMPOSE_FILE" logs --since=10m api \
  | grep -F 'Presentation July 2026 report history seeded: 31 days, 62 tickets.'
```

If health or either log check fails, stop here and follow the failure section. Do not run ATC scripts against a partial seed.

## 6. Disable one-time seed flags immediately

```bash
sudo sed -i 's/^Seed__Demo=.*/Seed__Demo=false/' "$RPOM_ENV_FILE"
sudo sed -i 's/^Seed__PresentationBaseline=.*/Seed__PresentationBaseline=false/' "$RPOM_ENV_FILE"
sudo sed -i 's/^Seed__PresentationReportHistory=.*/Seed__PresentationReportHistory=false/' "$RPOM_ENV_FILE"

grep -E '^Seed__(Demo|PresentationBaseline|PresentationReportHistory)=' "$RPOM_ENV_FILE"
test "$(grep -Ec '^Seed__(Demo|PresentationBaseline|PresentationReportHistory)=false$' "$RPOM_ENV_FILE")" -eq 3
docker compose --env-file "$RPOM_ENV_FILE" -f "$RPOM_COMPOSE_FILE" up -d --force-recreate api
rpom_wait_for_api
```

All three flags must now read `false`.

## 7. Apply private third-party configuration

`db-config.sql` is intentionally outside the backend repository because it contains credentials. From the project workspace on the trusted operator machine, stream it over SSH without copying it into the server checkout or printing its contents:

```bash
set -Eeuo pipefail

cd /Users/tuyetlangsa/CapstoneProject
test -n "${RPOM_HOME_SERVER_SSH:-}"
ssh "$RPOM_HOME_SERVER_SSH" \
  'docker exec -i rpom-prod-postgres psql -U postgres -d rpom -v ON_ERROR_STOP=1' \
  < deploy-config/local/db-config.sql
```

Return to the home-server shell, restart API configuration caches and verify health:

```bash
docker compose --env-file "$RPOM_ENV_FILE" -f "$RPOM_COMPOSE_FILE" restart api
rpom_wait_for_api
```

## 8. Seed ATC history and the official KDS scenario

The fixed ATC history script owns its technical context and no longer requires a sacrificial order created through UI/API.

```bash
docker exec -i rpom-prod-postgres \
  psql -U postgres -d rpom -v ON_ERROR_STOP=1 \
  < scripts/atc_demo_seed.sql

docker exec -i rpom-prod-postgres \
  psql -U postgres -d rpom -v ON_ERROR_STOP=1 \
  < scripts/atc_demo_scenario.sql

docker compose --env-file "$RPOM_ENV_FILE" -f "$RPOM_COMPOSE_FILE" restart api
rpom_wait_for_api
```

Both scripts print their invariant reports. Required results are:

- ATC history: `history_rows=63`, `items_covered=9`, `invariant=PASS`;
- KDS scenario: `pending_rows=9`, `distinct_items=9`, `rushed_rows=1`, `invariant=PASS`;
- unmarked active BN details: `unmarked_active_bn_details=0`, `invariant=PASS`.

Do not run either of these scripts for the official five-flow demo:

```text
scripts/atc_demo_20orders.sql
scripts/seed-ai-lock-suggestion-data.sql
```

## 9. Final database verification

```bash
docker exec -i rpom-prod-postgres psql -U postgres -d rpom -v ON_ERROR_STOP=1 <<'SQL'
SELECT 'migrations' AS metric, count(*)::text AS value
FROM "__EFMigrationsHistory";

SELECT 'presentation_report_tickets', count(*)::text
FROM tickets
WHERE code LIKE 'RPT-202607-%';

SELECT 'presentation_report_dates', count(DISTINCT closed_at::date)::text
FROM ticket_invoices
WHERE ticket_code LIKE 'RPT-202607-%';

SELECT 'atc_history_rows', count(*)::text
FROM order_items
WHERE notes = '__ATC_SEED__';

SELECT 'atc_history_items', count(DISTINCT item_id)::text
FROM order_items
WHERE notes = '__ATC_SEED__';

SELECT 'atc_context_tickets', count(*)::text
FROM tickets
WHERE notes = '__ATC_SEED_CONTEXT__';

SELECT 'atc_pending_rows', count(*)::text
FROM order_items oi
JOIN tickets tk ON tk.id = oi.ticket_id
JOIN kitchen_stations ks ON ks.id = oi.kitchen_station_id
WHERE tk.notes = '__ATC_KDS__'
  AND ks.code = 'BN'
  AND oi.status = 'PENDING';

SELECT 'atc_pending_items', count(DISTINCT oi.item_id)::text
FROM order_items oi
JOIN tickets tk ON tk.id = oi.ticket_id
JOIN kitchen_stations ks ON ks.id = oi.kitchen_station_id
WHERE tk.notes = '__ATC_KDS__'
  AND ks.code = 'BN'
  AND oi.status = 'PENDING';

SELECT 'atc_rushed_rows', count(*)::text
FROM order_items oi
JOIN tickets tk ON tk.id = oi.ticket_id
WHERE tk.notes = '__ATC_KDS__'
  AND oi.status = 'PENDING'
  AND oi.is_rushed;
SQL
```

Expected values, in order:

- `migrations`: non-zero;
- `presentation_report_tickets`: `62`;
- `presentation_report_dates`: `31`;
- `atc_history_rows`: `63`;
- `atc_history_items`: `9`;
- `atc_context_tickets`: `1`;
- `atc_pending_rows`: `9`;
- `atc_pending_items`: `9`;
- `atc_rushed_rows`: `1`.

Finally verify runtime and preserved Seq state:

```bash
docker compose --env-file "$RPOM_ENV_FILE" -f "$RPOM_COMPOSE_FILE" ps
curl -fsS https://rpomapi.tuyetlangsa.com/health >/dev/null
docker volume inspect "$RPOM_SEQ_VOLUME" >/dev/null
grep -E '^Seed__(Demo|PresentationBaseline|PresentationReportHistory)=false$' "$RPOM_ENV_FILE" \
  | wc -l \
  | grep -qx '3'
```

## 10. UI preparation immediately before the defence

The database is now at the shared presentation baseline. Complete the live-state preparation from the official five-flow runbook:

1. Enter the two seeded POS device tokens in the intended browser profiles.
2. Prepare the `T04` return-dish ticket through OMS/KDS and leave it open with the original dish in `DONE`.
3. Leave both cashier profiles at `Vào ca` with no open drawer.
4. Open `BN` on the ATC kitchen profile and verify the marked queue without processing it.
5. Confirm July reports return 31 dates and 62 tickets.

## Failure handling

### Before volume removal

Abort without data loss. Restore all three seed flags to `false` and recreate API if it was stopped.

### After volume removal, before successful seed

The old database is unrecoverable because no backup was requested. Keep both presentation flags `true`, inspect:

```bash
docker compose --env-file "$RPOM_ENV_FILE" -f "$RPOM_COMPOSE_FILE" ps
docker compose --env-file "$RPOM_ENV_FILE" -f "$RPOM_COMPOSE_FILE" logs api --tail=300
docker compose --env-file "$RPOM_ENV_FILE" -f "$RPOM_COMPOSE_FILE" logs postgres --tail=200
```

Correct the startup error and rerun:

```bash
docker compose --env-file "$RPOM_ENV_FILE" -f "$RPOM_COMPOSE_FILE" up -d --build api
```

The baseline and report-history seeders are marker/idempotency guarded. Do not disable their flags until health and both completion log checks pass.

### ATC script failure

Both ATC scripts use transactions and `ON_ERROR_STOP`. Fix the reported precondition and rerun the failed script. Their marker-scoped cleanup makes reruns deterministic.
