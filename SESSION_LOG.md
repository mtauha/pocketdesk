# Session log

Handoff for the next session. Read this first, then `SPEC.md` (source of truth, r3), `tasks/todo.md` and `tasks/acceptance.md`.

## Where things stand (2026-11-17)

**v0.1 is built (M1–M10) and almost accepted.** The owner controls their Windows 11 laptop from an iPhone 15 (iOS 26, Safari 26.4) over Tailscale. Access is one-way, phone → laptop only:
- **Apps:** read and press any allowed app's controls.
- **Files:** browse, share-sheet download, upload, Recycle Bin.
- **System:** lock, sleep, restart/shut down, keep-awake, clipboard.

Every milestone was verified on the real iPhone by the owner.

| Milestone | Commit | Notes |
|---|---|---|
| M1 skeleton, M2 tray agent | 67d9b79 | |
| M3 request guards | 8173520 | Host / owner / Origin / pause |
| M4 passkeys, sessions, step-up | 57536e4, bb2a485 | |
| M5 allowlist + WebView2 settings | 33916d1, 5192c85 | seamless dark title bar |
| M6 phone shell | 9d7d315 | |
| M7 app controls (FlaUI UIA3) | a590a65 | |
| M8 system actions | 62bbffe | |
| M9 files | 9d6643d, e01aed3 | e01aed3 fixed FolderMode sent as a number |
| M10 acceptance tooling | a6556b5, e254a8c, b84ddae, 89f6575 | |

Tests: **262 agent (xUnit v3) + 38 web (Vitest)**, all green.

### Acceptance (SPEC › Success Criteria) — `tasks/acceptance.md`
- ✅ **1** Workfolio clock-out, **2** Claude prompt + Send, **4** nothing un-allowed reachable, **5** tailnet policy saved with all tests passing, **6** session ends after 10 min.
- ☐ **3 Long lock.** Repeat 1 and 2 after ≥ 60 min locked with the display on. The owner will do it later.
- ☐ **7 Speed.** Snapshot p90 is **81 ms** (pass). Actions: 9 trials, typically 430–600 ms, but one took 3.2 s, so the nearest-rank p90 over 9 is 3.2 s (FAIL). Needs ≥ 20 trials. If the outlier repeats, investigate `UiaWindowAutomation.Act`: the UIA call, the 350 ms settle and the re-snapshot. Run `tools/acceptance-report.ps1`.
- ☐ **8 500 MB round trip.** `D:\Projects\connector-500MB-test.bin` and `.sha256` are **already created and still on disk**. The owner downloads it in the Home Screen app (Save to Files), uploads it back to Projects, then run `tools/big-file-check.ps1 -Verify -Folder D:\Projects`, then `-Clean`. Risk: iOS may not hold 500 MB in memory for the share sheet.
- ☐ **9 Audit check.** After the above, confirm that `auth.session-end` now appears (the b84ddae fix is not yet seen live). Also confirm everything is audited and on mobile data. It's unconfirmed whether A/B/E were done with Wi-Fi off.

## Next idea (owner's request): the phone as mouse and keyboard for the laptop

Not designed yet. Start with the `spec-driven-development` / `idea-refine` flow, then amend SPEC.md (new module, e.g. `input`). Points to settle:
- **Mechanism:** trackpad surface + keyboard on the phone → agent `SendInput` (relative mouse moves, clicks, scroll, Unicode text, special keys/combos).
- **Transport:** low latency matters more here than anywhere else. Use a WebSocket (`app.UseWebSockets()` is already in the pipeline but unused) rather than polling. Coalesce move events (~60 Hz) and keep the Origin check on the upgrade.
- **Security:** this is effectively full control of the laptop.
  - Needs its own capability toggle (off by default) and Face ID per session or per use, like a sensitive app.
  - Audit start/stop only, never keystrokes.
  - Consider auto-stop on idle and a visible indicator on the laptop while active.
- **Windows limits:** `SendInput` can't reach the secure desktop (lock screen, UAC), so it can't type the Windows password; that's by design. UIPI blocks input into elevated windows from the non-elevated agent. Note both in the UI.
- **UX (iOS 26):**
  - Full-screen trackpad: one finger moves, tap clicks, two-finger tap right-clicks, two-finger drag scrolls.
  - Keyboard via a hidden input. Handle `beforeinput`/composition for autocorrect and dictation.
  - Modifier row (Ctrl / Alt / Win / Esc / Tab / arrows).
  - Optional screen preview later: out of scope unless asked.
- Must work while the laptop is locked? No: input goes nowhere useful on the lock screen. Say so.

## Architecture in one breath

- **Agent** (`agent/`, .NET 10, `net10.0-windows10.0.19041.0`):
  - WinForms tray (`Connector.Agent`) hosting Kestrel on **127.0.0.1:47821 only**. `tailscale serve --bg http://127.0.0.1:47821` publishes it as `https://laptop.tailnet-example.ts.net` (tailnet only, never Funnel).
  - `Connector.Core` holds all logic.
  - SQLite in `%LocalAppData%\Connector\connector.db`: audit, settings, passkeys, sessions, allowlist.
  - `requests.csv` there holds the request timings.
