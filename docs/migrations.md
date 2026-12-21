# Database migrations

JobTracker uses Oracle's `MySql.EntityFrameworkCore` provider against MariaDB. On MariaDB that provider's
`Database.Migrate()` crashes while taking its migration lock, and `dotnet ef migrations script --idempotent`
emits SQL Server style `IF ... BEGIN` blocks that MariaDB rejects. So the app never migrates itself.
Migrations are plain SQL scripts that you review and apply with a separate migration user.

## Two database users

- Runtime user (`jobtracker_app`): `SELECT, INSERT, UPDATE, DELETE` on the application database. No DDL.
- Migration user (`jobtracker_migrate`): `CREATE, ALTER, DROP, INDEX, REFERENCES` plus the data privileges,
  used only while applying a script. Do not give it to the running app.

## Generate a script

Install the EF tool once (a local tool path keeps it out of the repo):

    dotnet tool install dotnet-ef --version 10.0.* --tool-path ~/.cache/jobtracker/tools

Generate a script for a fresh database (all migrations):

    ~/.cache/jobtracker/tools/dotnet-ef migrations script \
      --project src/JobTracker.Data --startup-project src/JobTracker.Web -o migrate.sql

Generate an upgrade script between two migrations (replace the names):

    ~/.cache/jobtracker/tools/dotnet-ef migrations script FromMigration ToMigration \
      --project src/JobTracker.Data --startup-project src/JobTracker.Web -o upgrade.sql

Generating a script does not connect to any database.

## Apply a script

Back up first, read the script, then apply it with the migration user:

    mariadb -h <db-host> -u jobtracker_migrate -p jobtracker < migrate.sql

Never apply a script that has already been applied: it is not idempotent. Check
`SELECT MigrationId FROM __EFMigrationsHistory;` first.
