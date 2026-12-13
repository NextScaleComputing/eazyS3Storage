#!/usr/bin/env bash
set -euo pipefail

# Restores a single-node EazyStorage backup (stop EazyStorage first!)
# Usage:
#   DB_PASSWORD=secret ./restore-eazystorage.sh /backups/eazystorage/eazystorage-backup-... /var/lib/eazystorage/data

BACKUP_DIR="${1:?Backup directory required}"
DATA_DIR="${2:?Target data directory required}"
DB_HOST="${DB_HOST:-127.0.0.1}"
DB_PORT="${DB_PORT:-3306}"
DB_USER="${DB_USER:-root}"
DB_PASSWORD="${DB_PASSWORD:?DB_PASSWORD environment variable required}"

test -f "${BACKUP_DIR}/database.sql" || { echo "Missing database.sql" >&2; exit 1; }
test -d "${BACKUP_DIR}/data" || { echo "Missing data/" >&2; exit 1; }

echo "[1/2] Restoring MariaDB database..."
MYSQL_PWD="${DB_PASSWORD}" mariadb --host="${DB_HOST}" --port="${DB_PORT}" --user="${DB_USER}" < "${BACKUP_DIR}/database.sql"

echo "[2/2] Restoring storage data and DataProtection-Keys to '${DATA_DIR}'..."
mkdir -p "${DATA_DIR}"
rsync -a --delete "${BACKUP_DIR}/data/" "${DATA_DIR}/"

echo "Restore complete. Start EazyStorage and run an Integrity Scrub via /Dashboard/Operations or POST /api/operations/scrub."
