#!/usr/bin/env bash
# Saves the database and the attachments in backups/<date>, then deletes backups older than
# BACKUP_KEEP_DAYS days (14 by default, 0 = keep all). Safe while the application is running.
set -euo pipefail
cd "$(dirname "$0")"
umask 077

keep_days=${BACKUP_KEEP_DAYS:-14}
[[ "$keep_days" =~ ^[0-9]+$ ]] || { echo "BACKUP_KEEP_DAYS must be a number" >&2; exit 1; }
database=$(sed -n 's/^DB_NAME=//p' .env | tail -n 1)
database=${database:-IncidentReportingDb}
name=$(date +%Y-%m-%d-%H%M%S)

# Runs the SQL given on standard input; any error stops the script
run_sql() {
  docker compose exec -T db bash -c \
    'SQLCMDPASSWORD="$MSSQL_SA_PASSWORD" exec /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -b'
}

mkdir -p backups
# Finished backups only ever appear under their final name
work=$(mktemp -d "backups/.partial.XXXXXX")
trap 'rm -rf "$work"' EXIT

echo "Database $database..."
run_sql <<SQL
BACKUP DATABASE [$database] TO DISK = N'/var/opt/mssql/backup.bak' WITH INIT, CHECKSUM;
RESTORE VERIFYONLY FROM DISK = N'/var/opt/mssql/backup.bak' WITH CHECKSUM;
GO
SQL
docker compose exec -T db gzip -c /var/opt/mssql/backup.bak > "$work/database.bak.gz"
docker compose exec -T db rm -f /var/opt/mssql/backup.bak

echo "Attachments..."
docker run --rm -v incident-reporting_attachments:/data:ro alpine:3.22 tar -cz -C /data . > "$work/attachments.tar.gz"

gzip -t "$work/database.bak.gz" "$work/attachments.tar.gz"
mv "$work" "backups/$name"
echo "Saved: backups/$name ($(du -sh "backups/$name" | cut -f1))"

if [ "$keep_days" -gt 0 ]; then
  find backups -mindepth 1 -maxdepth 1 -type d -name '20??-??-??-??????' -mtime "+$keep_days" -print -exec rm -rf {} +
fi
