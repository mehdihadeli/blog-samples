-- Runs once, on first start of an empty Postgres data volume.
--
-- The compose stack uses one Postgres instance for two independent consumers:
--   agentgateway  the request-log database (created by POSTGRES_DB)
--   keycloak      the realm, clients, users, and signing keys
--
-- POSTGRES_DB already creates the `agentgateway` database owned by the
-- `agentgateway` role, so this script only adds the Keycloak database and its
-- dedicated role. Keeping the roles separate means a gateway compromise cannot
-- read Keycloak's realm data through its own credentials.
CREATE ROLE keycloak LOGIN PASSWORD 'keycloak';
CREATE DATABASE keycloak OWNER keycloak;
