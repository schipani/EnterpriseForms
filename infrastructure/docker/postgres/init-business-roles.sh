#!/usr/bin/env bash
# BusinessDb bootstrap (runs once on first cluster initialization via /docker-entrypoint-initdb.d).
# Creates the least-privilege runtime role used by the business API (G08). The admin role stays the migration identity
# (JIT in Azure); the runtime role owns nothing, has no DDL, NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS.
set -euo pipefail
psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" <<-EOSQL
    CREATE ROLE ${BUSINESS_RUNTIME_USER} LOGIN PASSWORD '${BUSINESS_RUNTIME_PASSWORD}'
        NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS;
    REVOKE ALL ON DATABASE ${POSTGRES_DB} FROM PUBLIC;
    GRANT CONNECT ON DATABASE ${POSTGRES_DB} TO ${BUSINESS_RUNTIME_USER};
    REVOKE CREATE ON SCHEMA public FROM PUBLIC;
EOSQL

# Phase C16 (OD-AI-9, G08): the retention purge role, used only by the worker's purge connection. Same hardening as the runtime role; it
# owns nothing and gets SELECT/DELETE on the disposable tables only, granted by the business migration (RetentionPurgeGrants). The runtime
# role keeps no DELETE. Skipped when no purge user is configured (purges then fail closed).
if [ -n "${BUSINESS_RETENTION_PURGE_USER:-}" ]; then
psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" <<-EOSQL
    CREATE ROLE ${BUSINESS_RETENTION_PURGE_USER} LOGIN PASSWORD '${BUSINESS_RETENTION_PURGE_PASSWORD}'
        NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS;
    GRANT CONNECT ON DATABASE ${POSTGRES_DB} TO ${BUSINESS_RETENTION_PURGE_USER};
EOSQL
fi
