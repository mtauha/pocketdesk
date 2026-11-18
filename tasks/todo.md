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

## M5 allowlist + settings window — done
- [x] T5.1 Allowlist (schema v4): apps (+ sensitive flag), folders (read / read-write, canonical, local only), capabilities (6 toggles, all off by default)
- [x] T5.2 App identity: packaged → Package Family Name + AUMID (survives Claude's versioned install path); unpackaged → exe path + WinVerifyTrust-verified publisher (Organisation, else CN); unsigned → path + SHA-256. Running-app list (visible, titled, uncloaked top-level windows)
- [x] T5.3 In-process settings bridge (JSON-RPC over WebView2 messages; no admin HTTP). Page can only add apps by agent-issued keys; mutations audited as `settings.*`
- [x] T5.4 WebView2 settings window: local files on private host `connector.settings`, navigation/new windows blocked, devtools off in Release, messages accepted only from that origin; tray "Open settings" + double-click; `--settings` start flag
- [x] T5.5 Desktop UI: Overview · Apps · Folders · Capabilities · Activity · Setup; hover/focus states; Activity wraps at any width
- [x] One icon everywhere (tray, windows, exe, phone) from `tools/make-icons.ps1`
- Verified on the laptop by the user: allowed Claude, Terminal (Face ID), Workfolio, Invisiwind; keep-awake on; re-pair via revoke. 154 agent + 19 web tests.
- Gaps for later: UWP apps hosted by ApplicationFrameHost (e.g. Settings) are listed under the host, not the app; window list takes ~0.5–2 s (signature checks, cached per exe).

## M6 phone shell — done
- [x] T6.1 Read-only phone API (session required, allowlist-filtered): `GET /api/apps`, `/api/apps/{id}`, `/api/folders`, `/api/system`
- [x] T6.2 Shell: Apps · Files · System glass tab bar, collapsing large title (scroll-driven, transparent at rest), safe areas, reduced-transparency fallback
- [x] T6.3 Router on the Navigation API (History fallback), view transitions skipped when Safari already animated (swipe-back), tab bar excluded from cross-fade, manual scroll
- [x] T6.4 Session expiry → unlock screen (401 event + re-check on return); service worker updates apply immediately and are checked on every return
- [x] T6.5 Honest placeholders for M7 (app controls), M8 (system actions), M9 (files)
- Dev-only `CONNECTOR_DEV=1` loopback preview reports signed-in (never via Serve; tested). Seamless dark title bar on laptop windows.
- 163 agent + 24 web tests. Back-navigation fix not yet re-checked on the iPhone.

## M7 windows (app controls) — done (pins + window close deferred)
- [x] FlaUI UIA3 snapshot in one cached subtree fetch: 55–270 ms for Workfolio/Claude/Slack (spike was 1–3.7 s); 8 s UIA timeout, frame-only retry, restore-without-activate for minimized
- [x] Generic controls (invoke / toggle / set-value / expand-collapse / select) + visible text; password values never read; typed text never audited
- [x] Fail-closed resolver (runtime id must still match type+name+ancestor path; else unique expectation; else 409 + fresh snapshot)
- [x] Window ownership check on every request (window must belong to a running process of that allowed app)
- [x] Sensitive apps: `POST /apps/{id}/unlock` with step-up grants per-session elevation; launch (AUMID / exe) and bring-to-front
- [x] Phone app screen: live text + native controls, 2 s background refresh (not user intent), window picker, filter, Face ID / open / bring-to-front states
- Deviation: polling instead of the spec's WebSocket (simpler; ≤ 0.5 Hz). Pins and window close → later.
- 178 agent + 27 web tests. Not yet tried on the iPhone.

## M8 system actions — done
- [x] `POST /api/system/lock` · `/sleep` · `/shutdown` · `/restart` (step-up) · `PUT /api/system/keep-awake {on}` · `POST /api/clipboard/read` (step-up) · `PUT /api/clipboard {text}`
- [x] Each gated by its capability toggle: off → 404, checked before Face ID so a disabled action never asks for it
- [x] Power actions run ~1 s after the response so the phone hears back; sleep releases the keep-awake hold first
- [x] Sleep: SetSuspendState only on S3 machines; on Modern Standby (this laptop, S0ix only) display-off enters standby (SetSuspendState could hibernate there)
- [x] Keep-awake: owner's choice persisted (`power.keep-awake`, default on); held only while remote access is on; re-applied on unlock and resume
- [x] Clipboard: Win32 CF_UNICODETEXT, 256 K chars cap; audit records size only, never content
- [x] Phone System screen: Power (Lock / Sleep / Restart / Shut down), keep-awake switch, Clipboard (show with Face ID + copy to iPhone, send to laptop); bottom-sheet confirmations warning about losing access
- Deviation: clipboard read is `POST /api/clipboard/read` (not GET) so the step-up binds to a request body like every other.
- 199 agent + 33 web tests. Not yet tried on the iPhone.

## M9 files — done
- [x] `GET /api/files?root&path` (list, folders first, hidden/system skipped, ≤ 2000) · `GET /api/files/content` (streamed, range support, audited once per download)
- [x] Upload: `POST /api/files/upload/start {root,path,name,size}` (Face ID; read-write roots; ≤ 500 MB) → single-use 10-min upload id → `PUT /api/files/upload/{id}` raw bytes; exact size enforced, hidden `.part` temp then move; never overwrites ("name (2).ext")
- [x] Delete: `POST /api/files/delete {root,path}` (Face ID; read-write roots) → Recycle Bin only. Refused (never nuked) on non-fixed drives, bins set to delete immediately, or items larger than the bin; shell call also asks for a nuke warning. Root itself can't be deleted
- [x] Path safety: lexical (`..`, `:`/ADS, device names incl. with extensions, UNC, `\?\`, trailing dot/space, control chars) + final path of the opened handle (GetFinalPathNameByHandle) inside the root's final path; junction escape tested
- [x] Fixed: step-up approvals never matched on endpoints that also bind a JSON body (binding consumed it before hashing). Step-up endpoints now buffer their body before binding.
- [x] Phone: roots → folders (`/files/{root}/{path…}`), file sheet with background download + progress → iOS share sheet (one more tap if the gesture expired), upload with progress, Recycle Bin confirm
- Deviations: delete is `POST /files/delete` with a JSON body and upload is start + PUT, so Face ID binds to the exact target without hashing 500 MB.
- Verified on the iPhone by the user (2026-11-17): download via share sheet, upload, Recycle Bin, sideways-scrolling long names. Fixed after first try: folder access was sent as a number, so every folder looked read only on the phone.
- 240 agent + 38 web tests. 500 MB round trip is M10 criterion 8.

## M10 acceptance — in progress
- [x] Session ends (idle 10 min / 12 h cap) audited as `auth.session-end` the first time the phone returns
- [x] Request timing log (`requests.csv`: route template, status, ms; no ids/paths/queries) + `tools/acceptance-report.ps1` (p90)
- [x] `tools/big-file-check.ps1` for the 500 MB SHA-256 round trip
- [x] `AcceptanceTests`: nothing un-allowed reachable (17 endpoints), empty lists, session-end audit, request log privacy
- [x] Tailnet policy rewritten for the untagged laptop (host alias by IP) with tests for all three directions
- [ ] On-device steps A-F in `tasks/acceptance.md`

## M11 input (phone as mouse and keyboard, SPEC amendment r4) — built, not yet tried on the iPhone
- [x] Capability `remote-input` (off by default → 404 before Face ID); desktop Capabilities toggle
- [x] `POST /api/input/start` (Face ID every start) → 30 s single-use ticket bound to the session; `WS /api/input/live`, ticket as the first message (never in a URL)
- [x] `InputController`: strict message parsing (move / button / scroll / text / key), clamps, fixed key list, Ctrl+letter layout-independent; held buttons released on every exit
- [x] `Win32InputInjector` (`SendInput`), foreground-elevation probe (UIPI), dropped while locked
- [x] Ends on: phone, 5 min idle, session end/revoke, pause, capability off, replaced, tray *Stop phone control*; reason sent as `bye`
- [x] Input renews the session (≤ once / 30 s); audit `input.start` / `input.stop` only, never keystrokes
- [x] Tray: balloon on start, "phone is controlling" tooltip, *Stop phone control* item
- [x] Phone: System → Mouse & keyboard, full-screen trackpad (move w/ acceleration, tap, double tap, tap-drag, two-finger scroll / right-click), hold-able Left/Right buttons, key row with one-shot modifiers, hidden-field keyboard (diffing handles autocorrect/dictation), wake lock, stops when the app is hidden
- [x] Typed echo on the phone (memory only) + title of the window in front in `state` (r4.1)
- 313 agent + 67 web tests.
- To check on the iPhone: pointer speed feel (`accelerate` in `web/src/phone/trackpad.ts`), scroll speed (`SCROLL_GAIN`), that `tailscale serve` passes the WebSocket through, typing with autocorrect/dictation, Backspace on an empty field.

## M12 schedules (SPEC amendment r5) — built, not yet tried on the iPhone
- [x] Capability `schedules` (off by default → 404 before Face ID); each run also needs its action's own permission, re-checked at run time
- [x] Triggers: after a delay, at a clock time (once / every day, laptop time), every interval (≥ 10 s); ≤ 7 days; ≤ 50 schedules
- [x] Actions: app control (found again by type + name + position, fail closed), open app, lock / sleep / restart / shut down / keep awake on/off
- [x] Runner = Connector's own 1 s timer (no Task Scheduler); > 60 s late = missed, never run late; `every` never bursts; skipped while paused
- [x] Face ID to create and to resume; pause / delete without; revoking the phone pauses all; audit `schedule.*` (set-value text never logged)
- [x] Phone: System → Schedules (live list via `WS /api/sync`, manage sheet), Schedule mode on app controls, After / At / Every sheet
- [x] In-app "island": black pill at the top 15 s before a run with the countdown; tap to see the task, time left, Pause. (The real Dynamic Island needs a native app.)
- 364 agent + 91 web tests.

## M14 workflows (SPEC amendment r7) — built, not yet tried on the iPhone
- [x] Steps: do (optional = keep going on failure) · wait · wait-until (with a time limit) · if/otherwise · repeat (times, while) · run a saved workflow · later (a schedule inside a schedule) · stop
- [x] Conditions: app running · control exists / enabled / on / off / value is / contains · laptop locked · front window title · time window (wraps midnight) · weekdays · last step worked; each can be turned around
- [x] Saved library (≤ 50, Face ID to save or change, can't delete while used) or throwaway (run now / schedule inline, never kept)
- [x] `WorkflowEngine`: per-second state machine (no sleeping threads), ≤ 5 runs, 24 h / 10 000 steps cap, every step re-checks its permission; stops on pause / schedules off / revoke; `LaptopActions` shared with the schedule runner
- [x] Phone: Workflows on Schedules (+ Running now with Stop), editor with Steps and JSON tabs; JSON parser takes smart quotes, comments, trailing commas, names instead of ids, "5m" durations, and reports line:column and the exact field
- 451 agent + 114 web tests.

## M3+ — broken down when M2 lands
