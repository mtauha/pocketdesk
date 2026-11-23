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

Tests: **309 agent (xUnit v3) + 62 web (Vitest)**, all green (after M11).

### Acceptance (SPEC › Success Criteria) — `tasks/acceptance.md`
- ✅ **1** Workfolio clock-out, **2** Claude prompt + Send, **4** nothing un-allowed reachable, **5** tailnet policy saved with all tests passing, **6** session ends after 10 min.
- ☐ **3 Long lock.** Repeat 1 and 2 after ≥ 60 min locked with the display on. The owner will do it later.
- ☐ **7 Speed.** Snapshot p90 is **81 ms** (pass). Actions: 9 trials, typically 430–600 ms, but one took 3.2 s, so the nearest-rank p90 over 9 is 3.2 s (FAIL). Needs ≥ 20 trials. If the outlier repeats, investigate `UiaWindowAutomation.Act`: the UIA call, the 350 ms settle and the re-snapshot. Run `tools/acceptance-report.ps1`.
- ☐ **8 500 MB round trip.** `D:\Projects\connector-500MB-test.bin` and `.sha256` are **already created and still on disk**. The owner downloads it in the Home Screen app (Save to Files), uploads it back to Projects, then run `tools/big-file-check.ps1 -Verify -Folder D:\Projects`, then `-Clean`. Risk: iOS may not hold 500 MB in memory for the share sheet.
- ☐ **9 Audit check.** After the above, confirm that `auth.session-end` now appears (the b84ddae fix is not yet seen live). Also confirm everything is audited and on mobile data. It's unconfirmed whether A/B/E were done with Wi-Fi off.

## Phone as mouse and keyboard (M11, 2026-11-17) — built, needs the iPhone

SPEC amendment r4 adds module `input`; details in SPEC › `input` and `tasks/todo.md` › M11. In short:
- **Turn it on:** laptop settings → Capabilities → *Mouse & keyboard* (off by default).
- **Use it:** phone → System → *Mouse & keyboard* → *Start with Face ID*. Face ID every start; one controller at a time.
- **Wire:** `POST /api/input/start` (step-up) → single-use 30 s ticket → `WS /api/input/live`, ticket as first message. JSON messages; moves/scrolls coalesced per animation frame on the phone. Agent → `SendInput` (`Connector.Core/Input/`).
- **Ends on** 5 min idle, session end, pause, capability off, a new start, or tray *Stop phone control*. Held buttons are always released.
- **Audit:** `input.start` / `input.stop` only. Never keystrokes.
- **Laptop shows it:** tray balloon on start, tooltip "phone is controlling", tray item *Stop phone control*.
- **Limits shown on the phone:** nothing on the lock screen (input dropped, phone says so), admin windows ignore input (UIPI, phone says "An admin window is in front").

**Not deployed yet.** Stopping the running agent was blocked for me, so the owner needs to: quit Connector from the tray, `dotnet build agent/Connector.slnx`, start `Connector.exe`. The web build is already in `wwwroot`.

**To check on the iPhone** (first real run):
1. `tailscale serve` passes the WebSocket upgrade through (if "Connecting…" hangs, this is the first suspect).
2. Pointer speed and scroll speed feel right. Tune `accelerate()` and `SCROLL_GAIN` in `web/src/phone/trackpad.ts`. Windows' "Enhance pointer precision" stacks on top.
3. Tap, double tap, tap-then-drag (moves a window without maximising it), two-finger scroll and right-click.
4. Keyboard: autocorrect replacing a word, dictation, Backspace on an empty field, Return, Ctrl + C via the key row.
5. Lock the laptop while connected: the phone should say input is ignored.
6. The tray balloon and *Stop phone control*.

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
  - `Storage/DataLocation`: startup refusal on redirected data folder + `PRAGMA quick_check` (damaged → offer fresh start, files renamed `connector.db.damaged-…`, never deleted).
  - `Schedules/`: `ScheduleStore` (SQLite v5), `ScheduleRules` / `ScheduleClock` (pure), `ScheduleRunner` (hosted 1 s timer; `RunDue()`), `ScheduleEndpoints`.
  - `Input/`: `InputController` (message → events), `IInputInjector` (`SendInput`), `InputSessions` (tickets, one lease), `InputConnection` (WebSocket loop).
  - Others: `Allowlist/`, `Settings/` (WebView2 JSON-RPC bridge, no admin HTTP), `Phone/`, `Status/`.
