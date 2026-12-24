#!/usr/bin/env bash
# Prepares a server: checks it, then writes .env with freshly generated secrets.
# Asks for the values it needs, or takes them from the environment:
#   DOMAIN=... ACME_EMAIL=... ADMIN_EMAIL=... ADMIN_PASSWORD=... ./setup.sh
set -euo pipefail
cd "$(dirname "$0")"

fail() { echo "ERROR: $*" >&2; exit 1; }
warn() { echo "WARNING: $*" >&2; }

[ ! -e .env ] || fail ".env already exists: edit it by hand (its secrets protect existing data)."

echo "== Checking the server"
command -v docker > /dev/null || fail "Docker is not installed: https://docs.docker.com/engine/install/"
docker compose version > /dev/null 2>&1 || fail "The Docker Compose plugin is missing."
docker info > /dev/null 2>&1 || fail "Docker is not running, or this user may not use it (try with sudo)."
command -v openssl > /dev/null || fail "openssl is missing."
[ "$(uname -m)" = "x86_64" ] || fail "SQL Server needs an x86-64 server (this one is $(uname -m))."
memory_mb=$(awk '/^MemTotal/ {print int($2 / 1024)}' /proc/meminfo)
[ "$memory_mb" -ge 3500 ] || warn "only ${memory_mb} MB of memory; 4 GB is the minimum."
disk_mb=$(df -Pm . | awk 'NR == 2 {print $4}')
[ "$disk_mb" -ge 15000 ] || warn "only ${disk_mb} MB of free disk; 20 GB is recommended."

if command -v ss > /dev/null; then
  for port in 80 443; do
    [ -z "$(ss -Hltn "sport = :$port")" ] || warn "port $port is already in use: stop the other web server first (sudo ss -ltnp shows it)."
  done
fi

ask() { # variable, question
  [ -n "${!1:-}" ] || read -rp "$2: " "$1" || true
  [ -n "${!1:-}" ] || fail "$1 is required."
}

ask DOMAIN "Public domain (e.g. incidents.example.com)"
[[ "$DOMAIN" =~ ^[A-Za-z0-9.-]+$ ]] || fail "DOMAIN is a name only: no https://, no path."
ask ACME_EMAIL "Email for HTTPS certificate notices"
ask ADMIN_EMAIL "Email of the first Admin"
if [ -z "${ADMIN_PASSWORD:-}" ]; then
  read -rsp "Password of the first Admin (not shown): " ADMIN_PASSWORD; echo
  read -rsp "Same password again: " again; echo
  [ "$ADMIN_PASSWORD" = "$again" ] || fail "the passwords differ."
fi
if [ "${#ADMIN_PASSWORD}" -lt 12 ] || ! [[ "$ADMIN_PASSWORD" =~ [A-Z] && "$ADMIN_PASSWORD" =~ [a-z] && "$ADMIN_PASSWORD" =~ [0-9] ]]; then
  fail "the Admin password needs 12 characters or more, with upper case, lower case and a digit."
fi
for value in "$ACME_EMAIL" "$ADMIN_EMAIL" "$ADMIN_PASSWORD"; do
  # Values are written between single quotes, where Docker Compose reads everything else literally
  [[ "$value" != *"'"* && "$value" != *\\* ]] || fail "quotes (') and backslashes are not supported in these values."
done

if [ "$DOMAIN" != "localhost" ]; then
  address=$(getent ahosts "$DOMAIN" | awk 'NR == 1 {print $1}' || true)
  if [ -z "$address" ]; then
    warn "$DOMAIN has no DNS record yet: HTTPS will not work until it points to this server."
  else
    echo "$DOMAIN points to $address (check that it is this server)"
  fi
fi

echo "== Writing .env"
umask 077
work=$(mktemp .env.XXXXXX)
trap 'rm -f "$work" "$work.new"' EXIT
cat .env.example > "$work"

put() { # name, value: replaces the line NAME=... of the template
  grep -q "^$1=" "$work" || fail "$1 is missing from .env.example."
  NAME="$1" VALUE="$2" awk 'index($0, ENVIRON["NAME"] "=") == 1 {print ENVIRON["NAME"] "=" ENVIRON["VALUE"]; next} {print}' \
    "$work" > "$work.new"
  mv "$work.new" "$work"
}

put DOMAIN "$DOMAIN"
put ACME_EMAIL "'$ACME_EMAIL'"
put ADMIN_EMAIL "'$ADMIN_EMAIL'"
put ADMIN_PASSWORD "'$ADMIN_PASSWORD'"
put SQL_SA_PASSWORD "Aa1-$(openssl rand -hex 24)"
for name in JWT_KEY AUTOMATION_SIGNING_SECRET AUTOMATION_API_KEY N8N_ENCRYPTION_KEY MCP_API_KEY GRAFANA_PASSWORD; do
  put "$name" "$(openssl rand -hex 32)"
done
mv "$work" .env

cat <<'TEXT'
.env is ready (readable by you only). Keep a copy in a password manager.
Next:
  1. optional: nano .env   (email sending, Slack / Teams / Telegram, AI)
  2. docker compose up -d --build
  3. after your first sign-in, empty ADMIN_EMAIL and ADMIN_PASSWORD in .env
TEXT
