#!/usr/bin/env bash
# Runs once, when the compose database is first created. Makes the least-privilege runtime user:
# it can read and write rows but cannot create, alter, or drop anything.
set -euo pipefail

# The password goes into a SQL string and a connection string, so only characters that are safe in both are allowed.
# Generate one with: openssl rand -hex 24
if ! [[ "${DB_APP_PASSWORD}" =~ ^[A-Za-z0-9_.~-]{12,}$ ]]; then
  echo "DB_APP_PASSWORD must be at least 12 characters from A-Z a-z 0-9 _ . ~ - (try: openssl rand -hex 24)" >&2
  exit 1
fi

# The root password is passed in the environment, not on the command line where other processes could read it.
MYSQL_PWD="${MARIADB_ROOT_PASSWORD}" mariadb -uroot <<SQL
CREATE USER IF NOT EXISTS 'jobtracker_app'@'%' IDENTIFIED BY '${DB_APP_PASSWORD}';
GRANT SELECT, INSERT, UPDATE, DELETE ON \`${MARIADB_DATABASE}\`.* TO 'jobtracker_app'@'%';
FLUSH PRIVILEGES;
SQL