- **Capabilities** gate system actions: off returns 404, checked before step-up (`RequireCapability`).
- **Web** (`web/`): React 19 + TS strict + Vite 8 + Tailwind v4 + vite-plugin-pwa + TanStack Query.
  - Builds into `agent/src/Connector.Agent/wwwroot`.
  - `isDesktop` → settings UI inside WebView2; otherwise the phone UI.
  - Phone routes: `/apps`, `/apps/{id}`, `/files`, `/files/{root}/{path…}`, `/system`, `/system/input` (full screen, no tab bar), `/system/schedules`. Navigation API router with view transitions.
  - Shared `ui/Sheet`, `ui/Button`, `ui/Switch`.

## Schedule reminders (M13, 2026-11-18) — built, needs the iPhone

SPEC amendment r6 (owner approved): a notification **on the iPhone** about 15 s before a schedule runs, even with the app closed. Declarative Web Push via Apple — the one laptop → phone message, and it goes through Apple, never the tailnet. Tailnet policy unchanged.
- **Turn it on:** laptop settings → Capabilities → *Schedule reminders* (off by default), then phone → System → Schedules → *Remind me before runs* (iOS asks for notification permission).
- **Code:** `Connector.Core/Push/` (RFC 8291 encryption + VAPID with .NET built-ins, no new packages; subscription pinned to `web.push.apple.com`), `Schedules/ScheduleReminders.cs` (called by `ScheduleRunner` each tick, sends in the background), phone `web/src/phone/ReminderSwitch.tsx` + `web/src/lib/api/push.ts`.
- **Rules:** once per occurrence, only if ≥ 5 s left; none for `every` < 5 min, paused schedules, paused remote access or a lost permission. TTL 60 s, no retries; 404/410 from Apple deletes the subscription. Re-pairing or revoking the phone deletes it too.
- **Secrets:** VAPID key pair and the subscription live in the `settings` table (`push.*`). Never logged.

