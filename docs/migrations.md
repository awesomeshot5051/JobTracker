# Database migrations

JobTracker uses Oracle's `MySql.EntityFrameworkCore` provider against MariaDB. On MariaDB that provider's
`Database.Migrate()` crashes while taking its migration lock, and `dotnet ef migrations script --idempotent`
emits SQL Server style `IF ... BEGIN` blocks that MariaDB rejects. So the app never migrates itself.
Migrations are plain SQL scripts that you review and apply with a separate migration user.

## Two database users

- Runtime user (`jobtracker_app`): `SELECT, INSERT, UPDATE, DELETE` on the application database. No DDL.
- Migration user (`jobtracker_migrate`): `CREATE, ALTER, DROP, INDEX, REFERENCES` plus the data privileges,
  used only while applying a script. Do not give it to the running app.

## Ready-made scripts

The `db/` folder holds one script per migration, numbered in the order to apply them:

- `db/001_InitialIdentity.sql`: users, roles, passkeys (a brand new database starts here)
- `db/002_AddJobApplications.sql`: job applications, contacts, interactions (and widens `LockoutEnd` to microseconds)
- `db/003_AddCustomFields.sql`: custom field definitions and the per-application values column
- `db/004_AddEncryptionVault.sql`: the key table, wider text columns for encrypted values, an encrypted pay column, the
  reminder settings. It does not encrypt existing rows (the server has no key): each user's old rows are encrypted when they
  set up their vault at their next sign in. The unique index on custom field names is replaced by a plain one (names are
  encrypted, so the service enforces uniqueness). It is safe to apply before deploying the new code, but the new code needs it

Apply only the ones your database does not have yet. `SELECT MigrationId FROM __EFMigrationsHistory;` shows what is
applied. A test (`MigrationScriptTests`) fails if a script drifts from the model, and also applies them in order to an
empty MariaDB, so these files are safe to use as they are.

## Generate a script

Install the EF tool once (a local tool path keeps it out of the repo):

    dotnet tool install dotnet-ef --version 10.0.* --tool-path ~/.cache/jobtracker/tools

After adding a migration, regenerate the matching file in `db/`. The EF tool writes a UTF-8 byte order mark, which the
test tolerates but `mariadb` may not, so strip it:

    ~/.cache/jobtracker/tools/dotnet-ef migrations script PreviousMigration NewMigration \
      --project src/JobTracker.Data --startup-project src/JobTracker.Web -o db/003_Name.sql
    sed -i '1s/^\xEF\xBB\xBF//' db/003_Name.sql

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
