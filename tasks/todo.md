# Tasks

## M1 Skeleton
- [x] T1.1 .NET solution: `Connector.Agent` (WinForms tray + Kestrel), `Connector.Core`, `Connector.Core.Tests` (17 tests green)
- [x] T1.2 Web app: React 19 + TS (strict) + Vite + Tailwind v4 + PWA, builds into agent `wwwroot` (3 tests green, lint clean)
  - Note: `npm audit` shows 6 low/moderate advisories in vite-plugin-pwa's build-time tooling (not shipped); the only fix is a breaking downgrade, so they're left as-is.
- [x] T1.3 Repo hygiene: `.gitignore`, `README.md` with commands, `global.json` (SDK 10 + Microsoft.Testing.Platform). `git init` waits on the user's OK.

## M2 agent-host
- [x] T2.1 Single-instance tray app: status line, Pause, Setup checks…, Start with Windows (opt-in, HKCU Run), Open data folder, Quit. *Open settings* comes with M5.
- [x] T2.2 Kestrel on `127.0.0.1:47821` only, `GET /api/status`, static app + SPA fallback, unknown `/api` → 404
- [x] T2.3 Lock detection (WTS notifications + input-desktop fallback), unit-tested
- [x] T2.4 SQLite in `%LocalAppData%\Connector`, versioned migrations, audit log (write / recent / 30-day prune)
- [x] T2.5 Display-required power request while remote access is enabled (released on pause/quit)
- [x] T2.6 Setup checks (read-only, with exact fix commands): Tailscale connected / HTTPS certs / incoming allowed / Serve → agent (+ Funnel warning) / firewall TCP 443 rule / AC power. Shown from the tray, plus a notification at start if anything fails. Verified live: 4/6 pass on this laptop (Serve is off on purpose; power settings need fixing).

## M3 Request guards — done
- [x] T3.1 Host + Origin validation middleware (exact `<laptop>.<tailnet>.ts.net`), forwarded headers from loopback only
- [x] T3.2 Owner identity check on `Tailscale-User-Login` (defence in depth). Trust identity (host + owner) bootstrapped from `tailscale status` on first start, persisted, never auto-overwritten; tagged-laptop case uses the single iOS owner. API fails closed (503) until set.
- [x] T3.3 Pause → reject remote API (503) except `/api/status`
- [x] T3.4 Security tests: 30 new (81 total). Verified through real `tailscale serve`: forged identity headers are replaced by Serve; direct loopback is refused (`bad-host`).
- Dev escape hatch: `CONNECTOR_DEV=1` lets 127.0.0.1/localhost through (off by default).
- Note: first start takes ~8 s (trust bootstrap + JIT); Serve returns 502 until the agent listens.

## M4 auth — done
- [x] T4.1 Schema v3: passkeys + sessions (SHA-256 of session token only)
- [x] T4.2 Sessions: `__Host-session` cookie; 10 min after last user-initiated request, 12 h cap; API needs a session except `/api/auth/*` sign-in/pairing
- [x] T4.3 Passkeys via Fido2NetLib 4.3.3 (user verification required)
- [x] T4.4 Pairing: 5-min one-time token in the URL fragment → laptop confirmation naming the device (`tailscale whois`) → passkey; re-pairing replaces the passkey and revokes all sessions
- [x] T4.5 Step-up: single-use approval bound to session + method + path + body hash, 60 s; `RequireStepUp()` filter + `withStepUp()` client helper
- [x] T4.6 Tray: Pair phone… (QR window, countdown, confirm dialog), End all sessions, Revoke phone…
- [x] T4.7 Phone: pairing page (strips token from URL), Face ID unlock with passkey autofill, status + Lock
- Verified on the real iPhone 15 (2026-11-16): pair → confirm → passkey → sign-in → lock → unlock, all audited. 113 agent + 10 web tests.
- Notes: iCloud Keychain passkeys report sign count 0 (no clone detection possible); WebSocket close-on-expiry lands with M7's live updates.

## M5 allowlist + settings window — next (break down before starting)

## M3+ — broken down when M2 lands
