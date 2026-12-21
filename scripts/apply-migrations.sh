#!/usr/bin/env bash
# Applies the SQL scripts in db/ that the database does not have yet, in order.
#
#   DB_HOST=... DB_NAME=jobtracker DB_USER=jobtracker_migrate DB_PASSWORD=... scripts/apply-migrations.sh [db-folder] [--dry-run]
#
# Optional: DB_PORT (default 3306), DB_SSL_ARGS (extra client options such as
# "--ssl-ca=/certs/ca.crt --ssl-verify-server-cert"), MARIADB_BIN (default: mariadb).
#
# A script named 002_AddThing.sql counts as applied when __EFMigrationsHistory has a migration ending in "_AddThing".
# The scripts are not idempotent, so this check is what keeps one from running twice. Back up before running it.
set -euo pipefail

dir="db"
dry_run=0
for arg in "$@"; do
  case "$arg" in
    --dry-run) dry_run=1 ;;
    *) dir="$arg" ;;
  esac
done

: "${DB_HOST:?set DB_HOST}" "${DB_NAME:?set DB_NAME}" "${DB_USER:?set DB_USER}" "${DB_PASSWORD:?set DB_PASSWORD}"
port="${DB_PORT:-3306}"
bin="${MARIADB_BIN:-mariadb}"
ssl_args="${DB_SSL_ARGS:-}"

run_sql() {
  # The password goes in the environment, never on the command line where other users could see it.
  # shellcheck disable=SC2086
  MYSQL_PWD="$DB_PASSWORD" "$bin" -h "$DB_HOST" -P "$port" -u "$DB_USER" $ssl_args "$DB_NAME" "$@"
}

if [ ! -d "$dir" ]; then
  echo "No such folder: $dir" >&2
  exit 1
fi

# A database that has never been migrated has no history table yet, which means nothing is applied. Any OTHER problem
# (wrong password, TLS failure, no route) must stop the script: guessing "nothing applied" would re-run every script.
history_table="$(run_sql -N -B -e "SHOW TABLES LIKE '__EFMigrationsHistory'")"
applied=""
if [ -n "$history_table" ]; then
  applied="$(run_sql -N -B -e 'SELECT MigrationId FROM __EFMigrationsHistory')"
fi

pending=()
shopt -s nullglob
for file in "$dir"/[0-9][0-9][0-9]_*.sql; do
  base="$(basename "$file" .sql)"
  name="${base#*_}"
  if printf '%s\n' "$applied" | grep -Eq "_${name}\$"; then
    echo "already applied: $base"
  else
    pending+=("$file")
  fi
done

if [ "${#pending[@]}" -eq 0 ]; then
  echo "The database is up to date."
  exit 0
fi

for file in "${pending[@]}"; do
  if [ "$dry_run" -eq 1 ]; then
    echo "would apply:    $(basename "$file")"
  else
    echo "applying:       $(basename "$file")"
    # The EF tool can write a UTF-8 byte order mark that the client rejects, so drop it.
    sed '1s/^\xEF\xBB\xBF//' "$file" | run_sql
  fi
done

if [ "$dry_run" -eq 0 ]; then
  echo "Done."
fi
