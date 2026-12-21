# Deployment

Everything below is a set of commands you run yourself, on your own machine or server. Nothing in this repository
connects anywhere on its own.

## What you need

- Docker with the Compose plugin (or .NET 10 and your own process manager)
- A MariaDB database (the compose file includes one, or use your own server)
- A Resend account and an API key (free tier is plenty), with your sending domain verified
- A way to publish it over HTTPS: a Cloudflare tunnel, nginx, or Caddy (samples in `deploy/`)

## Option A: Docker Compose with its own database

    cp .env.example .env                         # then set the passwords and the Resend values
    docker compose up -d --build
    docker compose --profile tools run --rm migrate   # creates the tables (run again after every update)

The web app listens on `127.0.0.1:8080` only. Put a tunnel or reverse proxy in front of it. The database is on a
private Docker network with no published port.

To see what the migration tool would do without changing anything: `docker compose --profile tools run --rm migrate /db --dry-run`.

### Cloudflare tunnel

    mkdir -p deploy/cloudflared          # put credentials.json and config.yml here (see deploy/cloudflared-config.example.yml)
    docker compose -f docker-compose.yml -f deploy/docker-compose.cloudflared.yml up -d

In the tunnel's public hostname settings, point `jobs.example.com` at `http://web:8080`. Set `ALLOWED_HOSTS=jobs.example.com`
in `.env`.

## Option B: your own MariaDB server

1. Create the database and the two users with `scripts/db-users.sql` (replace the placeholders). The runtime user can
   only read and write rows. The migration user can change the schema and is used only while migrating.
2. Network isolation (required): the database must not be reachable from the internet. Bind it to a private address
   or firewall port 3306 to the app host only. In MariaDB, grant each user only from the app host's address, never `'%'`.
3. TLS (required): turn on TLS on the server and require it for both users (`REQUIRE SSL`, or `REQUIRE X509` if you issue
   client certificates). In the connection string use `SslMode=VerifyCA` (or `VerifyFull` if the certificate name matches
   the host you connect to) with the CA file, for example:

       Server=db.internal;Port=3306;Database=jobtracker;Uid=jobtracker_app;Pwd=...;SslMode=VerifyCA;SslCa=/run/secrets/db-ca.crt;

   With client certificates add `SslCert=/run/secrets/client.crt;SslKey=/run/secrets/client.key;` (PEM files), or use
   `CertificateFile` and `CertificatePassword` for a PFX. Note that this driver spells "no TLS" `SslMode=Disabled`, and
   it rejects `None`.
4. Apply the scripts as the migration user:

       DB_HOST=db.internal DB_NAME=jobtracker DB_USER=jobtracker_migrate DB_PASSWORD=... \
       DB_SSL_ARGS="--ssl-ca=/path/ca.crt --ssl-verify-server-cert" \
         scripts/apply-migrations.sh db --dry-run      # look first
       ...same command without --dry-run...

5. Run the app image with `ConnectionStrings__Runtime` set to the runtime user's string (from a secrets file or your
   orchestrator, not from a file in the repository), plus the other settings from the README table.

## Safe migrations

- The app never changes its own schema. The runtime database user cannot, and the app does not try.
- Back up first: `mariadb-dump --single-transaction jobtracker > backup-$(date +%F).sql`.
- Read the new script in `db/`, run the migration tool with `--dry-run`, then run it for real as the migration user.
- The scripts are not idempotent. The tool records nothing itself: it reads `__EFMigrationsHistory`, so a script that was
  applied is skipped. Never paste a script into a client by hand if the tool has already applied it.
- Scripts only add. Rolling back means restoring the backup.
- Update order: back up, pull the new code, `docker compose build`, run the migration tool, then `docker compose up -d`.
  (Old code keeps working against a database with extra columns and tables, so migrating first is safe.)

## Backups, keys, and retention

- Database: back it up on a schedule and test a restore. Backups hold every user's job search data, so store them
  encrypted and decide how long to keep them. Deleting an account removes the live rows at once but not older backups,
  so state your retention (for example 30 days) to users. After restoring a backup, delete the accounts that were
  deleted since it was taken.
- Data Protection keys (the `keys` volume, `DataProtection__KeysPath`): they sign sign-in cookies and protect email
  links. Back them up with the database. If they are lost nobody is signed out forever, but everyone must sign in again and
  pending email links stop working. Treat the directory as a secret. Never commit it.
- Secrets (database passwords, Resend key, provider secrets) live only in `.env` / `.env.providers` or your secret store.
  Both are ignored by git. Rotate any secret that was ever shown in a chat, a ticket, or a terminal log.

## Settings that matter in production

- `ASPNETCORE_ENVIRONMENT=Production` (the image default). Production refuses to start without a Resend key and a keys path.
- `ReverseProxy__KnownNetworks__0=...`: the network your proxy or tunnel connects from. Without it the app ignores
  `X-Forwarded-*`, so links in emails come out as `http://...` and every visitor shares one rate limit bucket.
  The compose file trusts the private Docker ranges for you.
- `AllowedHosts`: set it to your host name.
- `Registration__Enabled=false` closes sign-up (the kill switch).
- `Authentication__PasskeyServerDomain`: set it to your public host name if the proxy does not pass the host through.
  Passkeys are tied to that name, so changing it later invalidates existing passkeys.

## Health checks

`/healthz` answers when the process is up (no database). `/healthz/ready` also checks the database connection.
The container's health check uses `/healthz`.

## Updating

    git pull && docker compose build && docker compose --profile tools run --rm migrate && docker compose up -d

## Checklist before opening it to the internet

- [ ] HTTPS in front, HSTS comes from the app automatically
- [ ] Database private, TLS on, two users with the least privilege
- [ ] `.env` and keys volume backed up, not in git
- [ ] `ReverseProxy__KnownNetworks`, `AllowedHosts` set
- [ ] A test sign-up, email confirmation, authenticator enrollment, and a restore test done
