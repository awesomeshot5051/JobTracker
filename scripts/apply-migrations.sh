#!/usr/bin/env bash
# Applies the SQL scripts in db/ that the database does not have yet, in order.
#
# Usage:
#   scripts/apply-migrations.sh --host <host> --user <user> --database <name> [options]
#
# Required:
#   -H, --host <host>        Database server host name or address
#   -u, --user <user>        Database user (needs rights to change the schema)
#   -d, --database <name>    Database name
#
# Optional:
#   -P, --port <port>        Database port (default 3306)
#   -t, --timeout <seconds>  Connection timeout (default 10)
#       --dir <folder>       Folder with the SQL scripts (default db)
#       --ssl-args "<args>"  Extra client options, for example:
#                            "--ssl-ca=/certs/ca.crt --ssl-verify-server-cert"
#       --dry-run            Show what would be applied without changing anything
#   -h, --help               Show this help
#
# Environment:
#   MARIADB_BIN              Client program to run (default: mariadb)
#   DB_PASSWORD              Optional, for non-interactive use such as CI. If it is
#                            not set, the script prompts for the password and does
#                            not echo it. The password is never accepted as a
#                            command-line option, because other users on the
#                            machine could see it in the process list.
#
# A script named 002_AddThing.sql counts as applied when __EFMigrationsHistory has a
# migration ending in "_AddThing". The scripts are not idempotent, so this check is
# what keeps one from running twice. Back up before running it.
set -euo pipefail

usage() {
  sed -n '2,/^set -euo/p' "$0" | sed '$d' | sed 's/^# \{0,1\}//'
}

host=""
user=""
db_name=""
port="3306"
connect_timeout="10"
dir="db"
ssl_args=""
dry_run=0
bin="${MARIADB_BIN:-mariadb}"

need_value() {
  if [ "$#" -lt 2 ] || [ -z "${2:-}" ]; then
    echo "Option $1 needs a value." >&2
    exit 2
  fi
}

while [ "$#" -gt 0 ]; do
  case "$1" in
    -H|--host)      need_value "$@"; host="$2"; shift 2 ;;
    -u|--user)      need_value "$@"; user="$2"; shift 2 ;;
    -d|--database)  need_value "$@"; db_name="$2"; shift 2 ;;
    -P|--port)      need_value "$@"; port="$2"; shift 2 ;;
    -t|--timeout)   need_value "$@"; connect_timeout="$2"; shift 2 ;;
    --dir)          need_value "$@"; dir="$2"; shift 2 ;;
    --ssl-args)     need_value "$@"; ssl_args="$2"; shift 2 ;;
    --dry-run)      dry_run=1; shift ;;
    -h|--help)      usage; exit 0 ;;
    --password|--password=*|-p|-p?*)
      echo "The password cannot be given as an option. The script will prompt for it." >&2
      exit 2 ;;
    -*)
      echo "Unknown option: $1" >&2
      usage >&2
      exit 2 ;;
    *)
      # A bare argument is the script folder, for compatibility with older usage.
      dir="$1"; shift ;;
  esac
done

missing=()
[ -n "$host" ]    || missing+=("--host")
[ -n "$user" ]    || missing+=("--user")
[ -n "$db_name" ] || missing+=("--database")
if [ "${#missing[@]}" -gt 0 ]; then
  echo "Missing required option(s): ${missing[*]}" >&2
  usage >&2
  exit 2
fi

case "$host$user$db_name" in
  -*) echo "Host, user, and database must not start with a dash." >&2; exit 2 ;;
esac
case "$db_name" in
  -*) echo "Database name must not start with a dash." >&2; exit 2 ;;
esac

if [ ! -d "$dir" ]; then
  echo "No such folder: $dir" >&2
  exit 1
fi

# Get the password: environment variable for automation, otherwise prompt on the terminal.
if [ -n "${DB_PASSWORD:-}" ]; then
  password="$DB_PASSWORD"
else
  if ! { exec 3</dev/tty; } 2>/dev/null; then
    echo "No terminal available to prompt for the password. Set DB_PASSWORD for non-interactive use." >&2
    exit 1
  fi
  read -r -s -p "Password for ${user}@${host}: " password <&3
  echo >&2
  exec 3<&-
fi
if [ -z "$password" ]; then
  echo "An empty password is not accepted." >&2
  exit 1
fi

ssl_arr=()
if [ -n "$ssl_args" ]; then
  read -r -a ssl_arr <<< "$ssl_args"
fi

case "$password" in
  *$'\n'*) echo "The password must not contain a newline." >&2; exit 1 ;;
esac
# Escape backslashes and double quotes so the password is safe inside a quoted option-file value.
esc_password="${password//\\/\\\\}"
esc_password="${esc_password//\"/\\\"}"

run_sql() {
  # The password reaches the client through a one-time pipe (process substitution), so it is
  # never written to disk and never appears on the command line. It is passed as a client
  # option on purpose: with the MYSQL_PWD environment variable, the client reported an
  # "insecure passwordless login" and disabled --ssl-verify-server-cert.
  # --defaults-extra-file must be the first option.
  "$bin" --defaults-extra-file=<(printf '[client]\npassword="%s"\n' "$esc_password") \
    -h "$host" -P "$port" -u "$user" --connect-timeout="$connect_timeout" \
    ${ssl_arr[@]+"${ssl_arr[@]}"} "$db_name" "$@"
}

echo "Connecting to ${user}@${host}:${port}/${db_name} (timeout ${connect_timeout}s)..." >&2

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
