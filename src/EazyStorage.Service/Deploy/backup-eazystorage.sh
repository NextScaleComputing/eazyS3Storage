#!/usr/bin/env bash
set -euo pipefail

# Consistent single-node backup for EazyStorage (MariaDB + /app/data + DataProtection-Keys)
# Usage:
#   DB_PASSWORD=secret ./backup-eazystorage.sh /backups/eazystorage /var/lib/eazystorage/data

OUTPUT_DIR="${1:?Output directory required}"
DATA_DIR="${2:?Data directory required}"
DB_HOST="${DB_HOST:-127.0.0.1}"
DB_PORT="${DB_PORT:-3306}"
DB_NAME="${DB_NAME:-eazystorage}"
DB_USER="${DB_USER:-root}"
DB_PASSWORD="${DB_PASSWORD:?DB_PASSWORD environment variable required}"

TIMESTAMP="$(date -u +%Y%m%dT%H%M%SZ)"
BACKUP_PATH="${OUTPUT_DIR}/eazystorage-backup-${TIMESTAMP}"
mkdir -p "${BACKUP_PATH}"

echo "[1/3] Dumping MariaDB database '${DB_NAME}'..."
MYSQL_PWD="${DB_PASSWORD}" mariadb-dump \
  --host="${DB_HOST}" --port="${DB_PORT}" --user="${DB_USER}" \
  --single-transaction --routines --triggers --databases "${DB_NAME}" \
  > "${BACKUP_PATH}/database.sql"

echo "[2/3] Syncing storage data and DataProtection-Keys from '${DATA_DIR}'..."
rsync -a "${DATA_DIR}/" "${BACKUP_PATH}/data/"

echo "[3/3] Writing checksum manifest..."
SQL_SHA256="$(sha256sum "${BACKUP_PATH}/database.sql" | awk '{print $1}')"
cat > "${BACKUP_PATH}/backup-manifest.json" <<EOF
{
  "createdUtc": "$(date -u +%Y-%m-%dT%H:%M:%SZ)",
  "database": "${DB_NAME}",
  "databaseDumpSha256": "${SQL_SHA256}",
  "reminder": "Also back up Storage__Encryption__MasterKey in your secret manager if SSE-S3 is enabled."
}
EOF

echo "Backup complete: ${BACKUP_PATH}"
