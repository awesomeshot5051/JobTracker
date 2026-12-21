# JobTracker

An open-source, multi-user job application tracker built with ASP.NET Core (.NET 10), Razor Pages, and MariaDB.
This repository is under active development. The full README (features, configuration table, provider setup,
deployment) arrives in a later phase.

## Status

Phase 1 (scaffold): sign up, email confirmation, sign in, password reset, themed layout, health checks.
Two-factor authentication, passkeys, social sign-in, and the tracker itself come in later phases.

## Local development

Requirements: .NET 10 SDK, Docker (tests only), and a MariaDB database you can reach.

Store settings with user-secrets, never in files that get committed:

    cd src/JobTracker.Web
    dotnet user-secrets set "ConnectionStrings:Runtime" "Server=...;Database=jobtracker;Uid=...;Pwd=...;SslMode=Required;"
    dotnet user-secrets set "Email:FromAddress" "noreply@example.com"
    # Optional in development: without a Resend key, emails print to the console instead of being sent.
    dotnet user-secrets set "Resend:ApiKey" "re_..."

Create the schema by applying a generated script, see [docs/migrations.md](docs/migrations.md). Then run:

    dotnet run --project src/JobTracker.Web

See `src/JobTracker.Web/appsettings.Example.json` for every setting with placeholder values.

## Tests

    dotnet test

Integration tests start a throwaway MariaDB container with Docker and apply the real migrations to it.

## License

MIT, see [LICENSE](LICENSE).
