#!/usr/bin/env bash
# Replaces the database and the attachments with those of a backup made by backup.sh.
#   ./restore.sh backups/2026-12-24-030000 [--yes]
# The current data is saved first, so a mistaken restore can be undone.
set -euo pipefail
cd "$(dirname "$0")"

source_dir=${1:-}
if [ ! -f "$source_dir/database.bak.gz" ] || [ ! -f "$source_dir/attachments.tar.gz" ]; then
  echo "Usage: ./restore.sh backups/<date> [--yes]" >&2
  exit 1
fi
gzip -t "$source_dir/database.bak.gz" "$source_dir/attachments.tar.gz"
database=$(sed -n 's/^DB_NAME=//p' .env | tail -n 1)
database=${database:-IncidentReportingDb}

if [ "${2:-}" != "--yes" ]; then
  echo "All current incidents, accounts and files will be replaced by $source_dir."
  read -rp "Type the word restore to continue: " answer
  [ "$answer" = "restore" ] || { echo "Cancelled."; exit 1; }
fi

# Runs the SQL given on standard input; any error stops the script
run_sql() {
  docker compose exec -T db bash -c \
    'SQLCMDPASSWORD="$MSSQL_SA_PASSWORD" exec /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -b'
}

echo "== Checking the backup"
gzip -dc "$source_dir/database.bak.gz" | docker compose exec -T db bash -c 'cat > /var/opt/mssql/restore.bak'
run_sql <<SQL
RESTORE VERIFYONLY FROM DISK = N'/var/opt/mssql/restore.bak' WITH CHECKSUM;
GO
SQL

echo "== Saving the current data first"
# 0: no clean-up now, it could delete the backup being restored
BACKUP_KEEP_DAYS=0 ./backup.sh

trap 'echo "The restore stopped before the end: the application may be down. Fix the cause and run it again (the previous data is in the latest backup)." >&2' ERR
echo "== Restoring"
docker compose stop api
run_sql <<SQL
IF DB_ID(N'$database') IS NOT NULL ALTER DATABASE [$database] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
RESTORE DATABASE [$database] FROM DISK = N'/var/opt/mssql/restore.bak' WITH REPLACE, CHECKSUM;
ALTER DATABASE [$database] SET MULTI_USER;
GO
SQL
docker compose exec -T db rm -f /var/opt/mssql/restore.bak
docker run --rm -i -v incident-reporting_attachments:/data alpine:3.22 \
  sh -c 'find /data -mindepth 1 -delete && tar -xz -C /data' < "$source_dir/attachments.tar.gz"

echo "== Restarting"
# An older backup may need the newer migrations
docker compose run --rm migrate
docker compose up -d api
for _ in $(seq 1 60); do
  if docker compose exec -T web wget -qO- http://127.0.0.1:8080/api/health 2> /dev/null | grep -q Healthy; then
    echo "Restored: $source_dir"
    exit 0
  fi
  sleep 2
done
echo "The data is restored but the API does not answer: docker compose logs api" >&2
exit 1
