# Build Plan — Mobile Laptop Connector v0.1

Source of truth: [SPEC.md](../SPEC.md) (approved r3). Slice 0 closed; see [spikes/slice-0/FINDINGS.md](../spikes/slice-0/FINDINGS.md).

## Approach
Vertical slices in the spec's build order. Each milestone ends with something runnable and a check:

| # | Milestone | Done when |
|---|---|---|
| M1 | **Skeleton** — solution, projects, web app, build + test commands green | `dotnet build`, `dotnet test`, `npm run build` all pass |
| M2 | **agent-host** — tray app, single instance, Kestrel on loopback, `/api/status`, SQLite, audit log, lock detection, setup checks | tray icon runs; `curl 127.0.0.1:47821/api/status` returns JSON; tests green |
| M3 | **Request guards** — Host/Origin checks, owner identity check, forwarded headers | security tests green |
| M4 | **auth** — pairing (QR + laptop confirm), passkeys (Fido2NetLib), sessions (10 min sliding / 12 h cap), step-up | iPhone pairs and signs in through the real agent |
| M5 | **allowlist** + WebView2 settings bridge | apps/folders/capabilities editable on laptop only |
| M6 | **web-shell** — phone shell (Apps · Files · System), design system, iOS 26 features | installs to Home Screen, unlock flow works |
| M7 | **windows** — FlaUI snapshot, actions, fail-closed re-resolve, live updates, pins | Workfolio + Claude controls usable from phone |
| M8 | **system** | lock / sleep / keep-awake / shutdown / clipboard from phone |
| M9 | **files** | browse / share-sheet download / upload / recycle |
| M10 | **v0.1 acceptance** — success criteria 1–9 | all criteria checked |

## Risks carried from Slice 0
- **Snapshot speed:** the spike's managed UIA took 1–3.7 s; the target is p90 < 1.5 s. Use FlaUI UIA3 + `CacheRequest`, and measure in M7 first.
- **Display must stay on** (Modern Standby). Agent holds a display-required power request; setup checks enforce it.
- **Long lock and lid closed** are unverified (S1 skipped); they're checked in M10.
- **Tailscale setup gotchas** (shields up, Windows Firewall TCP rule) become setup checks in M2.

## Parallelism
M3–M5 depend on M2. M6 can start once M4's API shape is fixed. M7–M9 are independent of each other after M5.
