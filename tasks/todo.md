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

## M3 Request guards — next
- [ ] T3.1 Host + Origin validation middleware (exact `<laptop>.<tailnet>.ts.net`), forwarded headers from loopback only
- [ ] T3.2 Owner identity check on `Tailscale-User-Login` (defence in depth), owner read from `tailscale status` at setup
- [ ] T3.3 Pause → reject remote API (503) except `/api/status`
- [ ] T3.4 Security tests for each rule

## M3+ — broken down when M2 lands