- **Request pipeline:** RequestLog → ForwardedHeaders → WebSockets → RemoteGuard (Host, owner `Tailscale-User-Login`, Origin, pause) → SessionMiddleware → UseRouting → step-up body buffering → static files → endpoints.
- **Auth:**
  - Fido2NetLib passkeys and the `__Host-session` cookie, with a 10 min idle / 12 h cap. Only `X-User-Intent: 1` GETs or non-GETs renew the session.
  - **Step-up:** a Face ID approval bound to session + method + path + body SHA-256, single use, 60 s. Use `.RequireStepUp()` on the server and `withStepUp()` on the web. Step-up endpoints are buffered so JSON-binding endpoints hash correctly (fixed in M9).
- **Modules:**
  - `Windows/`: UIA snapshot/act, fail-closed `ControlResolver`.
  - `Machine/`: `ISystemActions`.
  - `Power/`: `KeepAwake` policy over `IPowerRequest`.
  - `Files/`: `PathGuard` lexical + final-path checks; `IRecycleBin`, which never nukes.
  - `Auth/`: includes `SessionExpirySweeper`, every 30 s.
  - Others: `Allowlist/`, `Settings/` (WebView2 JSON-RPC bridge, no admin HTTP), `Phone/`, `Status/`.
- **Capabilities** gate system actions: off returns 404, checked before step-up (`RequireCapability`).
- **Web** (`web/`): React 19 + TS strict + Vite 8 + Tailwind v4 + vite-plugin-pwa + TanStack Query.
  - Builds into `agent/src/Connector.Agent/wwwroot`.
  - `isDesktop` → settings UI inside WebView2; otherwise the phone UI.
  - Phone routes: `/apps`, `/apps/{id}`, `/files`, `/files/{root}/{path…}`, `/system`. Navigation API router with view transitions.
  - Shared `ui/Sheet`, `ui/Button`, `ui/Switch`.

## How to build, run, deploy

```
dotnet test agent/tests/Connector.Core.Tests        # 262 tests
npm --prefix web test                                # or: cd web; npx vitest run
npm --prefix web run build                           # → agent wwwroot
```

1. Deploy: stop `Connector.exe`, then `dotnet build agent/Connector.slnx`.
2. Start `agent/src/Connector.Agent/bin/Debug/net10.0-windows10.0.19041.0/Connector.exe`. Serve stays configured. `tailscale serve status` should show the proxy.
3. The phone picks up web changes on its next open (service worker skipWaiting + update on visibility).

`CONNECTOR_DEV=1` allows a loopback preview (never via Serve).

## Working agreements with the owner

- **Don't self-test UI in the browser pane.** Build, run the tests, deploy, and let the owner check on the iPhone (memory `feedback_no_self_ui_testing`).
- Work milestone by milestone and commit each, using a message file without a BOM (`git commit -F`). Avoid PowerShell 5.1 `Get-Content`/`Set-Content` on UTF-8 files (cp1252 mojibake); use Edit or Python.
- UI must be minimal and calm; the owner rejects bright or loud styling. The dark title bar and blue-ring icon are liked.
- Ask before adding dependencies outside the spec's stack.
- **Never:**
  - commit secrets or tailnet keys;
  - change firewall, Tailscale or power settings from the agent (show commands instead);
  - add an admin HTTP API, enable Funnel, or bind non-loopback;
  - return password-field values;
  - delete files permanently;
  - press real controls in user apps in automated tests.
- Device identifiers (tailnet host, IPs) are in SPEC/docs/FINDINGS. That's fine locally, but scrub before any public push.

## Environment facts

- The laptop has Modern Standby only (S0ix): display-off = standby = agent frozen. The agent holds Display + System power requests while remote is on and the owner hasn't turned keep-awake off. AC sleep, display-off and lid are all set to "never" by the owner.
- Tailscale:
  - The laptop is **not tagged**; the policy names it by IP.
  - The iPhone shows as `localhost`.
  - other-device is `tag:server`, 100.64.0.50. That tag isn't defined in the owner's policy, so never reference it in policy tests.
- ShieldsUp must stay off, and a Windows Firewall rule allows TCP 443 to tailscaled.
- Allowed today:
  - Apps: Claude, Terminal (Face ID), Workfolio, Invisiwind.
  - Folder: `D:\Projects` (read & write).
  - The capabilities the owner enabled.

## Deferred / known gaps

- Window close (step-up) and pins.
- WebSocket live updates (polling at ≤ 0.5 Hz is used instead).
- UWP apps under ApplicationFrameHost are listed under the host.
- A 500 MB download may exceed iOS memory; spec v0.2 considers chunked or streamed alternatives.
