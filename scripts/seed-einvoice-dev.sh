#!/usr/bin/env bash
# Load MInvoice e-invoice credentials into a LOCAL DEV database.
#
# Why this exists: the live e-invoice tests read their credentials from the dev database's
# config_values table (see LiveEInvoiceIntegrationTests), and ConfigValueSeeder deliberately
# seeds those keys empty so no secret ever lands in git. Dropping and reseeding the dev database
# therefore wipes them, with no copy anywhere to restore from. This script is the recovery path:
# the recipe is committed, the values are not.
#
# Usage:
#   1. Copy the template and fill it in (the file is gitignored):
#        cp scripts/einvoice.env.example scripts/einvoice.local.env
#        $EDITOR scripts/einvoice.local.env
#   2. Run:
#        ./scripts/seed-einvoice-dev.sh
#
#   Or pass everything through the environment instead of a file:
#        RPOM_EINVOICE_USERNAME=... RPOM_EINVOICE_PASSWORD=... \
#        RPOM_EINVOICE_SERIES=1C25MYY ./scripts/seed-einvoice-dev.sh
#
# Then verify against the real MInvoice tenant:
#        RPOM_LIVE_EINVOICE=1 dotnet test tests/Rpom.Application.Tests \
#          --filter LiveEInvoiceIntegrationTests
set -euo pipefail

cd "$(dirname "$0")/.."

ENV_FILE="${RPOM_EINVOICE_ENV_FILE:-scripts/einvoice.local.env}"
DB_NAME="${RPOM_DB_NAME:-rpom}"
DB_USER="${RPOM_DB_USER:-postgres}"
PG_CONTAINER="${RPOM_PG_CONTAINER:-rpom-postgres}"

if [ -f "$ENV_FILE" ]; then
    echo "Reading credentials from $ENV_FILE"
    # shellcheck disable=SC1090
    set -a; source "$ENV_FILE"; set +a
else
    echo "No $ENV_FILE — falling back to the current environment."
fi

# ── Required ──────────────────────────────────────────────────────────────────
missing=()
[ -n "${RPOM_EINVOICE_USERNAME:-}" ] || missing+=(RPOM_EINVOICE_USERNAME)
[ -n "${RPOM_EINVOICE_PASSWORD:-}" ] || missing+=(RPOM_EINVOICE_PASSWORD)
[ -n "${RPOM_EINVOICE_SERIES:-}"   ] || missing+=(RPOM_EINVOICE_SERIES)

if [ ${#missing[@]} -gt 0 ]; then
    echo "ERROR: missing required value(s): ${missing[*]}" >&2
    echo "Set them in $ENV_FILE (see scripts/einvoice.env.example) or export them." >&2
    exit 1
fi

# ── Optional, with the values ConfigValueSeeder already ships ────────────────
BASE_URL="${RPOM_EINVOICE_BASE_URL:-https://0106026495-999.minvoice.site}"
MA_DVCS="${RPOM_EINVOICE_MA_DVCS:-VP}"
TAXLOOKUP_URL="${RPOM_EINVOICE_TAXLOOKUP_URL:-}"
TAXLOOKUP_KEY="${RPOM_EINVOICE_TAXLOOKUP_KEY:-}"
ENABLED="${RPOM_EINVOICE_ENABLED:-true}"

# ── Pick a psql: containerised dev DB by default, host psql if asked ─────────
if [ "${RPOM_USE_HOST_PSQL:-0}" = "1" ]; then
    psql_run() { psql -U "$DB_USER" -d "$DB_NAME" "$@"; }
elif docker ps --format '{{.Names}}' 2>/dev/null | grep -qx "$PG_CONTAINER"; then
    psql_run() { docker exec -i "$PG_CONTAINER" psql -U "$DB_USER" -d "$DB_NAME" "$@"; }
else
    echo "ERROR: container '$PG_CONTAINER' is not running." >&2
    echo "Start it with 'docker compose up -d postgres', or set RPOM_USE_HOST_PSQL=1" >&2
    echo "to use a psql on this machine instead." >&2
    exit 1
fi

# The rows already exist (ConfigValueSeeder creates them empty), so UPDATE rather than INSERT —
# and never touch a key whose value was not supplied, so a partial run cannot blank things out.
# Values travel as psql variables, which quotes them safely.
psql_run -v ON_ERROR_STOP=1 \
    -v username="$RPOM_EINVOICE_USERNAME" \
    -v password="$RPOM_EINVOICE_PASSWORD" \
    -v series="$RPOM_EINVOICE_SERIES" \
    -v base_url="$BASE_URL" \
    -v ma_dvcs="$MA_DVCS" \
    -v taxlookup_url="$TAXLOOKUP_URL" \
    -v taxlookup_key="$TAXLOOKUP_KEY" \
    -v enabled="$ENABLED" <<'SQL' > /dev/null
UPDATE config_values SET value = :'username',      updated_at = now() WHERE code = 'einvoice.username';
UPDATE config_values SET value = :'password',      updated_at = now() WHERE code = 'einvoice.password';
UPDATE config_values SET value = :'series',        updated_at = now() WHERE code = 'einvoice.invoice_series';
UPDATE config_values SET value = :'base_url',      updated_at = now() WHERE code = 'einvoice.minvoice_base_url';
UPDATE config_values SET value = :'ma_dvcs',       updated_at = now() WHERE code = 'einvoice.ma_dvcs';
UPDATE config_values SET value = :'enabled',       updated_at = now() WHERE code = 'einvoice.enabled';

UPDATE config_values SET value = :'taxlookup_url', updated_at = now()
 WHERE code = 'einvoice.taxlookup_quickmaster_url' AND :'taxlookup_url' <> '';
UPDATE config_values SET value = :'taxlookup_key', updated_at = now()
 WHERE code = 'einvoice.taxlookup_api_key'         AND :'taxlookup_key' <> '';
SQL

# Report which keys are populated WITHOUT printing any secret.
echo
echo "e-invoice config in '$DB_NAME':"
psql_run -tA -c "
SELECT '  ' || rpad(code, 38) ||
       CASE WHEN value IS NULL OR value = '' THEN 'empty'
            WHEN code IN ('einvoice.password','einvoice.taxlookup_api_key') THEN 'set (hidden)'
            ELSE value END
FROM config_values WHERE code LIKE 'einvoice.%' ORDER BY code;"

echo
echo "Done. Verify against the live tenant with:"
echo "  RPOM_LIVE_EINVOICE=1 dotnet test tests/Rpom.Application.Tests --filter LiveEInvoiceIntegrationTests"