**Not deployed yet** (Connector was running and can't be restarted from Claude): quit Connector from the tray, `dotnet build agent/Connector.slnx`, start `Connector.exe` from Explorer. The web build is already in `wwwroot`.

**To check on the iPhone:** turn both switches on, add "Lock in 1 min", lock the phone. A notification titled with the label and "Runs at HH:mm:ss" should arrive ~15 s before. If none: Activity on the laptop shows `push.send` with Apple's status (403 = VAPID/JWT problem, 400 = payload problem).

## Workflows (M14, 2026-11-18) — built, needs the iPhone

SPEC amendment r7, owner's request: schedules that do more than one thing (sequences, conditions, loops, a schedule inside a schedule), saved for re-use or thrown away, plus a JSON editor. Part of the `schedules` capability.
- **Code:** agent `Connector.Core/Schedules/Workflow*.cs` (models + rules, SQLite store, endpoints, engine) and `LaptopActions.cs` (action execution and condition checks, shared with `ScheduleRunner`). DB migration v6 = `workflows` table. Phone: `web/src/phone/WorkflowScreen.tsx` (editor: Steps / JSON tabs), `StepSheet.tsx` (step, condition, action and control pickers), `workflow-logic.ts` (tree edits, wording, the forgiving JSON parser + validator).
- **Engine design:** each run is a state machine advanced by the runner's 1 s tick; waits hold no thread; tests drive time with `ManualTimeProvider`. A schedule that starts a workflow records `running`, and the engine writes the final result over it. On start-up, any `running` left over becomes "stopped: Connector restarted".
- **Not deployed yet:** same as M13. Quit Connector, `dotnet build agent/Connector.slnx`, start `Connector.exe` from Explorer. The web build is already in the bin `wwwroot`.
- **To check on the iPhone:** System → Schedules → New workflow → add *Wait 10 s* and *Lock the laptop* → Run now. *Running now* should count down, and the laptop should lock. Then try the JSON tab → "What can I write?" → "Replace with an example".

## Schedule options: wake and retry (r8, 2026-11-20) — built, needs checking with the laptop asleep

Schedules were always on the laptop (SQLite `schedules` table, run by Connector), never on the phone. The owner wanted runs to survive sleep and keep trying. Per schedule, off by default, Face ID to change:
- **Wake:** `Power/WakeTimer.cs` (`SetWaitableTimer` resume, a system-required power request, read-only "Allow wake timers" check) and `Schedules/ScheduleWake.cs` (timer 60 s before the next regular wake run; held awake from 90 s before until done; retries never wake). On this laptop, wake timers were **on plugged in, off on battery** (2026-11-20); the owner turns them on in Power Options if wanted.
- **Retry:** `ScheduleClock.Plan` is shared by the runner and the workflow engine. A late run runs within 24 h; failures retry every 60 s until ok, the next regular run, or 24 h. The owner's own off switches are not retried.
- **Not verified:** a real wake from sleep on this Modern Standby laptop. To check: plug in, schedule "Lock in 5 min" with Wake on, sleep the laptop, and look at Activity afterwards.

## Days, chains and skipping (r9, r10, 2026-11-22/23) — built, needs the iPhone

- **r9 days:** `days` on `at` / `every`; worded "Weekdays", "Mon–Wed", "Sat–Mon".
- **r10 chains:** triggers `after` / `before` another schedule. `Schedules/ScheduleChains.cs`: `Finished` is called by the runner (single actions) and the engine's `End` (workflows); `PlanBefore` runs at the start of every `RunDue`. Chained schedules stay enabled with no next run while waiting (`Record(..., waits: true)`). Deleting a schedule others follow → 409 `in-use`.
- **r10 skip:** `skip_until` (migration v8); `/skip {days}` (no Face ID) moves the next run past it; `/unskip` needs Face ID.
- The flaky `Session_ends_are_audited…` test raced the background sweeper; it now asserts the outcome only.

## How to build, run, deploy

```
dotnet test agent/tests/Connector.Core.Tests        # 401 tests (M13)
npm --prefix web test                                # or: cd web; npx vitest run
npm --prefix web run build                           # → agent wwwroot
```

1. Deploy: stop `Connector.exe`, then `dotnet build agent/Connector.slnx`.
2. Start `agent/src/Connector.Agent/bin/Debug/net10.0-windows10.0.19041.0/Connector.exe`. Serve stays configured. `tailscale serve status` should show the proxy.
3. The phone picks up web changes on its next open (service worker skipWaiting + update on visibility).
4. **Gotcha:** the agent serves the web app from `bin\Debug\…\wwwroot`, which `dotnet build` copies from `agent/src/Connector.Agent/wwwroot`. After a web-only `npm run build`, either run `dotnet build` again or copy `agent/src/Connector.Agent/wwwroot/.` into the bin `wwwroot` (no restart needed). Otherwise the phone keeps the old build.
5. **Never start `Connector.exe` from inside the Claude desktop app** (its terminal, a Run button, or Claude's own tools). Processes started there get MSIX package file redirection: `%LocalAppData%\Connector\connector.db` and new files go to `%LocalAppData%\Packages\Claude_pzs8sxrjxfjjc\LocalCache\Local\Connector`, while the existing `-wal` stays in the real folder. That split corrupted the database view and made passkeys "disappear" after restarts (found 2026-11-17). Since `DataLocation` (startup), Connector refuses to start redirected and explains why. Start it from Explorer, the Start menu, autostart, or a terminal outside Claude.
6. Claude's own tools in this app are redirected the same way, so **they can't see the real data folder**: `requests.csv`, `connector.db` and the audit log look stale or "malformed" from here. Don't diagnose them from a Claude session. Read them in the settings window (Activity) or from a normal terminal. The stale private copy in that Packages folder was deleted on 2026-11-17 with the owner's OK. Without it, read-only access from Claude's tools sees the real files, but anything that opens them for writing (SQLite included, because of `-shm`) recreates the split.
7. First live run of Mouse & keyboard (2026-11-17 22:09): Face ID step-up → `input/start` 200 → WebSocket 101 held 74 s through `tailscale serve`.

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
- WebSocket live updates for app snapshots (polling at ≤ 0.5 Hz is used instead). The input module is the first WebSocket.
- Settings and lock changes are pushed to the phone over `WS /api/sync` (r4.2, `Phone/PhoneSync.cs`, `web/src/lib/api/sync.ts`). App window snapshots still poll.
- UWP apps under ApplicationFrameHost are listed under the host.
- A 500 MB download may exceed iOS memory; spec v0.2 considers chunked or streamed alternatives.
