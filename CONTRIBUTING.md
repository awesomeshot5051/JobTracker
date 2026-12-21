# Contributing

Thanks for helping. This is a small project with a strong rule: users' job search data is private, so changes are
judged by whether they keep it that way.

## Setup

You need the .NET 10 SDK and Docker (the tests start a throwaway MariaDB with it).

    dotnet build        # warnings are errors
    dotnet test         # starts MariaDB in Docker; the first run pulls the image

To run the app you need a MariaDB database. The README quickstart uses Docker Compose. Store settings with
`dotnet user-secrets`, never in files that git tracks. Use `--seed-demo` for sample data (see README).

## Ground rules

- **Tests with every change.** Behavior changes need a test. Security rules need a test that fails if the rule is removed.
- **Tenant isolation is not optional.** New tables that hold user data implement `ITenantOwned`, reference the user with
  cascade delete, and get a global query filter. Read [docs/tenant-isolation.md](docs/tenant-isolation.md). Never use
  `IgnoreQueryFilters`, `Find`, or raw SQL in application code. A test scans for them.
- **No inline script or style, no third-party origins.** The Content-Security-Policy is strict on purpose. Put scripts in
  `wwwroot/js` and styles in `wwwroot/css`, using the CSS variables in `theme.css` (no literal colors in `site.css`).
- **Migrations:** `dotnet ef migrations add Name --project src/JobTracker.Data --startup-project src/JobTracker.Web`, then
  generate the matching SQL file in `db/` (see [docs/migrations.md](docs/migrations.md)). A test fails if they drift.
- **Secrets and personal data never go in the repository,** including examples, tests, and screenshots.
- **Writing:** plain language, and no em dashes anywhere (code comments, docs, UI text, commit messages). A test checks the files.

## Pull requests

Keep them focused. Describe what and why. CI must pass: build, tests, and the vulnerable-package check.

## Reporting security problems

Not in a public issue. See [SECURITY.md](SECURITY.md).
