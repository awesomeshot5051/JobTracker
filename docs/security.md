# Security notes

## Two-factor authentication is mandatory

- Every page requires a signed-in user whose session completed a second factor. This is the ASP.NET Core
  fallback authorization policy, so a new page is protected unless it opts out. Identity adds the claim
  `amr=mfa` when a user finishes an authenticator code or recovery code sign in. The auth cookie is signed
  with the Data Protection keys, so the claim cannot be forged.
- A user with no second factor enrolled gets only a password session. Every page redirects them to
  `/Account/Manage/EnableAuthenticator`, the only page besides sign out that accepts a password-only session.
- Allowed methods: authenticator app (TOTP), recovery codes, and user-verified passkeys. A passkey sign in is
  already two factors (the device plus a fingerprint, face, or PIN), so it opens the app directly. Email codes are
  not allowed, because email is weaker than TOTP.
- Once a user has any factor, a password-only session cannot enroll another one: it must prove an existing one
  first. Otherwise a stolen password could be used to add the attacker's own authenticator or passkey.
- Setting up a new authenticator app signs the user back down to a password session until they enroll again.
- Recovery codes are shown once, when generated, and never stored in a cookie or TempData.

## Browser hardening

- Strict Content-Security-Policy: scripts, styles, images, fonts, and connections only from the site itself.
  There is no inline script or style anywhere. Frames are denied, forms may only post back to the site.
  A new feature that needs an inline script or a third-party origin must change the policy on purpose.
- Also set: `X-Content-Type-Options`, `X-Frame-Options`, `Referrer-Policy: no-referrer`, `Permissions-Policy`,
  `Cross-Origin-Opener-Policy`, `Cross-Origin-Resource-Policy`, and `Cache-Control: no-store` on dynamic pages.
- HSTS for one year including subdomains, outside Development. Auth cookies are `Secure`, `HttpOnly`, `SameSite=Lax`.
- Antiforgery tokens are validated automatically on every Razor Pages POST.

## Abuse limits

- Sign-in, sign-up, password reset, confirmation, and 2FA pages accept 10 POSTs per client IP per minute.
  Reading a page is never limited. Everything is capped at 300 requests per IP per minute. Over the limit: HTTP 429
  with `Retry-After`.
- The app sends at most 3 emails per address per hour, so it cannot be used to email-bomb someone. The
  response looks identical either way, so the limit does not reveal whether an account exists.
- The limits only work per person if the app sees the real client IP. Set `ReverseProxy:KnownNetworks` to the
  network your tunnel or proxy connects from (for example the Docker network of `cloudflared`). If it is empty,
  every visitor shares the proxy's address and one bucket.
- Accounts lock for 15 minutes after 5 wrong passwords or wrong authenticator codes.

## Keys and secrets

- Data Protection keys live in the directory from `DataProtection:KeysPath`. Production refuses to start
  without it. Mount a persistent volume, restrict it to the app user, and back it up: losing it signs everyone
  out and invalidates pending email links. Never commit it.
- Secrets (database password, Resend key) come from user-secrets in development and environment variables in
  production. Request logging for `Microsoft.AspNetCore` stays at Warning, because email links carry tokens in
  the query string and information-level request logs would record them.

## Passwords and encryption

- Passwords are stored as Argon2id (PHC string format). Hashes from the previous default hasher still verify and are
  replaced at the next sign in. Passwords that appear in known breaches are refused at sign up and on reset.
- User content is encrypted at rest with a key only the user can open: see [encryption.md](encryption.md). That page also
  lists what this does not protect against (an operator who changes the running code, weak passwords, metadata).
- The unlock, recovery-key, and erase pages share the sign-in rate limit, and wrong attempts count toward the account lockout.

## Known limits

- The very first factor of an account is enrolled from a password-only session, because there is nothing else to
  prove yet. Whoever holds the password first could enroll a device. Mitigations: the owner is emailed a
  security notice whenever an authenticator app or passkey is added or reset, recovery codes are regenerated, and
  once any factor exists no password-only session can add another. Enroll right after confirming your email.

- Resetting a forgotten password without the recovery key erases the user's saved data (that is the point: nobody can
  open it for them). Because the emailed link only proves access to the mailbox, erasing also needs a valid authenticator
  code or recovery code for accounts that have an authenticator app. A passkey-only account has nothing to ask for here, so
  someone with only that mailbox could erase (not read) its data.
- A valid authenticator code can be reused inside its 30 second window. Lockout slows guessing but does not
  stop replay of a code someone watched you type.
- Existing sessions stay valid until the security stamp is revalidated (about every 30 minutes after a
  credential change).
