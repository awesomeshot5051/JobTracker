# Encryption: why the operator cannot read your data

What a user saves (applications, notes, contacts, timeline, custom fields) is encrypted before it reaches the
database, with a key that only the user's password (or a recovery key) can open. Someone who owns the database server,
a backup, or the disk sees only ciphertext. This page is the design. The user-facing version is the `/Privacy` page.

## The keys

    password or vault passphrase --Argon2id--> key A --AES-256-GCM wraps--+
                                                                           +--> data key (random, 256 bit)
    recovery key (160 random bits) --HKDF--> key B --AES-256-GCM wraps-----+

- The **data key** is random and per user. It encrypts every stored value. It is never stored as it is.
- It is stored twice in the `UserVaults` table, wrapped by key A (from the password) and by key B (from the recovery key).
  Either one opens it. Nothing else does: there is no master key, no escrow, no administrator override. A test scans the
  source for such words and for any code outside `VaultService` that touches the table.
- Key A uses **Argon2id** (64 MiB, 3 passes by default; settings are stored with each vault so they can be raised later) and
  a random 16-byte salt per vault. Key B comes from a recovery key that already has full entropy, so a fast HKDF is enough.
- A wrapped key is bound (as GCM associated data) to its user and purpose, so a wrapped key cannot be copied to another user
  or used as the other kind of wrap.

## The stored values

A value looks like `jt1.` followed by base64url of nonce (12 bytes), ciphertext, and tag (16 bytes). `jt1` is the format
version: a future algorithm gets `jt2` and old rows stay readable. Every value is bound to its **table, column, owner, and row
id** as associated data, so a ciphertext copied to another row, another column, or another user fails to decrypt (tests
cover all three, and tampering with any byte, and the wrong key).

Encrypted: company, job title, posting link, source, location, pay amounts, notes, custom field values and names, contact
fields, timeline text. Left readable (because the server needs them without the key): ids, the owner id, status,
employment type, work arrangement, the dates, pay period and currency, the timeline entry's type and time, and the
account's own data (email, password hash, authenticator key, passkey public keys).

## Where it happens

In the `DbContext` (`ApplicationDbContext.Encryption.cs`), not in each service, so a new query cannot forget it:

- **Reads:** a materialization interceptor decrypts every entity as a query creates it (tracked, no-tracking, and `Include`).
- **Writes:** `SaveChanges` encrypts every changed encrypted property (only those that changed, so untouched columns keep
  their ciphertext), then a final check refuses to send any value that is not in the envelope format.
- **No key, no data:** without an unlocked key a read or write throws `VaultLockedException`. A value that is not in the
  envelope format throws `VaultDataException` instead of being shown.

A column is encrypted by marking it `.IsEncrypted()` in the model. Tests fail when a text column is neither encrypted nor
on the reviewed plain list, and when the encrypted columns differ from the ones the privacy page names. **Adding a new text
column means deciding on purpose**: encrypt it (and mention it on the page), or add it to the plain list and the page.

What this costs: the database can no longer search, sort, or index those columns. The service layer loads the user's rows
(a user has hundreds, not millions), decrypts them, and searches and sorts in memory. Custom field names are checked for
uniqueness the same way.

## The unlocked key

The unlocked data key lives in server memory only (`VaultSessionStore`), never in the database, a file, a log, or a cookie.
The browser holds a random 256-bit session id in a `HttpOnly`, `Secure`, `SameSite=Lax` cookie (`jt-vault`), which is useless
without the sign-in cookie of the same user. It ends at sign out, "Lock my vault now", a password reset, an account deletion,
`Vault:IdleTimeoutMinutes` (default 8 hours), or a **server restart**. After that the user meets the unlock page.

- Password accounts: signing in with the password unlocks the vault in the same step (the key is derived from the password
  that was just checked). Signing in with a passkey or a social account has no password, so the unlock page asks for it.
- Accounts without a password (passkey or social sign-in) choose a separate **vault passphrase** at setup.
- A page filter sends every signed-in user without an unlocked vault to setup or unlock. Only the sign-in, security, and
  vault pages work locked. The list is a test, so a new page that shows data is gated unless someone exempts it on purpose.

## Setup, recovery, and loss

1. **Setup** (first sign in, and for accounts from before encryption): enter the password (or choose a passphrase). The keys
   are made in memory and the **recovery key is shown once**. Nothing is stored until the user types the recovery key back, so a
   vault never exists without its owner having been shown how to recover it. Old plain rows are encrypted in the same
   transaction.
2. **Forgot the password:** the reset page asks for the **recovery key first** (the vault is re-locked under the new password,
   nothing is lost). Without it the only way forward is to type `ERASE MY DATA` (and, for an account with an authenticator app,
   a valid code or recovery code, so that someone with only the mailbox cannot destroy data). Nothing changes until one of the
   two is given. A wrong recovery key counts toward the account lockout.
3. **Forgot a separate passphrase:** the unlock page offers the recovery key first, then `/Vault/Reset` (typed phrase, plus the
   password if the account has one).
4. A new recovery key can be made at `/Vault/Manage` (it asks for the password or passphrase again, and the old key stops
   working only once the new one is confirmed).
5. There is no administrator override. If both the password and the recovery key are lost, the data cannot be recovered by
   anyone, including the operator.

## What this does not protect against

- **An operator who changes the running code.** The server handles the password while the user signs in (it is sent over
  HTTPS and derived into a key in memory). Code that logged it, or dumped the memory of the running process, could read the
  data of users who sign in afterwards. This design makes passive access (the database, backups, disks, a breach of the
  database server, the operator browsing) useless. It does not make an active, malicious operator impossible. Real
  end-to-end encryption does that, at the price of doing all the work in the browser. State this plainly to users: the
  privacy page does.
- **Weak passwords.** The password hash and the wrapped key both let someone with the database guess offline. Argon2id makes each
  guess expensive, passwords from known breaches are refused (Have I Been Pwned range API, only a 5-character hash prefix is
  sent), and 12 characters is the minimum, but a guessable password is still guessable.
- **The authenticator app's secret key**, which the server must read to check codes, is stored as the identity library
  stores it (not encrypted by this feature). Passkeys avoid this, because the server only holds a public key.
- **Metadata:** the number of applications, the dates, the statuses, and the sizes of values are visible.
- Someone with the **mailbox and no authenticator app on the account** (passkey-only) can still erase through the reset link.

## Operations

- Back up the database as before. Backups contain only ciphertext for user content. The keys that open it exist nowhere on the
  server, so **there is nothing to back up that restores a lost password**.
- After a restart every user enters their password once. Plan restarts accordingly.
- Passwords are hashed with Argon2id. Hashes from the older ASP.NET Core hasher still work and are upgraded at the next sign in.
- Settings: `Argon2:*`, `Vault:IdleTimeoutMinutes`, `PasswordSecurity:BreachCheckEnabled`, `Reminders:*`, `Privacy:*`
  (see the README table).

## Tests that matter

`EncryptionTests` (reads the MariaDB tables directly and fails if any typed content is readable, swaps and tampers with
ciphertext, converts old rows), `VaultServiceTests`, `VaultWebTests` (setup, unlock, restart, lockout, reset with recovery
key or erase, passkey accounts, the whole-database search after using the real pages), `CryptoTests`, `PrivacyTests`,
`ReminderTests`.
