# JobTracker

A private, multi-user job application tracker. Keep every application, contact, and conversation in one place,
see what needs a follow-up, and take your data with you whenever you like. Built with ASP.NET Core (.NET 10),
Razor Pages, and MariaDB. Open source under the MIT license.

<!-- Screenshots: add images to docs/images/ and link them here. -->
> Screenshots: _to be added_ (dashboard, application list, application details).

## Features

**Tracking**
- Applications with company, title, posting link, source (where you found it), job location, full or part time,
  remote, hybrid, or on-site, pay range, dates, and notes
- Statuses: Saved, Applied, Screening, Interviewing, Offer, Accepted, Rejected, Withdrawn, Ghosted (quick change from the list)
- Contacts per application, and a timeline of emails, calls, interviews, and notes
- Search, filters, sorting, and paging; a Kanban board by status; a layout that works on a phone
- Dashboard: counts by status, follow-ups that are due, recent activity
- Your own custom fields (text, number, date, yes/no, or a pick list)
- CSV export and all-or-nothing CSV import, "download my data" (ZIP), and full account deletion

**Accounts and security**
- Email and password with email confirmation and password reset (Resend)
- Two-factor authentication is mandatory: an authenticator app with recovery codes, or passkeys
- Sign in with Google, Microsoft, LinkedIn, or Facebook (each optional, off until you add its keys)
- **Your content is encrypted so the operator cannot read it**: applications, notes, contacts, timeline, and custom fields
  are encrypted with a key only your password (or recovery key) opens, and the key lives only in server memory while you are
  signed in ([docs/encryption.md](docs/encryption.md), and the `/Privacy` page says exactly what is and is not covered)
- Passwords are stored with Argon2id, and passwords found in known breaches are refused
- Optional follow-up reminder emails that never name a company or contact
- Strong isolation between users, enforced in four layers and tested by trying to break it
- Strict Content-Security-Policy, rate limits, secure cookies, no secrets in logs

## Quickstart (Docker)

Requirements: Docker with Compose.

    cp .env.example .env              # set the passwords and your Resend key and from address
    docker compose up -d --build
    docker compose --profile tools run --rm migrate    # creates the tables

Open http://127.0.0.1:8080, create an account, confirm it from the email, and set up your second step.
Real emails need a Resend account with a verified domain: [docs/deployment.md](docs/deployment.md) also covers a
Cloudflare tunnel, nginx or Caddy, and using your own MariaDB server.

## Local development

Requirements: .NET 10 SDK, Docker (for the tests), and a MariaDB database.

    cd src/JobTracker.Web
    dotnet user-secrets set "ConnectionStrings:Runtime" "Server=localhost;Port=3306;Database=jobtracker;Uid=...;Pwd=...;SslMode=Disabled;"
    dotnet user-secrets set "Email:FromAddress" "noreply@example.com"
    # Optional in development: without a Resend key, emails print to the console instead of being sent.
    dotnet user-secrets set "Resend:ApiKey" "re_..."

Create the tables by applying the scripts in `db/` (`scripts/apply-migrations.sh --host ... --user ... --database ...`, see [docs/migrations.md](docs/migrations.md)),
then:

    dotnet run --project src/JobTracker.Web --launch-profile https

Sample data for a local database only (refuses to run in any other environment, prints a random password once):

    dotnet run --project src/JobTracker.Web -- --seed-demo

Tests (they start a throwaway MariaDB container): `dotnet test`

## Configuration

Settings come from `appsettings.json`, user-secrets (development), and environment variables (production).
In environment variables use `__` for `:`, for example `Email__FromAddress`. `src/JobTracker.Web/appsettings.Example.json`
shows every setting with placeholders.

