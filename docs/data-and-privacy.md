# Your data: export, import, custom fields, retention

## Dashboard

Signing in with the second step opens the dashboard: counts per status (each links to the filtered list), the
applications that need a follow-up (follow-up date today or earlier, and not Accepted, Rejected, Withdrawn, or
Ghosted), follow-ups coming in the next 7 days, and recent timeline entries and updates. "Today" is the UTC date.

## CSV export and import

- Export: Applications, then Export CSV. The file is UTF-8 with a byte order mark so Excel reads accents correctly.
  Your custom fields are extra columns named after the field.
- Import: Applications, then Import CSV. The first row is a header. `Company` and `Job title` are required. Other
  columns: Posting URL, Source, Location, Employment type, Work arrangement, Pay from, Pay to, Pay period, Currency,
  Status, Date applied, Follow-up date, Notes, and any custom field by name. Common spellings are accepted (for
  example `Employer`, `Position`, `Min pay`, `Full-time`, `On-site`, `3/14/2026`). The Applications page links a template.
- The import is all or nothing. Every row is checked first, and one problem (reported with its row number)
  imports nothing, so you never end up half imported. Limits: 2 MB and 5000 rows per file.
- Spreadsheet safety: a cell that starts with `=`, `+`, `-`, or `@` could run as a formula when opened in Excel or
  Google Sheets. Export puts an apostrophe in front of such cells, and import removes it again, so your data
  round-trips unchanged. Do not remove the apostrophe in a spreadsheet you intend to share.

## Download my data

Needs an unlocked vault (the export is decrypted for you). Security, then Your data, then Download my data. You get a ZIP with `applications.csv` (importable),
`contacts.csv`, `interactions.csv`, and `account.json` (email, when the account was made, passkey names, linked
sign-in names, custom field definitions, counts). It never includes password hashes, authenticator keys,
recovery codes, or passkey keys.

## Custom fields

Settings, then Custom fields. Each user can define up to 20 fields of type Text, Number, Date, Yes/No, or a
Select with their own choices. Definitions are rows in a shared table scoped to the user (not tables per user),
and each application stores its values as a JSON object keyed by field. Every value is checked against its field's
type, and a value for a field you do not own is rejected. Deleting a field removes its values. Names cannot clash
with the built-in columns, so every field has an unambiguous CSV column.

## Account deletion and retention

Security, then Your data, then Delete my account. It needs typing DELETE plus proof that you are the owner: your
password if the account has one, otherwise a link emailed to the account's address (so a browser left open cannot
delete a passkey or social-login account). The account row is removed and the database deletes everything that references it (applications, contacts,
timeline, custom fields, passkeys, linked sign-ins) in the same step. You get a confirmation email.

Your content is encrypted while it is stored ([encryption.md](encryption.md)), so even the backups only hold ciphertext
and the keys are not in them. Deleting the account also removes the key material.

Operators: deletion applies to the live database immediately, but your database backups keep older copies until
they rotate out. Pick a backup retention you are comfortable stating to users (for example 30 days), tell users, and
make sure restoring a backup does not resurrect deleted accounts without re-applying deletions. No application data
is written to logs: request logging stays at Warning so form values and tokens are never logged.
