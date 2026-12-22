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

To see what the migration tool would do without changing anything: `docker compose --profile tools run --rm migrate --dry-run`.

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

       scripts/apply-migrations.sh --host db.internal --user jobtracker_migrate --database jobtracker \
         --ssl-args "--ssl-ca=/path/ca.crt --ssl-verify-server-cert" --dry-run      # look first
       ...same command without --dry-run...

   It asks for the password (or reads `DB_PASSWORD` for automation). `--help` lists every option.

5. Run the app image with `ConnectionStrings__Runtime` set to the runtime user's string (from a secrets file or your
   orchestrator, not from a file in the repository), plus the other settings from the README table.

## Option C: run the published app directly with dotnet (no Docker)

The Dockerfile and compose files are only for Option A. Nothing from the repository other than the publish output goes to the
server in this option.

1. Publish a framework-dependent build: `dotnet publish src/JobTracker.Web -c Release` (in Rider: the "Publish to custom
   server" run configuration). The output lands in a `publish` folder inside the project (`src/JobTracker.Web/publish`; it is
   git-ignored and is not picked up by builds). The application is `JobTracker.Web`: its output already contains
   `JobTracker.Application`, `JobTracker.Data`, every dependency, `wwwroot`, and `appsettings.json` (about 78 files), so it is
   the one thing to upload. Publishing `JobTracker.Application` or `JobTracker.Data` instead publishes the same complete
   application into that project's own `publish` folder, so a run configuration that points at either one still uploads the
   whole app and never a library on its own. The output does not hold `appsettings.Example.json`, the Dockerfile, `db/`,
   `docs/`, or the tests. (`dotnet publish -o <folder>`, or a folder chosen by the IDE, overrides the default.)
2. Upload the output to the server folder, **without deleting** what is already there: the server keeps its own settings
   (see below) next to the app and a re-upload must not remove them.
3. The server needs the .NET 10 ASP.NET Core runtime. Start it with `dotnet JobTracker.Web.dll` from that folder, under a
   service manager so it restarts (and remember that every restart locks all vaults until each user signs in again).
4. Settings live on the server, never in the upload. `dotnet user-secrets` (your connection string and email settings on your
   own machine) is read **only in the Development environment**, so on the server those values go in an environment file that
   systemd loads: copy [`deploy/jobtracker.env.example`](../deploy/jobtracker.env.example) to `/etc/jobtracker/jobtracker.env`
   (root-only, mode 600: systemd reads it before dropping privileges) and fill it in. Production will not start without
   `ConnectionStrings__Runtime`, `Email__FromAddress`, `Resend__ApiKey` and `DataProtection__KeysPath` (a persistent private
   folder outside the app folder, so an upload never touches it). It also needs `ASPNETCORE_URLS`, and you should set
   `AllowedHosts`, `Reminders__SiteUrl` and the `Privacy__*` facts. The README table lists everything else.
5. Run it as a service: [`deploy/jobtracker.service.example`](../deploy/jobtracker.service.example) goes in
   `/etc/systemd/system/jobtracker.service`, with `EnvironmentFile=/etc/jobtracker/jobtracker.env` and `StateDirectory=jobtracker`.
   After uploading a new version run `sudo systemctl restart jobtracker`.
6. Apply database changes from your workstation with `scripts/apply-migrations.sh --host ... --user jobtracker_migrate
   --database jobtracker` before starting a new version (see "Safe migrations"). The app never changes the schema itself.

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
- User content is already encrypted in the database (see [encryption.md](encryption.md)), so a stolen backup shows
  ciphertext. The keys that open it are derived from users' passwords and exist nowhere on your server: nothing you back up
  can restore a forgotten password, and restoring an old backup does not bring back data a user erased. Set
  `Privacy__BackupRetentionDays` to what you really do, because the privacy page quotes it.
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
- Every restart locks every vault: users enter their password once afterwards (the keys are held in memory only). Restart
  at quiet times.
- `Reminders__SiteUrl`: your public address, so reminder emails can link to the dashboard.
- `Privacy__ContactEmail`, `Privacy__BackupRetentionDays`, `Privacy__SourceCodeUrl`: shown on the `/Privacy` page.
- Argon2 uses tens of MiB per sign in. The defaults (64 MiB, 3 passes) suit a small server; concurrent hashing is capped.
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
