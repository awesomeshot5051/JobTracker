# Tenant isolation

Every user's applications, contacts, and interactions belong to that user alone. The rule is enforced in four
independent layers, so a mistake in one does not expose data.

1. **Global query filters.** `ApplicationDbContext` filters every tenant entity by the signed-in user's id
   (`ICurrentUser`). Plain reads, searches, and `Include`d navigations all see only the current user's rows. With
   nobody signed in the filter matches nothing.
2. **Explicit ownership in the services.** `JobApplicationService`, `ContactService`, and `InteractionService`
   name the user in every query as well, and reach a contact or interaction only through its own application.
   "Not found" and "not yours" are indistinguishable, so a guessed id reveals nothing.
3. **The context guards writes.** `SaveChanges` stamps new rows with the current user, refuses to save any tenant
   row without a signed-in user, refuses to modify or delete a row the user does not own, and refuses to change
   a row's owner.
4. **The database.** Every tenant table has a foreign key to the user with `ON DELETE CASCADE`, so deleting an
   account removes all of its data. Contacts and interactions reference their application by `(Id, UserId)`, so the
   database itself rejects a child that points at another user's application.

## Rules for new code

- Every new table that holds user data implements `ITenantOwned`, has a `UserId` foreign key with cascade delete,
  and gets a global query filter. A test (`Every_tenant_entity_has_a_global_query_filter`) fails otherwise.
- Never use `IgnoreQueryFilters`, `Find`/`FindAsync` (they skip the filters), or raw SQL in application code. A test
  (`Application_code_never_bypasses_the_isolation_mechanisms`) scans the source and fails if they appear.
- Every new text column on a user-owned table is either marked `.IsEncrypted()` or added, on purpose, to the reviewed
  plain-text list in `EncryptionTests` and to the privacy page. Encrypted columns cannot be searched, sorted, or indexed in
  SQL: do that in the service after the rows are loaded (see `JobApplicationService.ListAsync`).
- Work that is not a web request and has to act for one user (vault setup and erase, reminders) uses
  `ApplicationDbContext.ForUser(...)`, which is still tenant-filtered. It is not a way around the filters.
- Take ids from the route and always fetch through a service, never trust an id from a form without re-checking
  ownership.

## Tests

`TenantIsolationTests` (database level) and `ApplicationsWebTests` (HTTP level) cover: listing and searching,
guessed ids on every page and handler, a child reached through the wrong parent, direct tampering through the
context, no signed-in user, cascade deletes, and the forbidden-API scan.
