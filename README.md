# JobTracker

An open-source, multi-user job application tracker built with ASP.NET Core (.NET 10), Razor Pages, and MariaDB.
This repository is under active development. The full README (features, configuration table, provider setup,
deployment) arrives in a later phase.

## Status

Done so far: sign up with email confirmation, password reset, mandatory two-factor authentication (authenticator
app with recovery codes, or passkeys), sign in with Google, Microsoft, LinkedIn, or Facebook (each optional), strict
browser security headers, rate limiting, themed layout, health checks.
The tracker: add, edit, search, filter, sort, and page through job applications, change status quickly, keep
contacts and a timeline per application. Every user's data is isolated (see [docs/tenant-isolation.md](docs/tenant-isolation.md)).
Also: a dashboard (status counts, follow-ups that are due, recent activity), CSV import and export, your own custom
fields, "download my data", and account deletion. See [docs/data-and-privacy.md](docs/data-and-privacy.md).

Security notes: [docs/security.md](docs/security.md). Provider and passkey setup: [docs/providers.md](docs/providers.md).

## Local development

Requirements: .NET 10 SDK, Docker (tests only), and a MariaDB database you can reach.

Store settings with user-secrets, never in files that get committed:

    cd src/JobTracker.Web
    dotnet user-secrets set "ConnectionStrings:Runtime" "Server=...;Database=jobtracker;Uid=...;Pwd=...;SslMode=Required;"
    dotnet user-secrets set "Email:FromAddress" "noreply@example.com"
    # Optional in development: without a Resend key, emails print to the console instead of being sent.
    dotnet user-secrets set "Resend:ApiKey" "re_..."

Create the schema by applying the scripts in `db/` in order, see [docs/migrations.md](docs/migrations.md). Then run:

    dotnet run --project src/JobTracker.Web

See `src/JobTracker.Web/appsettings.Example.json` for every setting with placeholder values.

## Tests

    dotnet test

Integration tests start a throwaway MariaDB container with Docker and apply the real migrations to it.

## License

MIT, see [LICENSE](LICENSE).
