-- Database users for a MariaDB server you run yourself. Replace the placeholders, then run this as an administrator.
-- (The compose file does the equivalent automatically for its own database.)
--
-- Two users, so the running app can never change the schema:
--   jobtracker_app      runtime: read and write rows only
--   jobtracker_migrate  used only while applying scripts from db/
--
-- Use passwords of letters, digits, and _ . ~ - only (for example: openssl rand -hex 24), so they are safe in the app's
-- connection string.
--
-- Replace APP_HOST with the address the web app connects from (an IP, a subnet like '192.168.0.%', or the
-- Docker network). Do not use '%' on a server reachable from the internet. Require TLS (and a client certificate
-- if you issue them) so the password is never sent in the clear.

CREATE DATABASE IF NOT EXISTS jobtracker CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;

CREATE USER 'jobtracker_app'@'APP_HOST' IDENTIFIED BY 'CHANGE_ME_APP' REQUIRE SSL;
GRANT SELECT, INSERT, UPDATE, DELETE ON jobtracker.* TO 'jobtracker_app'@'APP_HOST';

CREATE USER 'jobtracker_migrate'@'APP_HOST' IDENTIFIED BY 'CHANGE_ME_MIGRATE' REQUIRE SSL;
GRANT SELECT, INSERT, UPDATE, DELETE, CREATE, ALTER, DROP, INDEX, REFERENCES ON jobtracker.* TO 'jobtracker_migrate'@'APP_HOST';

FLUSH PRIVILEGES;
