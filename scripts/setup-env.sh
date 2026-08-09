#!/usr/bin/env bash
# One-time generation of the production env file. Run on the server.
#   sudo ./scripts/setup-env.sh
# Lives outside the runner workspace: actions/checkout runs `git clean -ffdx`,
# which would delete an ignored .env inside the checkout on every deploy.
set -euo pipefail

ENV_DIR=/etc/rpom
ENV_FILE="$ENV_DIR/prod.env"

if [ -f "$ENV_FILE" ]; then
    echo "$ENV_FILE already exists. Refusing to overwrite — rotating secrets invalidates"
    echo "every issued JWT and the existing Postgres volume's password."
    exit 1
fi

read -rp "Cloudflare Tunnel token: " TUNNEL_TOKEN
read -rp "Tailscale IP of this server (binds Seq + Postgres, e.g. 100.x.y.z): " TAILNET_IP
read -rp "Frontend origin to allow via CORS (e.g. https://app.example.com): " CORS_ORIGIN_0
read -rsp "Bootstrap Owner password: " BOOTSTRAP_OWNER_PASSWORD; echo
read -rsp "Print Service account password (goes in the Windows service's appsettings): " BOOTSTRAP_PRINTSERVICE_PASSWORD; echo
read -rsp "SePay webhook secret (must match the SePay dashboard): " SEPAY_WEBHOOK_SECRET; echo
read -rp  "SePay account number: " SEPAY_ACCOUNT_NUMBER
read -rp  "SePay account holder name: " SEPAY_ACCOUNT_NAME
read -rp  "Cloudinary cloud name: " CLOUDINARY_CLOUD_NAME
read -rp  "Cloudinary API key: " CLOUDINARY_API_KEY
read -rsp "Cloudinary API secret: " CLOUDINARY_API_SECRET; echo

mkdir -p "$ENV_DIR"
umask 077
cat > "$ENV_FILE" <<EOF
POSTGRES_PASSWORD=$(openssl rand -base64 32)
Jwt__Secret=$(openssl rand -base64 48)
SEQ_FIRSTRUN_ADMINPASSWORD=$(openssl rand -base64 24)
Bootstrap__OwnerPassword=${BOOTSTRAP_OWNER_PASSWORD}
Bootstrap__PrintServicePassword=${BOOTSTRAP_PRINTSERVICE_PASSWORD}
TUNNEL_TOKEN=${TUNNEL_TOKEN}
TAILNET_IP=${TAILNET_IP}
CORS_ORIGIN_0=${CORS_ORIGIN_0}
SePay__WebhookSecret=${SEPAY_WEBHOOK_SECRET}
SePay__AccountNumber=${SEPAY_ACCOUNT_NUMBER}
SePay__AccountName=${SEPAY_ACCOUNT_NAME}
Cloudinary__CloudName=${CLOUDINARY_CLOUD_NAME}
Cloudinary__ApiKey=${CLOUDINARY_API_KEY}
Cloudinary__ApiSecret=${CLOUDINARY_API_SECRET}
EOF
chmod 600 "$ENV_FILE"

# Hand the file to the user that invoked sudo — the CI runner reads it as that
# user, not as root, and 600 root-owned would leave it unreadable to compose.
OWNER="${SUDO_USER:-$(id -un)}"
chown "$OWNER:$(id -gn "$OWNER")" "$ENV_FILE"

echo "Wrote $ENV_FILE (chmod 600, owned by $OWNER)."
echo "Secrets are generated once and never rotate automatically."