| Setting | Required | Default | What it does |
| --- | --- | --- | --- |
| `ConnectionStrings:Runtime` | yes | none | MariaDB connection for the running app (least-privilege user). Secret. |
| `Email:FromAddress` | yes | none | Sender address, on a domain verified in Resend |
| `Email:FromName` | no | `JobTracker` | Sender display name |
| `Resend:ApiKey` | production | none | Resend API key. Secret. Without it, development prints emails to the console and production refuses to start |
| `DataProtection:KeysPath` | production | per-user folder in development | Folder for the sign-in cookie keys. Use a persistent, private volume |
| `Registration:Enabled` | no | `true` | `false` closes sign-up (admin kill switch), including through social sign-in |
| `ReverseProxy:KnownNetworks` | behind a proxy | none (loopback only) | CIDR ranges allowed to set `X-Forwarded-*` headers, for example `172.16.0.0/12` |
| `AllowedHosts` | production | `*` | Host names the app answers to |
| `RateLimiting:AuthPermitLimit` | no | `10` | Sign-in, sign-up, reset, and 2FA POSTs per client IP per window |
| `RateLimiting:AuthWindowSeconds` | no | `60` | Window for the limit above |
| `RateLimiting:ImportPermitLimit` | no | `30` | CSV uploads per client IP per window |
| `RateLimiting:GlobalPermitLimit` | no | `300` | All requests per client IP per window |
| `RateLimiting:GlobalWindowSeconds` | no | `60` | Window for the limit above |
| `RateLimiting:EmailPerAddressLimit` | no | `3` | Emails the app will send to one address per window |
| `RateLimiting:EmailWindowMinutes` | no | `60` | Window for the limit above |
| `Authentication:PasskeyServerDomain` | no | request host | Domain passkeys are bound to. Set it if the proxy hides the public host |
| `Authentication:{Google,Microsoft,Facebook,LinkedIn}:ClientId` and `:ClientSecret` | no | none | Turns a provider on when both are set. Secret. See [docs/providers.md](docs/providers.md) |
| `Argon2:MemoryKiB`, `Argon2:Iterations`, `Argon2:Parallelism` | no | `65536`, `3`, `1` | Cost of Argon2id for passwords and for the key that locks each vault. New hashes use it, old ones are upgraded at sign in |
| `Vault:IdleTimeoutMinutes` | no | `480` | How long an unlocked vault stays unlocked without activity. A restart always locks it |
| `PasswordSecurity:BreachCheckEnabled` | no | `true` | Refuse passwords from known breaches (Pwned Passwords range API, sends only a 5-character hash prefix). Skipped if the service is down |
| `Reminders:Enabled` | no | `true` | Master switch for the follow-up reminder sender (users opt in themselves) |
| `Reminders:SiteUrl` | no | none | Public address of the site, for the link in reminder emails. Without it the email has no link |
| `Reminders:CheckIntervalMinutes` | no | `60` | How often the sender checks |
| `Privacy:ContactEmail`, `Privacy:BackupRetentionDays`, `Privacy:SourceCodeUrl` | no | none | Facts the `/Privacy` page states about your installation. Set them honestly |
| `ASPNETCORE_ENVIRONMENT` | no | `Production` in the image | `Development` enables console emails and `--seed-demo` |
| `JOBTRACKER_MIGRATION_CONNECTION` | no | none | Only for the EF tooling that generates migration scripts. Never used at runtime |

Docker Compose reads the database passwords, `RESEND_API_KEY`, `EMAIL_FROM_ADDRESS`, and the rest from `.env`
(see `.env.example`) and social sign-in keys from `.env.providers` (see `.env.providers.example`).

## Architecture

    src/
      JobTracker.Web          Razor Pages UI, security middleware, endpoints (the only runnable project)
      JobTracker.Application  Services: applications, contacts, timeline, custom fields, CSV, export,
                              dashboard, email, identity setup, external sign-in rules
      JobTracker.Data         EF Core model, DbContext with tenant isolation, migrations
    tests/JobTracker.Tests    Unit and integration tests (a real MariaDB in Docker, a software passkey device)
    db/                       One SQL script per migration. This is what you apply to a server
    scripts/                  Migration tool and database user setup
    deploy/                   nginx, Caddy, and Cloudflare tunnel samples

The web app talks to MariaDB directly through EF Core (the Oracle `MySql.EntityFrameworkCore` provider). The app never
migrates its own schema: its database user cannot, and migrations are reviewed SQL scripts. A versioned REST API could be
added later on top of the same services.

More detail: [docs/security.md](docs/security.md), [docs/tenant-isolation.md](docs/tenant-isolation.md),
[docs/providers.md](docs/providers.md), [docs/data-and-privacy.md](docs/data-and-privacy.md),
[docs/migrations.md](docs/migrations.md), [docs/deployment.md](docs/deployment.md), [docs/encryption.md](docs/encryption.md).

## Privacy and retention

Job search data is private. It is only ever shown to its owner, never written to logs, encrypted before it is stored (the
operator cannot read it: [docs/encryption.md](docs/encryption.md)), and deleting an account removes it from the live
database at once. Operators should state how long database backups are kept (see the retention notes in
[docs/data-and-privacy.md](docs/data-and-privacy.md) and set `Privacy:BackupRetentionDays`).

**Upgrading an existing installation:** apply `db/004_AddEncryptionVault.sql`. Existing users keep working: at their next
sign in they are asked to set up their vault, and the data they already have is encrypted in that step. After a restart,
users enter their password once to unlock.

## Contributing and security

See [CONTRIBUTING.md](CONTRIBUTING.md) and [SECURITY.md](SECURITY.md). Report vulnerabilities privately, not in an issue.

## License

MIT, see [LICENSE](LICENSE). The logo files in `src/JobTracker.Web/wwwroot/img` belong to England Technologies and are not
covered by the license. Replace them if you fork.
