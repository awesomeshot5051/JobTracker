# Sign-in providers and passkeys

Every provider is optional. A provider appears on the sign-in page only when both its `ClientId` and
`ClientSecret` are set. Store them with user-secrets in development and environment variables in production,
for example `Authentication__Google__ClientId` and `Authentication__Google__ClientSecret`. Nothing here costs money.

Replace `https://jobs.example.com` with your public address. In development use `https://localhost:7180`.

## Redirect (callback) addresses to register

- Google: `https://jobs.example.com/signin-google`
- Microsoft: `https://jobs.example.com/signin-microsoft`
- Facebook: `https://jobs.example.com/signin-facebook`
- LinkedIn: `https://jobs.example.com/signin-linkedin`

Behind a proxy or tunnel, the app builds these from the public host. It needs `ReverseProxy:KnownNetworks`
set so it trusts the forwarded host and scheme (see docs/security.md).

## Google (free)

1. Open the Google Cloud console, create a project, then go to APIs and Services, then OAuth consent screen.
   Choose External, fill in the app name and your email, and add the scopes `openid`, `email`, `profile`.
2. Under Credentials create an OAuth client ID of type Web application. Add the redirect address above.
3. Copy the client ID and secret into `Authentication:Google:ClientId` and `ClientSecret`.
4. While the consent screen is in Testing mode only listed test users can sign in. Publish it to open it up.
   Basic scopes do not need Google's app review.

## Microsoft (free)

1. In the Entra admin center (portal.azure.com) go to App registrations, then New registration.
2. Supported account types: "Personal Microsoft accounts and accounts in any organizational directory".
3. Add a Web redirect address (above). Under Certificates and secrets create a client secret and copy its value
   (not the secret ID).
4. Copy the Application (client) ID and the secret into `Authentication:Microsoft:ClientId` and `ClientSecret`.

## LinkedIn (free)

1. At developer.linkedin.com create an app. It needs a LinkedIn Company Page to attach to (a page you make for it is fine).
2. In the app's Products tab, request "Sign In with LinkedIn using OpenID Connect". It is self-serve and free.
3. On the Auth tab add the redirect address above and copy the Client ID and Primary Client Secret into
   `Authentication:LinkedIn:ClientId` and `ClientSecret`.
4. The app name cannot contain the word "LinkedIn".

## Facebook (free, may need review)

1. At developers.facebook.com create an app of type Consumer (or Authenticate and request data).
2. Add the Facebook Login product and put the redirect address in Valid OAuth Redirect URIs.
3. Copy the App ID and App Secret into `Authentication:Facebook:ClientId` and `ClientSecret`.
4. In development mode only app roles (you and testers you add) can sign in. Going public needs the app switched
   to Live, which asks for a privacy policy URL, and the `email` permission may need review.

## Not supported

- Apple needs a paid developer account ($99 a year), so it is left out.
- Indeed offers no public sign-in for third-party sites (its OAuth is for approved partners), so it is left out.

## How accounts are joined

An external sign in never joins an existing account on an email match alone:

- Google and LinkedIn mark the address `email_verified`. If the provider verified it and the existing account
  confirmed the same address, the two are joined.
- Microsoft and Facebook do not prove ownership of the address. A new account made through them must confirm
  the address by email before it works, and an existing account is never joined (its owner gets an email instead).
- If an account for that address was created but never confirmed, and a provider that verifies email proves
  ownership, the account is taken over: its password is removed, other sessions end, and the provider is linked.
  That stops someone pre-registering your address.
- The sign-up kill switch (`Registration:Enabled`) also stops new accounts made through a provider.
- A provider sign in still needs the second factor, like a password sign in.

## Passkeys

- A passkey must be user-verified (fingerprint, face, or device PIN). A user-verified passkey counts as the
  second factor, so signing in with one opens the app directly.
- Users can add up to 10 passkeys from Security, then Passkeys. The first factor of a brand new user can be a
  passkey instead of an authenticator app.
- Once a user has any second factor, a password-only session cannot add another one. It must prove the existing
  factor first, so a stolen password cannot be used to enroll an attacker's device.
- Passkeys are bound to the site's host name. Set `Authentication:PasskeyServerDomain` if the proxy does not
  pass the public host name through. Changing the domain later invalidates existing passkeys.
- Browsers need the WebAuthn JSON helpers (Chrome 129+, Safari 18.4+, Firefox 133+, and equivalents).
  Older browsers see a disabled button with a message and can use a password plus authenticator app instead.
