#!/usr/bin/env bash
# ARCH-01 PR3 (SEC-04): creates or updates the MCP server's read-only role (scripts/db-reader-role.sql) in the demo database
# and, when it exists, the live one. The password is read from .env (BANKINGAI_READER_PASSWORD) and handed to psql through
# the environment; it is never printed. Safe to run again, e.g. after a migration that adds a table the MCP server must read.
set -euo pipefail
cd "$(dirname "$0")/.."
set -a; source .env; set +a
: "${BANKINGAI_READER_PASSWORD:?set BANKINGAI_READER_PASSWORD in .env first (for example: openssl rand -hex 24)}"
[ ${#BANKINGAI_READER_PASSWORD} -ge 24 ] || { echo "BANKINGAI_READER_PASSWORD: at least 24 characters" >&2; exit 1; }
export DOCKER_CONTEXT="${DOCKER_CONTEXT:-colima}"
container=bankingai-week1-postgres-1
# Creating a role needs the container's admin role; the app's own role may not.
admin="${BANKINGAI_DB_ADMIN:-bankingai}"

for db in bankingai_foundation bankingai_live; do
  if [ "$(docker exec "$container" psql -U "$admin" -d postgres -Atc "SELECT count(*) FROM pg_database WHERE datname = '$db'")" != 1 ]; then
    echo "  skip $db (no such database)"
    continue
  fi
  docker exec -i -e BANKINGAI_READER_PASSWORD "$container" psql -U "$admin" -d "$db" -v ON_ERROR_STOP=1 -q < scripts/db-reader-role.sql
  readable=$(docker exec "$container" psql -U "$admin" -d "$db" -Atc \
    "SELECT string_agg(tablename, ', ' ORDER BY tablename) FROM pg_tables
     WHERE schemaname = 'public' AND has_table_privilege('bankingai_reader', format('%I.%I', schemaname, tablename), 'SELECT')")
  echo "  ok   $db: bankingai_reader reads $readable"
done
