#!/usr/bin/env bash
# Installs (or updates) the AI Hub relay on an Ubuntu/Debian server, behind nginx with a free Let's Encrypt
# certificate. Run it again to update. Other sites served by nginx on the same server are left alone.
#
#   sudo ./install.sh <domain> [email]
#
# <domain> must already point at this server (for an OVH VPS, its own name such as vps-xxxx.vps.ovh.net works).
set -euo pipefail

DOMAIN="${1:-}"
EMAIL="${2:-}"
PORT="${AIHUB_RELAY_PORT:-4100}"
SRC="$(cd "$(dirname "$0")" && pwd)"
APP=/opt/aihub-relay
DATA=/var/lib/aihub-relay
SVC=aihub-relay

if [ -z "$DOMAIN" ]; then echo "Usage: sudo $0 <domain> [email]"; exit 1; fi
if [ "$(id -u)" -ne 0 ]; then echo "Run it with sudo."; exit 1; fi

say() { printf '\n== %s\n' "$*"; }

say "Node.js"
if ! command -v node >/dev/null || [ "$(node -p 'process.versions.node.split(".")[0]')" -lt 18 ]; then
    apt-get update -y && apt-get install -y nodejs
fi
node -v

say "Files ($APP)"
id -u "$SVC" >/dev/null 2>&1 || useradd --system --home "$DATA" --shell /usr/sbin/nologin "$SVC"
mkdir -p "$APP" "$DATA"
rm -rf "$APP/public"
cp "$SRC/server.mjs" "$APP/server.mjs"
cp -r "$SRC/public" "$APP/public"
chown -R root:root "$APP"; chmod -R a+rX "$APP"
chown "$SVC:$SVC" "$DATA"; chmod 700 "$DATA"

say "Service ($SVC)"
cat > "/etc/systemd/system/$SVC.service" <<EOF
[Unit]
Description=AI Hub relay (phones <-> AI Hub)
After=network.target

[Service]
User=$SVC
ExecStart=$(command -v node) $APP/server.mjs --port $PORT --host 127.0.0.1 --data $DATA
Restart=always
RestartSec=2
NoNewPrivileges=true
ProtectSystem=strict
ProtectHome=true
ReadWritePaths=$DATA
PrivateTmp=true

[Install]
WantedBy=multi-user.target
EOF
systemctl daemon-reload
systemctl enable "$SVC" >/dev/null
systemctl restart "$SVC"
sleep 1
curl -fsS "http://127.0.0.1:$PORT/api/ping" && echo

say "nginx ($DOMAIN)"
if ! command -v nginx >/dev/null; then apt-get update -y && apt-get install -y nginx; fi
SITE=/etc/nginx/sites-available/aihub-relay
if [ ! -f "$SITE" ] || ! grep -q "server_name $DOMAIN;" "$SITE"; then
cat > "$SITE" <<EOF
# AI Hub relay ($APP). Written by install.sh; certbot adds the HTTPS part.
server {
    listen 80;
    listen [::]:80;
    server_name $DOMAIN;
    client_max_body_size 40m;

    location / {
        proxy_pass http://127.0.0.1:$PORT;
        proxy_http_version 1.1;
        proxy_set_header Host \$host;
        proxy_set_header X-Real-IP \$remote_addr;
        proxy_set_header Connection "";
        proxy_buffering off;
        proxy_cache off;
        proxy_read_timeout 3600s;
        proxy_send_timeout 3600s;
    }
}
EOF
fi
ln -sf "$SITE" /etc/nginx/sites-enabled/aihub-relay
nginx -t
systemctl reload nginx

if command -v ufw >/dev/null && ufw status | grep -q "Status: active"; then ufw allow 80/tcp >/dev/null; ufw allow 443/tcp >/dev/null; fi

say "HTTPS certificate"
if ! command -v certbot >/dev/null || ! dpkg -s python3-certbot-nginx >/dev/null 2>&1; then apt-get update -y && apt-get install -y certbot python3-certbot-nginx; fi
if [ -n "$EMAIL" ]; then REG=(--email "$EMAIL"); else REG=(--register-unsafely-without-email); fi
certbot --nginx -d "$DOMAIN" --non-interactive --agree-tos "${REG[@]}" --redirect --keep-until-expiring
systemctl reload nginx

say "Check"
curl -fsS "https://$DOMAIN/api/ping" && echo
echo
echo "Done. In AI Hub, open Phone and connect to: $DOMAIN"
