# Security policy

Connector lets a phone control a Windows laptop, so security reports are welcome and taken seriously.

## Reporting a vulnerability

**Please don't open a public issue.** Report it privately through GitHub:
**Security → Report a vulnerability** on this repository (private vulnerability reporting).

Include what you found, how to reproduce it, and what an attacker would need (for example: a device on the same
tailnet, a stolen phone, a page open in the phone's browser). You'll get an acknowledgement within 7 days, and a fix
or a plan within 30 days for confirmed issues. You'll be credited in the release notes unless you'd rather not be.

## Supported versions

Only the latest commit on `main` is supported. There are no maintained release branches yet.

## What's in scope

The security model is described in [SPEC.md](SPEC.md) (*Network & trust layout*, `auth`, `allowlist`). In short:

- The agent listens only on `127.0.0.1`; Tailscale Serve publishes it over HTTPS **inside your tailnet**. Tailscale
  Funnel (public internet) is never used, and the setup checks fail if it is on.
- Every request needs the exact `Host`; every mutating request and WebSocket the exact `Origin`.
- The phone signs in with a passkey (Face ID or fingerprint). Powerful actions and sensitive apps ask again, and each
  approval is bound to the exact request.
- Access is one-way: the laptop never opens a connection to the phone. The only exception is an encrypted Web Push
  reminder through Apple's, Google's or Mozilla's push service, and only while schedule reminders are on.
- Nothing is visible to the phone until it is allowed on the laptop: apps, folders and system actions are deny-by-default.

Anything that breaks one of these is in scope: reaching the agent from outside the tailnet or from another tailnet
device, acting without a valid session or approval, reading outside an allowed folder, or making the laptop contact
anything other than the allowed push services.

Out of scope: a compromised Windows account or phone OS, and attacks that need the attacker to already control
your Tailscale account.
