# Security policy

JobTracker stores people's private job search data, so security reports are taken seriously.

## Reporting a vulnerability

Please do **not** open a public issue for a security problem.

1. Use GitHub's private vulnerability reporting: on the repository page choose **Security**, then **Report a vulnerability**.
2. If that is not available, contact the maintainer privately through the contact details on their GitHub profile.

Include what you found, how to reproduce it, and what an attacker could do. You will get an acknowledgement within a few
days. Please give a reasonable time to fix the problem before you disclose it publicly. A good report is credited in
the release notes unless you prefer otherwise.

## What is in scope

Authentication and sign-in (passwords, 2FA, passkeys, social sign-in), account linking, one user reaching another
user's data, injection, cross-site scripting or request forgery, rate limit bypass, exposed secrets, and the deployment
files in this repository.

Out of scope: problems that need an already compromised server or browser, denial of service by sheer volume, and
findings about third-party services (Resend, Google, and so on).

## Supported versions

Only the latest release and the master branch receive fixes.

## How the project protects itself

See [docs/security.md](docs/security.md) and [docs/tenant-isolation.md](docs/tenant-isolation.md). In short:
two-factor authentication is mandatory, every user's data is isolated by several independent layers with tests that
try to break them, the browser policy forbids inline script, the app's database user cannot change the schema, and CI
fails on known-vulnerable packages. Dependabot keeps dependencies current.

## For people running it

Keep the database private and use TLS to it, keep secrets out of git, set `ReverseProxy__KnownNetworks`, back up the
database and the key volume, and read the checklist in [docs/deployment.md](docs/deployment.md).
