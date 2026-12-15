# Spec: Mobile Laptop Connector — v0.1

Status: **Approved r3 (2026-11-16)** — review findings + user answers folded in · Sources: [docs/ideas/mobile-laptop-connector.md](docs/ideas/mobile-laptop-connector.md), [spikes/uia-feasibility/FINDINGS.md](spikes/uia-feasibility/FINDINGS.md)

## Assumptions (correct any of these before approval)
1. Single user, one Windows 11 laptop, one phone (iPhone; Android from amendment r14). No multi-user, no multi-laptop in v0.1.
2. Both devices are on the user's tailnet under the **same Tailscale account**: a laptop node and a phone node. The tailnet also has a tagged `other-device` whose existing access rules must be preserved. MagicDNS is on; **HTTPS certificates are not yet enabled** (setup step).
3. Phone client is a home-screen **web app** in Safari on **iOS 26+** (the user's iPhone 15 runs iOS 26). No native app. Newer features are used as progressive enhancements; the baseline is iOS 26.0.
4. Agent runs **as the logged-in user** (tray app, auto-start at logon), never as a Windows service. Apps running **elevated** (as admin) are unsupported — Windows (UIPI) blocks a non-elevated agent from driving them.
5. **Power settings required on the laptop** (set during setup, verified by the agent): on AC power, *sleep = never*, *lid close = do nothing*, **turn off display = never**. **The display must stay on for remote access to work.** Slice 0 S5 found that on this Modern Standby laptop, display-off (even manual, even with sleep = never) enters standby immediately and suspends the agent. While remote access is enabled, the agent holds a `PowerRequestDisplayRequired` so the display can't time out, and the setup checks warn if any setting would turn the display off. *Lock* keeps the display on; the lid-closed case depends on S1b.
6. **.NET 10 (LTS)** SDK will be installed — it is not on the machine today.
7. **Window stream fallback is v0.2.** The spike showed UI Automation covers the target apps.
8. Clipboard is **text only** in v0.1.

---

## Objective

Let the user control anything they explicitly allow on their Windows laptop from their iPhone — any app's on-screen controls, files, and system actions — from anywhere, through one calm, minimal interface, with access flowing **only phone → laptop**.

### User stories (v0.1)
- **Apps.** I open an allowed app on my phone (e.g. Workfolio, Claude Desktop) and see *every* actionable control currently on its screen plus its visible text, and I can operate any of them — e.g. press *Clock out*, type a prompt into Claude and press *Send*.
- **Pins.** I can pin any control to my phone's home view so frequent actions are one tap.
- **Files.** I can browse folders I allowed, download a file to my phone, and upload a file into an allowed folder.
- **System.** I can lock, sleep, toggle keep-awake, shut down / restart, and push/pull clipboard text. (Wake display: pending Slice 0.)
- **Allowlist.** On the laptop, I choose exactly which apps, folders and system capabilities the phone may see. Nothing else is visible.
- **Security.** I unlock the phone app with Face ID; the session lasts while I keep using it; powerful actions and sensitive apps ask for Face ID again.

### Non-goals (v0.1)
Window streaming/tap-through · Terminal · Processes · ~~push notifications~~ (schedule reminders only, amendment r6) · ~~trackpad/keyboard~~ (added by amendment r4, see `input`) · remote unlock of the Windows lock screen · laptop → phone access · Tailscale Funnel / public internet exposure · macOS/Linux · native iOS app · editing the allowlist from the phone · file rename · elevated apps.

---

## Capability Map

| Module id | Responsibility | Depends on |
|---|---|---|
| `slice-0` | **Feasibility slice** — prove the riskiest unknowns on the real devices before building modules | — |
| `agent-host` | Tray app lifecycle, auto-start, config, SQLite storage, audit log, lock detection, HTTP host, desktop settings window (WebView2) | `slice-0` |
| `auth` | Phone pairing, WebAuthn passkeys, sessions, step-up, CSRF/origin protection | `agent-host` |
| `allowlist` | Deny-by-default registry of apps, folders, capabilities; laptop-only admin bridge | `agent-host` |
| `web-shell` | Shared React app: phone PWA shell (nav, pairing, unlock) + desktop settings UI, design system | `auth`, `allowlist` |
| `windows` | UIA snapshot of allowed app windows, actions, warm-up/retry, live updates, launch/focus/close, pins | `auth`, `allowlist` |
| `system` | Lock, sleep, keep-awake, shutdown/restart, clipboard, (wake display) | `auth`, `allowlist` |
| `files` | Browse, download, upload, delete (to Recycle Bin) within allowed folders | `auth`, `allowlist` |
| `input` | Phone as trackpad and keyboard: WebSocket → `SendInput` (amendment r4) | `auth`, `allowlist` |
| `schedules` | Delayed, clock-time and repeating actions, managed on the phone, run by the agent (amendment r5) | `windows`, `system` |
| `workflows` | Steps, conditions, loops and nested schedules; saved or throwaway (amendment r7) | `schedules` |

**Build order:** `slice-0` → `agent-host` → `auth`, `allowlist` → `web-shell` → `windows` → `system` → `files`

---

## `slice-0` — Feasibility Slice (do first)

Throwaway code in `spikes/slice-0/`. Each item ends in a **go / no-go** recorded in `spikes/slice-0/FINDINGS.md`; this spec is updated with the results before module work starts.

| # | Question | How | If no-go |
|---|---|---|---|
| S1 | **Long lock:** do UIA reads + actions work after **60+ min locked, display off**, on AC with lid open and lid closed? | Agent-style watcher logs a full generic snapshot of Workfolio + Claude every 60 s while locked; performs a reversible toggle at 60 min. | Spec requires "display may sleep, session not locked" policy, or adds a lock-screen-safe path; success criterion 3 adjusted. |
| S2 | **Tray-hidden window:** can Workfolio's controls be read/acted on when it is minimized to tray / hidden? Can it be restored via UIA or `ShowWindow`? | Hide Workfolio to tray, snapshot, try restore + snapshot. | Allowlist UI warns "keep window open"; `launch/restore` action documented as required. |
| S3 | **Real actions:** does UIA `Invoke` on Workfolio *Clock out* actually clock out? Does `ValuePattern.SetValue` on Claude's *Prompt* update app state so *Send* enables and sends? | User-approved real run at end of a workday (Clock out) and in a **throwaway** Claude session (Send). Test unlocked and locked. | Try in order: TextPattern/`SetFocus` + `WM_CHAR`/`WM_PASTE` to the window, clipboard paste via `SendMessage`. Record which works locked. If none works locked, criterion 2 drops the locked requirement. |
| S4 | **Passkeys + cookies in iOS PWA:** register passkey in Safari on `<laptop>.<tailnet>.ts.net`, Add to Home Screen, sign in again inside the PWA, keep session across app switches; download a file inside the standalone PWA. | Minimal ASP.NET page behind `tailscale serve`. | Fall back to Safari tab (not home-screen) for v0.1, or adjust auth design. |
| S5 | **Wake display while locked:** can the agent turn a sleeping display back on while the session is locked? | Try `PowerSetRequest(PowerRequestDisplayRequired)` and `SetThreadExecutionState(ES_CONTINUOUS\|ES_DISPLAY_REQUIRED)`; observe. | Cut *wake display* from v0.1; keep keep-awake. |

---

## Tech Stack

| Layer | Choice |
|---|---|
| Agent | C# / **.NET 10**, ASP.NET Core minimal APIs (Kestrel), WinForms host for tray icon + **WebView2** settings window |
| UI Automation | **FlaUI.UIA3** with `CacheRequest` for snapshots |
| Auth | **Fido2NetLib** (WebAuthn) |
| Storage | **Microsoft.Data.Sqlite** (allowlist, pins, passkeys, sessions, step-up challenges, audit log); DB file in `%LocalAppData%`, user-only ACL |
| Frontend | **React 19 + TypeScript + Vite**, `vite-plugin-pwa`, Tailwind CSS v4, TanStack Query |
| Transport | REST (JSON) for actions; WebSocket for live control snapshots |
| Networking | Tailscale; `tailscale serve` terminates HTTPS on `<laptop>.<tailnet>.ts.net` and forwards to Kestrel on loopback |
| Tests | xUnit v3 (agent), Vitest + Testing Library (web), Playwright with iPhone viewport (e2e) |

### Network & trust layout
```
iPhone (Safari PWA) ──HTTPS──▶ tailscale serve (laptop:443) ──HTTP──▶ Kestrel 127.0.0.1:47821  [remote API — only listener]
Desktop settings (WebView2) ──── host object / web messages (in-process, no port) ──▶ admin functions
```
- **One network listener only.** There is no admin port; the settings window talks to the agent in-process through WebView2 host objects / `postMessage`. Nothing administrative is reachable over HTTP.
- **The passkey session is the real gate.** `Tailscale-User-Login` must match the configured owner, but it is **defence in depth only**: Serve strips spoofed headers from network traffic, yet any local process can call the loopback port with a forged header.
- Every request: exact `Host` match (`<laptop>.<tailnet>.ts.net`); every mutating request and WebSocket upgrade: exact `Origin` match. Forwarded-headers middleware trusts only loopback so Kestrel and Fido2 see the `https://` origin.
- **Tailnet policy:** laptop tagged `tag:connector` (destination only). Grant **only the phone node** (a `hosts` alias with its Tailscale IP) → `tag:connector:443`. **No grants from `tag:connector` to anything** — the laptop needs no outbound tailnet access (it can still *answer* the phone; it just can never *start* a connection to it or any other device). Existing `other-device` rules are kept unchanged; the policy edit is shown to the user as a diff before applying. The phone is **not** tagged (Serve does not send identity headers for tagged sources). Policy-file `tests` assert both directions. **Funnel is never enabled** (Funnel traffic carries no identity).

---

## Module Contracts

### `agent-host`
- Single-instance tray app; auto-start via `HKCU\...\Run`. Tray menu: *Open settings*, *Pause remote access* (rejects all remote requests and ends live sessions), *Quit*.
- **Setup checks** shown in settings: Tailscale connected, Serve configured, MagicDNS/HTTPS on, power settings per Assumption 5, **Tailscale "Allow incoming connections" on** (`ShieldsUp=false`; Slice 0 finding: with shields up, Tailscale silently drops all inbound traffic regardless of the tailnet policy), **Windows Firewall inbound rule** allowing TCP 443 to `tailscaled.exe` on the laptop's Tailscale address from the phone's Tailscale address (Slice 0 finding: this machine's default inbound action is Block and Tailscale's own rule allows UDP only, so Serve is unreachable without it). The check is read-only; the app shows the exact admin command and never changes firewall settings itself.
- **Lock detection:** WTS session notifications (`WTSRegisterSessionNotification`) as primary; `OpenInputDesktop` failure or non-`Default` desktop treated as locked. (Spike: `LogonUI.exe` is unreliable.) `GET /api/status` → `{ locked, displayOn, keepAwake, agentVersion, diagnostics }`.
- **Audit log** records: every state change, every download, every clipboard read, every auth success/failure, pairing, step-up, session start/end/revoke. Fields `{ ts, action, target, result, sessionId, tailscaleLogin, tailscaleNode }`. Viewable in settings; retained 30 days.

### `auth`
- **Pairing**
  1. Laptop settings → *Pair phone* shows a QR: `https://<laptop>.<tailnet>.ts.net/pair#<token>` (token in **fragment**, never sent in a URL query; one-time, 5-min expiry).
  2. Phone opens it in Safari; request must carry the owner `Tailscale-User-Login`.
  3. Laptop shows **"Pair this device? <tailscale node name>"** — user confirms on the laptop.
  4. Phone registers a passkey (`userVerification: required`, RP ID = laptop's `ts.net` hostname).
  5. User adds it to the Home Screen (iOS 26: ⋯ → Share → *Add to Home Screen*; *Open as Web App* is on by default), opens it from the Home Screen, and **signs in again** with one Face ID tap (passkey autofill / conditional mediation). Standalone web-app cookies are isolated from Safari, hence the second sign-in.
  - **Trusted identity:** the Tailscale account that owns the laptop node (both devices share it). Read automatically at setup and shown for confirmation; nothing for the user to enter.
  - One paired phone; re-pairing revokes the old passkey and all sessions. Renaming the laptop or tailnet changes the RP ID → re-pair required (shown in settings).
- **Session**
  - Created by a passkey assertion. Cookie `__Host-session`, HttpOnly, Secure, SameSite=Strict, Path=/.
  - **Expires at `lastActivity + 10 min`**, with an **absolute cap of 12 h**.
  - `lastActivity` updates only on **user-initiated** requests: mutating verbs, and GETs carrying header `X-User-Intent: 1` (sent by the client only on taps/navigation). Background refetch is disabled; WebSocket traffic never counts.
  - On expiry the server closes any open WebSocket for that session.
  - Settings has *Revoke phone* and *End all sessions*.
- **Step-up** — fresh passkey assertion required for:
  - opening a **sensitive** app (allowlist flag, e.g. Claude Desktop): grants elevation for that app for the rest of the session
  - file upload, delete
  - shutdown, restart
  - closing an app window
  - clipboard **read**
  - (v0.2) terminal, process kill/launch

  Mechanism: server generates a random challenge and stores `challenge → { sessionId, method, path, target, paramsHash, expiresAt (60 s) }`; single use; the assertion must match. Upload: step-up authorizes the **start** of an upload bound to destination + filename + size.
- **CSRF / origin:** exact `Origin` check on mutating requests and WS upgrades; JSON-only request bodies (except upload endpoint, which requires a step-up token); no CORS.
- **Accepted risk:** iOS lets user verification fall back to the device passcode; a thief who knows the passcode passes Face ID prompts.

### `allowlist`
Deny by default. Edited only in the desktop settings window (in-process bridge). Entry kinds:
- **App**
  - *Packaged (MSIX/Store) apps* — identified by **Package Family Name**, launched by **AUMID** (e.g. Claude Desktop installs under a versioned `WindowsApps` path that changes on every update).
  - *Unpackaged apps* — identified by **exe path + Authenticode publisher** (unsigned: exe path + SHA-256, re-confirm on change).
  - Optional window-title pattern. Flag **`sensitive`** (step-up to open).
- **Folder** — absolute path + mode `read` | `read-write`.
- **Capability** — toggles: lock, sleep, keep-awake, shutdown/restart, clipboard read, clipboard write, remote input (r4), (wake display).

### `windows`
- **Push sync (r4.2, owner's request):** `WS /api/sync` (session + Origin checked on upgrade). The laptop sends the phone's lists themselves — `{t:"state", seq, apps?, folders?, system?}` — on connect and right after every allowlist or lock change; the phone writes them straight into its cache (and patches an open folder's mode, or marks a removed folder/app as gone). One ordered socket, so the latest state always wins. The phone sends nothing; it never renews the session; closes with `session-ended` (phone returns to unlock) or `paused`. Replaced a short-lived SSE nudge.
- `GET /api/apps` → allowed apps `{ appId, name, icon, sensitive, running, windows: [{ windowId, title, state }] }`
- `GET /api/windows/{windowId}/snapshot` → `{ texts: [...], controls: [{ controlId, type, name, ancestorPath, actions, value?, toggled?, expanded?, enabled }] }`
  - **Controls** = every on-screen, named element supporting Invoke / Toggle / Value / ExpandCollapse / SelectionItem. **Texts** = visible named Text elements in document order. No app-specific code.
  - Values of **password fields (`IsPassword`) are never returned or logged.**
  - **Screen (r7.2 → r7.3, owner's request: the flat text list was hard to read):** `screen` = the window as the app nests it: `group` boxes (the app's own containers, kept only where they hold more than one thing) around `text` and `control` leaves, each with its position and size in the window. The phone rebuilds a small page from it: inside each box, pieces are split at the widest empty gaps (bands, then columns, recursively); narrow multi-line columns become cards, wide ones stack; touching fragments become one line; text inside a control is its caption; repeated text in the same spot is dropped; text larger than the window's body text shows larger. Tap a control to open its actions. A *List* view keeps the plain controls list.
- `POST /api/windows/{windowId}/controls/{controlId}/{invoke|toggle|set-value|expand|collapse|select}` with body `{ expect: { type, name, ancestorPath }, value? }` → `{ ok, snapshotAfter }`
  - The agent resolves `controlId` (UIA RuntimeId); if stale, re-resolves by `expect`. **If the match is missing, changed, or ambiguous, it fails closed** (`409` + fresh snapshot). It never guesses.
- **Warm-up & retry (spike):** frame-only first snapshot of Chromium/Electron windows retried up to 3× over 2 s; empty snapshots retried before reporting; after an action the element is re-read (≤ 1 s) before returning.
- `WS /api/windows/{windowId}/live` → snapshot diffs while the phone has that window open (≤ 1 Hz, `CacheRequest`, worker thread). Polling stops when no client is viewing.
- **Minimized, hidden and suspended windows (Slice 0 S2):** Electron apps stay readable when hidden to the tray or minimized. If a snapshot comes back empty (frame only), the agent restores the window **without activating it** and retries. If it's still empty, as with WebView2-based apps like WhatsApp or suspended modern Windows apps, the phone shows "This app needs to be in front on the laptop", with a **Bring to front** action (activates the window; this is visible on the laptop). Window streaming (v0.2) is the long-term fallback.
- **Owned dialogs:** standard file Open/Save dialogs are **not exposed** (they would bypass folder allowlisting); the app shows "a file dialog is open on the laptop". Other owned dialogs/popups of an allowed app are included.
- Window actions: `launch` (AUMID or exe), `restore/focus`, `minimize`, `close` (step-up).
- **Pins:** `POST/DELETE /api/pins` `{ appId, expect, label }`; resolved at view time with the same fail-closed rule; unavailable pins are shown as unavailable.

### `system`
- `POST /api/system/lock` · `POST /api/system/sleep` (confirm: "you will lose remote access until someone wakes the laptop") · `POST /api/system/{shutdown|restart}` (step-up + same warning; restart only restores access after the user logs in) · `PUT /api/system/keep-awake {on}` · `GET/PUT /api/clipboard` (text; read = step-up).
- Keep-awake: `PowerCreateRequest` + `PowerSetRequest(System|Display)` held by the agent until turned off.
- **Wake display: cut** (Slice 0 S5 NO-GO). Once the display is off, the laptop is in Modern Standby and the agent is suspended, so there is nothing running to wake it.
- Each endpoint gated by its capability toggle.

### `files`
- `GET /api/files?root={id}&path=` (list) · `GET /api/files/content` (download, streamed, range support) · `POST /api/files/upload` (step-up, `read-write` roots only, **≤ 500 MB**, Kestrel body limit raised on this endpoint only) · `DELETE` (step-up; **to Recycle Bin only — if the item cannot be recycled, fail; never delete permanently**).
- **Downloads on the phone never navigate.** In a Home Screen web app, opening a download URL replaces the app with iOS's file preview, and there's no back button (Slice 0 S4 finding). Downloads are fetched in the background and handed to the iOS share sheet (`navigator.share({ files })`: Save to Files, AirDrop, Open in…). Large files may not fit in memory as one blob; the size limit for share-sheet downloads is to be measured, with chunked or streamed alternatives considered for v0.2.
- **Preview** (amendment, 2026-12-15). Tapping a file opens it full screen at `/preview/{root}/{path…}`, with no tab bar. The top row has back to the folder, **Save or share** and **More** (Move to Recycle Bin, `read-write` roots only). Below it are the file name and its details (type badge, size, pages, sheets or pixel size, date), then the document. The file is fetched with the same background download as Save or share, and sharing reuses it, so it is never downloaded twice. Viewers: PDF (pdf.js, pages drawn as they scroll into view), Word `.docx` (mammoth, text and layout only), Markdown (Preview | Source), spreadsheets `.xlsx`/`.csv`/`.tsv` (first 1,000 rows and 50 columns), images (Fit or Actual size), and code and text with line numbers (first 5,000 lines). Each viewer's library loads only when that kind of file is first opened.
  - Only files **≤ 25 MB** are previewed. Bigger files, other types and files that fail to parse show "no preview" with Save or share; nothing is downloaded until that is tapped.
  - Untrusted content: HTML and SVG source files show as text and never run. SVG images go only in `<img>`. Word and Markdown HTML is sanitised (DOMPurify): no scripts, styles, forms or frames; links only to `http(s)`/`mailto`, opened outside the app; pictures only from inside the file (`data:` raster images), so opening a file never contacts another site.
- Path safety: reject `:` (alternate data streams), reserved device names, `\\?\` and UNC forms; open a handle and validate the **final path** (`GetFinalPathNameByHandle`) is inside the root before any read/write.

### `input` — phone as mouse and keyboard (amendment r4, 2026-11-17)
Owner's request after v0.1. Effectively full control of the laptop, so it's gated harder than anything else.
- **Capability** `remote-input` (off by default; off → every input endpoint is 404, checked before Face ID).
- **Start:** `POST /api/input/start` (step-up — **Face ID every time** input control starts) → a single-use ticket, 30 s, bound to the session. Then `WS /api/input/live`: Origin, Host, owner and session are checked on the upgrade as usual; the first message must be `{"t":"auth","ticket":…}` within 5 s or the socket closes. The ticket never travels in a URL.
- **One controller at a time.** A new start ends the previous socket.
- **Messages** (JSON text, phone → laptop; unknown or malformed → ignored and counted, never crash):
  `move {dx,dy}` relative, clamped ±500 · `button {b: left|right|middle, a: down|up|click}` · `scroll {dx,dy}` wheel units, clamped ±1200 · `text {s}` ≤ 500 UTF-16 units, typed as Unicode (`\n` → Enter, `\t` → Tab) · `key {k, mods?}` with `k` from a fixed list (Enter, Escape, Tab, Backspace, Delete, arrows, Home/End, PageUp/Down, Space, F1–F12, Win, media/volume keys) or one printable character, `mods` ⊂ ctrl/alt/shift/win.
  Laptop → phone: `ready`, `state {locked, elevated, window}` on change (`window` = title of the window in front, ≤ 120 chars, null while locked; never audited), `bye {reason}` before closing.
- **Injection:** Win32 `SendInput`. The phone coalesces moves and scrolls to one message per animation frame. Held buttons and modifiers are always released when the socket ends, whatever the reason.
- **Ends when:** the phone stops · 5 min with no input · session ends, is revoked or expires · remote access paused · capability turned off · another start. Checked every second; the reason is sent before closing.
- **Session activity:** input messages are user-initiated, so they renew the session (at most once per 30 s). This is the one exception to "WebSocket traffic never counts".
- **Windows limits (shown on the phone):** nothing reaches the lock screen or UAC (secure desktop) — by design, the Windows password can't be typed from the phone. Elevated windows ignore input from the non-elevated agent (UIPI); the phone shows "An admin window is in front" while one has focus. While the laptop is locked, input is dropped and the phone says so.
- **Audit:** `input.start` and `input.stop` (with reason and duration) only. **Keystrokes, text and pointer data are never logged.**
- **On the laptop:** a tray notification when control starts, the tray tooltip says "phone is controlling" while active, and a tray item *Stop phone control*.
- **Phone UX:** System → *Mouse & keyboard* opens a full-screen trackpad. One finger moves (with acceleration), tap = left click, two-finger tap = right click, two-finger drag = scroll, tap-then-hold = drag. Left/right buttons under the pad. *Keyboard* button focuses a hidden text field: iOS autocorrect, dictation and composition are handled by diffing the field, not by key events. A key row: Esc, Tab, one-shot Ctrl/Alt/Shift/Win, arrows, Del. The phone screen stays on (Wake Lock) while active. **Typed echo** (r4.1, owner's request — for when the laptop isn't in sight): a panel shows "Typing into <window>" and what the phone has sent as typing (text, Backspace applied, shortcuts and special keys as labels), last ~600 characters, in this screen's memory only — never stored, never sent back. It shows what was sent, not what the laptop displays.
- **Out of scope:** screen preview/streaming (v0.2 window streaming), absolute pointing, multi-monitor awareness, typing on the lock screen.

### `schedules` — run things later or repeatedly (amendment r5, 2026-11-18)
Owner's request: perform any action shown in the app after a delay, at a clock time, or every interval. Owner's choice: **managed only from the phone, run by the laptop agent** (Connector's own timer, never Windows Task Scheduler), because an iPhone web app can't run in the background.
- **Capability** `schedules` (off by default → every schedule endpoint is 404, checked before Face ID). Each schedule also needs its action's own permission (app allowlisted, or the system capability), checked when created **and again at every run**.
- **Triggers** (laptop local time): `delay {seconds}` once, 1 s – 7 days · `at {time "HH:mm[:ss]", daily}` once at the next occurrence, optionally every day · `every {seconds}` 10 s – 7 days.
- **Actions** — anything the phone can do on screen: `control {appId, expect {type, name, ancestorPath}, action, value?}` (an app control; found at run time by expectation across that app's windows, exactly one match or it fails closed, like a tap), `launch {appId}`, `system {name: lock | sleep | restart | shutdown | keep-awake-on | keep-awake-off}`. Keyboard and mouse (r5.1, owner's request; also need the `remote-input` capability): `type {value}` (≤ 10 000 characters, typed like the phone keyboard) · `key {name, mods?}` (same key list as the trackpad) · `click {name: left|right|middle, action: click|double}` at the pointer's current position · `scroll {action: up|down, amount: 1–50 notches}`. Pointer moves aren't schedulable (they're relative, so where they land is unpredictable). Input runs are skipped while the laptop is locked and fail when an admin window is in front (UIPI). Files are not schedulable.
- **API:** `GET /api/schedules` · `POST /api/schedules` (Face ID, binds the whole schedule) · `POST /api/schedules/{id}/pause` · `POST /api/schedules/{id}/resume` (Face ID) · `POST /api/schedules/{id}/delete`. At most 50 schedules. Changes and runs are pushed over `WS /api/sync` as `schedules`.
- **Running:** checked every second. Skipped (recorded, not run) while remote access is paused or when the permission is gone. A run more than 60 s late (laptop asleep) is **missed**, not run late: one-shot schedules end as missed; repeating ones move to their next time. `every` never catches up with a burst.
- **Unattended by design:** runs need no phone session. Face ID at create/resume is the approval. Revoking the phone pauses every schedule.
- **Audit:** `schedule.create / pause / resume / delete / run` with the label and result. A `set-value` or `type` text is stored with the schedule (it has to be typed later) but never logged.

### `schedule-reminders` — heads-up on the phone before a schedule runs (amendment r6, **approved 2026-11-18**)
Owner's request: a countdown like the Dynamic Island. Live Activities need a native app, so that is not possible here. The in-app island pill (`UpcomingIsland`) only works while the app is open. A push notification is the nearest thing that reaches a closed Home Screen web app.

**The notification appears on the iPhone** (lock screen and Notification Centre, like any app's notification), even when Connector is closed. Nothing is shown on the laptop. The laptop's only role is to *send* it, because only the laptop knows when a schedule is about to run: laptop → Apple push service → iPhone.

**This crosses two spec lines (owner approved):**
- **Non-goal "push notifications" (v0.1)** → moved into scope for reminders only.
- **Boundary "Never: add any laptop → phone call"** → one exception: an encrypted Web Push message sent *via Apple's push service*, only while this capability is on. The laptop still never opens a connection to the phone itself, over the tailnet or otherwise.

**Delivery.** Declarative Web Push (iOS 18.4+, Home Screen web apps). The agent makes an outbound HTTPS `POST` to the subscription's endpoint on Apple's Web Push service. Apple delivers it to the phone.
- **VAPID keys:** one P-256 key pair, generated by the agent on first use. Stored in the SQLite `settings` table with the other secrets (user-only ACL). Never committed or logged. The public key is served to the phone; re-pairing does not rotate it.
- **Encryption:** payload encrypted per RFC 8291 (`aes128gcm`). Apple sees endpoint, size and timing, not the text. Signing (ES256 JWT, 1 h, `sub` = the laptop's own `https://<laptop>.<tailnet>.ts.net` origin) and encryption use .NET built-ins (`ECDiffieHellman`, `ECDsa`, `HKDF`, `AesGcm`). **No new NuGet or npm packages.**
- **Endpoint pinned:** a subscription is accepted only if its endpoint is `https://web.push.apple.com/…` (r14 adds `https://fcm.googleapis.com/…` and `https://updates.push.services.mozilla.com/…` for Android). Any other host is rejected. So a stolen session can't point the agent at an arbitrary URL.
- **Subscription:** created on the phone after a tap (`pushManager.subscribe({userVisibleOnly: true, applicationServerKey})`, which shows iOS's permission prompt). Then `POST /api/push/subscribe {endpoint, keys:{p256dh, auth}}`. One subscription only; a new one replaces the old. Stored as one entry in the `settings` table, beside the VAPID keys.
- **Send:** `TTL: 60`, `Urgency: high`, 5 s timeout. Sent from a background task so the runner's 1 s tick is never blocked. `404`/`410` from Apple → delete the subscription (the phone shows "Reminders stopped working — turn them on again"). Other errors are logged and not retried; a late reminder is worse than none.

**What it says.** Title = the schedule's label. Body = the run time in laptop local time, e.g. "Runs at 17:30:00". Nothing else: no app names, control names, values or result. Tapping it opens the app on the Schedules screen (`navigate` = this origin's `/system/schedules`). The label does show on the lock screen; that is the one piece of schedule data leaving the tailnet (encrypted until the phone).

**Timing.** Sent about **15 s before `nextRun`**, at most once per occurrence.
- Not sent if the run would be skipped right now: remote access paused, or the action's permission gone.
- A schedule whose next run is under 5 s away when it's created or resumed gets no reminder.
- `every` schedules shorter than 5 min get no reminders (otherwise a 10 s schedule would buzz the phone every 10 s). *Owner can change this threshold.*
- **Not guaranteed or instant.** Apple may delay or drop it (Low Power Mode, Focus, no signal, Apple's own throttling). The reminder may arrive late, after the run, or never. The run itself never waits on it. A notification can also show while the app is open: declarative push is shown by iOS directly.

**Controls.**
- **Capability `schedule-reminders`** in laptop settings, **off by default**. Off → `/api/push/*` returns 404 and nothing is sent. The subscription is kept so turning it back on works without re-subscribing.
- **Phone opt-in:** a "Remind me before runs" switch at the top of Schedules, shown only when the capability is on and the browser supports push. Off → `POST /api/push/unsubscribe` (agent deletes it) and `subscription.unsubscribe()` on the phone.
- **Re-pairing or revoking the phone deletes the subscription.**
- API: `GET /api/push` → `{publicKey, subscribed}` · `POST /api/push/subscribe` · `POST /api/push/unsubscribe`. Session and Origin checked as usual. No Face ID: it's the owner's own tap, and iOS shows its own permission prompt.

**Tailnet policy: unchanged.** `tag:connector` still has no outbound tailnet grants, and the policy `tests` still assert laptop → phone denied. The push goes over the laptop's ordinary internet connection, which the tailnet policy never restricted.

**Audit:** `push.subscribe`, `push.unsubscribe`, `push.expired` (Apple said gone). Each send: `push.send` with the schedule label and result (sent / failed + status). Endpoint URLs and keys are never logged.

**Tests (no real network):** the HTTP sender sits behind an interface (fake `HttpMessageHandler` in tests). Agent: 15 s timing, once per occurrence, skip rules, `every` < 5 min, capability off → 404 and no send, non-Apple endpoint rejected, 410 deletes, re-pair deletes; RFC 8291 encryption checked by decrypting with the receiver key in the test, plus the RFC 8291 Appendix A test vector; VAPID JWT verifies with the public key. Web: switch shown/hidden by capability and support, subscribe/unsubscribe calls with mocked `PushManager`.

**Lines changed by this amendment:** "push notifications" removed from *Non-goals*; *Boundaries → Never* gets "(except schedule reminders via Web Push, r6)"; *iOS features* row for Declarative Web Push says "Schedule reminders (r6)".

### `schedule-chains` — before or after another schedule (amendment r10, 2026-11-23)
Owner's request: schedule something after, or before, another schedule.
- **Triggers** `after {scheduleId, seconds?, onlyIfOk?}`: `seconds` (0 – 7 d, default 0 = straight away) after **each** run of the other schedule ends — a workflow when it finishes, a single action when it's done. Skips, misses and pauses of the other schedule are not runs. With `onlyIfOk`, only after runs that ended `ok`. `before {scheduleId, seconds}`: `seconds` (10 s – 7 d) ahead of **each** run of the other schedule, as long as that run is known that far ahead (one set closer than that is passed over, not "missed"). A retry of the other schedule is not a new run. Both repeat until paused or deleted; between runs they **wait** (enabled, no next run; the phone says "Waiting for the other schedule"). No `days` (chain a schedule with days instead).
- **Rules:** the other schedule must exist when scheduling (`400 no-such-schedule`). A schedule that others run before or after can't be deleted (`409 in-use`, with their labels); delete those first. Pausing the other schedule makes a `before` wait. Wake, retry and every other rule work as for any schedule. Schedules can't be edited, so loops (A after B after A) can't be made.
- **Phone:** the Schedule sheet's tabs are **In** (the old "After" delay), **At**, **Every**, **After**, **Before**. After / Before pick the other schedule from a list, then how long; After has **Only if it worked**. Reads "Right after “Backup”", "5 min after “Backup” · if it worked", "10 min before “Clock out”". Workflow JSON: `{"kind": "after", "schedule": "Backup", "seconds": "5m", "onlyIfOk": true}`, `{"kind": "before", "schedule": "Clock out", "seconds": "10m"}` (by label; `scheduleId` when two share a label).

### `schedule-skip` — skip today, or until a day (amendment r10, 2026-11-23)
Owner's request: skip a schedule for today, or until Monday, Tuesday, ….
- `POST /api/schedules/{id}/skip {days: 1–7}`: no runs before midnight (laptop time) `days` days from today — 1 = skip today, 3 on a Friday = runs again Monday. The next run moves to the first one on or after that midnight (`every` restarts its rhythm at 00:00). Only repeating, enabled schedules (`every`, `at` with days or daily, `after`, `before`); else `409 cannot-skip`. Skipping only takes runs away, so it needs no Face ID. `POST /api/schedules/{id}/unskip` puts the runs back: Face ID, like resuming. Resuming a paused schedule also ends a skip. Stored as `skip_until` (DB migration v8). Audited `schedule.skip` / `schedule.unskip`.
- **Phone:** the schedule's sheet has **Skip**: *Today*, then *Until Sun … Until next Fri* — the day named is the one it runs again. While skipping: "Skipped today" / "Skipped until Mon · next in …", a *Skipped* badge in the list, and *Stop skipping (Face ID)*.

### `schedule-days` — run only on chosen days (amendment r9, 2026-11-22)
Owner's request: pick the days a schedule runs on, with quick choices for weekdays and weekends.
- **Triggers** `at` and `every` take optional `days: [0–6]` (0 = Sunday, laptop local time, 1–7 distinct days). `at` with `days` repeats at that time on those days (all seven = the old `daily: true`, which still works). `every` with `days` only fires on those days: a time that falls on another day moves to 00:00 of the next chosen day (then keeps its rhythm from there). `delay` and a workflow's `later` step take no days (they run once).
- **Wording** (phone, list and sheets): all seven → "Every day"; Mon–Fri → "Weekdays"; Sat + Sun → "Weekends"; three or more days in a row → a range, "Mon–Wed", also across the week's end ("Fri–Sun", "Sat–Mon"); otherwise listed, Monday first ("Mon, Wed, Fri"). Example: "Weekdays at 18:00:00", "Every 10 min · Mon–Wed".
- **Phone:** the *At* tab has a day picker (Mon … Sun) with **Weekdays**, **Weekends**, **Every day** shortcuts; no days chosen = once. The *Every* tab has the same picker, all days by default. Workflow JSON: `"days": ["mon","fri"]`, `[1,5]`, `"weekdays"`, `"weekends"` or `"every day"`.

### `schedule-options` — wake the laptop, keep retrying (amendment r8, 2026-11-20)
Owner's request: schedules must not depend on the phone (they never did: stored in the laptop's SQLite, run by Connector), and some must run even if the laptop slept, and keep trying until they work. Two per-schedule switches, **both off by default**, set when scheduling or later from the schedule's sheet (turning either on or off needs Face ID, like resuming):
- **Wake the laptop (`wake`).** Connector sets one Windows waitable timer (`SetWaitableTimer`, resume = true) for 60 s before the next regular run of any schedule with `wake` on, and holds a *system-required* power request from 90 s before a wake schedule's run until it finishes (a workflow: until it ends, at most 1 h). Nothing else changes: Connector never edits power settings. Windows only honours the timer when **Allow wake timers** is *Enable* in the power plan (read-only check: `GET /api/schedules/wake` → `{ac, dc}` = `on | off | important | unknown`; *Important only* doesn't count). The phone warns when it's off and says where to turn it on. Retries never wake the laptop (battery). After waking, the laptop is usually at the lock screen, so keyboard and mouse steps are skipped as before; app controls and system actions still work.
- **Keep retrying until it works (`retry`).** (a) A run more than 60 s late (laptop asleep or off, Connector not running) is **run late** instead of missed, once, as long as it's within 24 h of its time. (b) A run that ends in a failure — `fail: …`, `missed`, skipped because the laptop is locked, skipped because its previous run or 5 workflows are still running — is tried again **every 60 s** until it ends `ok`, until the next regular run comes round (repeating schedules), or 24 h after its time (then "gave up retrying"). Not retried: what the owner switched off themselves — remote access paused, schedules turned off, permission removed, a run stopped from the phone. `retryFrom` on the schedule is the time of the occurrence being retried; the phone shows "Retrying".
- **API:** `POST /api/schedules` gains `wake`, `retry` (default false) · `POST /api/schedules/{id}/options {wake, retry}` (Face ID) · `GET /api/schedules/wake`. DB migration v7 adds `wake`, `retry`, `retry_from` to `schedules`. Workflow JSON `schedule` accepts `"wake"` and `"retry"`.

### `workflows` — steps, conditions, loops, saved or throwaway (amendment r7, 2026-11-18)
Owner's request: schedules that do more than one thing — sequences, conditions, loops, a schedule inside a schedule — "highly customizable", saved for re-use or thrown away after one go. Part of the `schedules` capability (no new capability: off → every endpoint here is 404 too). Built and run by the laptop agent, like schedules.
- **A workflow is a list of steps.** Saved workflows have a name and live in a library (≤ 50). A throwaway workflow is the same list sent inline: run once now, or put straight into a schedule, and never kept.
- **Steps:**
  - `do {action, optional?}` — any schedule action (control, launch, system, type, key, click, scroll). A failing step ends the run, unless `optional` ("keep going if this fails").
  - `wait {seconds}` — 1 s – 24 h.
  - `wait-until {when, seconds}` — until a condition holds, checked every second, giving up after `seconds` (1 s – 24 h); giving up ends the run unless `optional`.
  - `if {when, then[], else[]}`.
  - `repeat {times, while?, steps[]}` — up to `times` (1 – 1000); with `while`, stops as soon as the condition no longer holds (checked before each round).
  - `run {workflowId}` — a saved workflow, inline. Saving is refused when that would loop back to itself (`loop`); at most 4 deep at run time.
  - `later {trigger, steps[]}` — **a schedule inside a schedule**: adds a one-off schedule (`delay`, or `at` without `daily`) that runs these steps on its own; the current run carries on. It counts toward the 50 schedules and is shown and managed like any other.
  - `stop` — ends the run (as "ok").
- **Conditions** (each can be turned around with `not`): `app-running {appId}` · `control {appId, expect, test: exists | enabled | on | off | value-is | value-has, text?}` (found by expectation like a scheduled tap; more than one match fails the run, never guessed) · `locked` · `window {text}` front window's title contains (needs `remote-input`, which already shows that title) · `time {from, to}` laptop time between, may wrap midnight · `days {days[0–6]}` · `last-ok` the previous `do` step worked.
- **Permission:** every action and condition needs its own permission (app on the allowlist, system capability, `remote-input`). Checked on save / schedule / run **and again before every step**; a step that's no longer allowed ends the run. Input steps fail while the laptop is locked or into an admin window, as before.
- **Limits:** ≤ 200 steps per workflow, nested ≤ 8 deep. A run ends after 24 h or 10 000 steps. ≤ 5 runs at once; a schedule whose previous run is still going is skipped. Runs advance once a second (waits are whole seconds). Runs live in memory: if Connector stops, its runs stop (the schedule shows "stopped: Connector restarted").
- **Face ID** approves exactly what will run: saving or changing a saved workflow (schedules that use it then run the new version), running now, and scheduling. Stopping a run and deleting need no Face ID (they only take power away). A saved workflow still used by a schedule or another workflow can't be deleted (`409 in-use`).
- **API:** `GET /api/workflows` · `POST /api/workflows {name, steps}` (Face ID) · `POST /api/workflows/{id} {name, steps}` (Face ID) · `POST /api/workflows/{id}/delete` · `POST /api/workflows/run {label, workflowId | steps}` (Face ID) · `POST /api/workflows/runs/{runId}/stop`. Schedule action `workflow {workflowId | steps}`. Saved workflows and active runs are pushed over `WS /api/sync` as `workflows` and `runs`.
- **Stops everything:** pausing remote access, turning schedules off, or revoking the phone (which also pauses every schedule).
- **Export for writing workflows elsewhere** (r7.1, owner's request, e.g. for a Claude project): laptop settings → *Workflow export*. A settings-bridge method (`workflows.export`, in-process; **not** an HTTP endpoint) builds JSON with allowed apps and the controls on their open windows (type / name / ancestorPath / actions only — never values or window texts; none for Face ID apps), capabilities, saved workflows and schedules, key names and limits. Text typed or set by steps shows as `<hidden>` unless the owner switches it on. Audited as `settings.workflows.export`. Syntax and semantics: `docs/workflow-json.md`.
- **Audit:** `workflow.save / delete / run / end / stop`, with the name and result (which step failed and why). Typed or set text is never logged.

---

### `android` — Android phones (amendment r14, 2026-12-15)
The same PWA runs on Android. There is no separate app and no APK: the laptop serves one web app, and it decides at runtime which phone it is on.

- **One platform module.** Everything that differs between iOS and Android lives in `web/src/lib/platform.ts`: OS detection (User-Agent Client Hints `platform` first, then the user agent; anything not Android is iOS), wording (`Face ID` / `fingerprint`, `iPhone` / `phone`, install steps, notification settings path, password manager) and the choice of `PushManager`. Screens never test the OS themselves. The laptop settings window serves both phones and says "Face ID or fingerprint".
- **Baseline:** Chrome on Android 10+ (current stable). Samsung Internet, Edge and Firefox on Android are expected to work but are not the test target. Passkeys use Android's screen lock (fingerprint, face or PIN), held in Google Password Manager or another passkey provider.
- **Install:** Chrome's ⋮ → *Add to Home screen* / *Install app*. The manifest is shared with iOS.
- **Trust bootstrap and setup checks** accept Tailscale peers whose `OS` is `iOS` or `android` (case-insensitive). A tagged laptop still needs exactly one owner across all untagged phones, or the user confirms. The firewall fix prefills the first phone peer's IPv4.
- **Schedule reminders.** The agent sends the same declarative payload (`web_push: 8030`) to every phone. iOS 18.4+ shows it itself. On Android it arrives as an ordinary `push` event: `web/public/push-sw.js` (loaded into the generated service worker with `importScripts`) shows it and, when tapped, focuses or opens the app at `navigate`. Only same-origin URLs are opened; anything else opens the start page. The endpoint allowlist gains Google's FCM (`fcm.googleapis.com`, used by Chrome, Edge and Samsung Internet) and Mozilla's (`updates.push.services.mozilla.com`). Google or Mozilla then see endpoint, size and timing, never the text, as Apple does.
- **Unchanged:** auth, step-up, pairing, Host/Origin checks, every API. Only wording, trust parsing, the push allowlist and the service-worker handler change.
- **Not in r14:** an APK or Trusted Web Activity wrapper (possible later; the agent would serve `/.well-known/assetlinks.json`), Android-specific UI styling, home-screen widgets.

**Tests:** web: OS detection (Chrome, Samsung Internet, Firefox, iPhone, client hints) and per-OS wording; existing screen tests run as iOS. Agent: Android peers trusted and used for the firewall fix, mixed iOS/Android owners ambiguous, FCM and Mozilla endpoints accepted, look-alike hosts rejected.

## UX Principles (both phone and desktop)
- **Three tabs on phone:** Apps · Files · System. Pins sit at the top of Apps.
- Any control reachable in **≤ 3 taps** from opening the app.
- One design system shared by phone and desktop; follows system light/dark; thumb-sized targets (≥ 44 pt); no dense tables on phone.
- Every action gives feedback within 300 ms (pending state) and a clear result (done / failed + reason).
- Explicit states: locked ("Laptop locked — controls may take a moment"), unreachable, paused, control changed (409).
- Irreversible-for-remote actions (sleep, shutdown, restart) always show what will happen to remote access.
- The service worker caches only the app shell; **never `/api`**.

### iOS 26 platform features to use (phone)
Verified against WebKit release notes unless marked *believed*; all used as progressive enhancement.

| Feature | Since | Use in this app |
|---|---|---|
| Every Home Screen site opens as a web app by default | iOS 26.0 | Simpler install step in pairing; still ship a manifest (`display: standalone`, icons, `theme_color`) |
| Anchor Positioning | Safari 26.0 | Control action menus and pin menus anchored to the tapped control, no JS positioning |
| Scroll-driven animations | Safari 26.0 | Large title that collapses into a compact glass header as you scroll an app's controls |
| `text-wrap: pretty` | Safari 26.0 | Clean wrapping for long control names and app text |
| Navigation API | Safari 26.2 | SPA routing with proper back-swipe behaviour; fall back to History API on 26.0/26.1 |
| View Transitions (same-document) | Safari 18 | Smooth Apps → Window → Control transitions |
| `<input type="checkbox" switch>` | Safari 18 | Native iOS switch with haptic feedback for Toggle controls and keep-awake |
| Passkey autofill (conditional mediation) | Safari 16 | One-tap Face ID unlock screen |
| Popover API + `<dialog>` | Safari 17 | Confirm sheets (sleep / shutdown warnings), step-up prompts |
| Declarative Web Push | iOS 18.4 | Schedule reminders (amendment r6) |
| Screen Wake Lock | iOS 18.4 in Home Screen apps (*believed*) | Keep the phone screen on while viewing a live window |

**Liquid Glass look:** iOS 26 has no web API for system Liquid Glass. Approximate it with translucent `backdrop-filter` bars and edge-to-edge layout (`viewport-fit=cover` + `env(safe-area-inset-*)`). Fall back to solid surfaces when the user has reduced motion/transparency settings, where detectable.

---

## Commands
```
# one-time
winget install Microsoft.DotNet.SDK.10
# Tailscale admin console: enable MagicDNS + HTTPS certificates; apply policy (see docs/tailnet-policy.hujson)
tailscale serve --bg http://127.0.0.1:47821

# agent
dotnet build agent/Connector.slnx
dotnet test agent/Connector.slnx --filter "Category!=Uia"
dotnet test agent/Connector.slnx --filter "Category=Uia"     # needs interactive desktop
dotnet run --project agent/src/Connector.Agent

# web
npm --prefix web install
npm --prefix web run dev          # Vite dev server, proxies /api to 47821
npm --prefix web run build        # outputs to agent/src/Connector.Agent/wwwroot
npm --prefix web run lint
npm --prefix web test
npm --prefix web run e2e          # Playwright, iPhone 15 viewport, mocked API
```

## Project Structure
```
agent/
  Connector.slnx
  src/Connector.Agent/         → tray host, Kestrel setup, WebView2 window + host-object bridge, wwwroot (built web)
  src/Connector.Core/          → modules: Auth/, Allowlist/, Windows/, System/, Files/, Audit/, Storage/
  tests/Connector.Core.Tests/  → unit + integration tests
  tests/UiaFixtureApp/         → tiny WinForms app with known controls, target for Category=Uia tests
web/
  src/phone/                   → PWA routes (Apps, Files, System, pairing, unlock)
  src/desktop/                 → settings routes (Allowlist, Pairing, Sessions, Audit, Setup checks)
  src/ui/                      → shared design-system components
  src/lib/api/                 → typed API client (+ desktop bridge client)
  e2e/                         → Playwright specs
docs/ideas/                    → one-pagers
docs/tailnet-policy.hujson     → reference tailnet policy incl. tests
spikes/                        → throwaway experiments + findings (uia-feasibility, slice-0)
SPEC.md                        → this file
```

## Code Style
C#: file-scoped namespaces, records for DTOs, one endpoint group per module, no business logic in endpoint lambdas.
```csharp
namespace Connector.Core.Windows;

public sealed record ControlExpectation(string Type, string Name, string AncestorPath);
public sealed record ActionRequest(ControlExpectation Expect, string? Value);

public static class WindowsEndpoints
{
    public static RouteGroupBuilder MapWindows(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/windows").RequireAuthorization(Policies.Session);
        g.MapGet("/{windowId}/snapshot", (string windowId, IWindowService svc, CancellationToken ct)
            => svc.SnapshotAsync(windowId, ct));
        g.MapPost("/{windowId}/controls/{controlId}/{action}",
            (string windowId, string controlId, string action, ActionRequest req, IWindowService svc, CancellationToken ct)
            => svc.ActAsync(windowId, controlId, action, req, ct));
        return g;
    }
}
```
TypeScript: strict mode, function components, data via TanStack Query hooks in `lib/api`, no `any`.
```ts
export function useSnapshot(windowId: string) {
  return useQuery({
    queryKey: ['snapshot', windowId],
    queryFn: () => api.get<Snapshot>(`/windows/${windowId}/snapshot`, { userIntent: true }),
    refetchOnWindowFocus: false,
  });
}
```
Naming: C# PascalCase; TS camelCase; files kebab-case in `web/`; API paths kebab-case.

## Testing Strategy
- **Unit (xUnit):** session expiry (`lastActivity + 10 min`, 12 h cap, which requests count as activity), step-up challenge binding (wrong session/path/target/params, reuse, expiry), Origin/Host checks, path safety (`..`, junctions, symlinks, ADS, device names, `\\?\`, UNC, case), allowlist matching (PFN, publisher, hash), control re-resolution fail-closed cases. ≥ 80% line coverage on `Connector.Core`.
- **UIA integration (`Category=Uia`):** against `UiaFixtureApp` — snapshot lists all fixture controls; invoke/toggle/set-value round-trip; stale RuntimeId re-resolve; ambiguous match → 409; password field value never returned.
- **Security tests:** missing/foreign `Tailscale-User-Login` → 401; wrong `Host`/`Origin` → 403; no session → 401; missing step-up → 403; expired session closes WS; no admin function reachable over HTTP; non-allowlisted app/folder/capability → **404**.
- **Web (Vitest):** components and hooks with mocked API; activity header only on user intent.
- **E2E (Playwright, iPhone viewport):** pair → unlock → open app → press control → see result; session expiry; step-up; 409 control-changed flow.
- **Tailnet policy tests:** `tests` block in the policy file asserting phone → laptop:443 allowed, laptop → phone denied, other devices → laptop denied.
- **Manual checklist per release:** real iPhone over mobile data: Workfolio *Clock out*, Claude Desktop prompt + *Send* (throwaway session), 60-min locked run, 500 MB file round-trip.

## Boundaries
- **Always:** check session + allowlist on every remote endpoint; verify Host/Origin; canonicalize and handle-validate paths before any file operation; write an audit entry per the audit list; run unit + security tests before commit; keep phone UI within the UX principles.
- **Ask first:** adding NuGet/npm dependencies beyond the Tech Stack table; changing ports, auth rules, session timing, step-up list or tailnet policy; anything that runs elevated (admin); pressing real controls in user apps (Slice 0 S3).
- **Never:** expose any admin function over HTTP; bind Kestrel to a non-loopback interface; enable Tailscale Funnel; store passkeys/sessions in plain files; add any laptop → phone call (sole exception: schedule reminders via Apple Web Push, r6); return password-field values; delete files permanently; press real controls in user apps in automated tests; commit secrets or tailnet keys.

## Success Criteria (v0.1 is done when)
1. From the iPhone on **mobile data**, the user opens Workfolio in the PWA, sees its controls (incl. *Clock out*, timer text), and pressing *Clock out* clocks out — verified on the laptop.
2. From the iPhone, after Face ID for the sensitive app, the user types into Claude Desktop's *Prompt* and presses *Send* in a throwaway session; the message appears in Claude Desktop.
3. Criterion 1 succeeds after the laptop has been **locked ≥ 60 min with the display on** (display-off = Modern Standby, per Slice 0 S5); criterion 2 likewise.
4. A non-allowlisted app, folder or capability is **not visible and not callable** (API returns 404).
5. Tailnet policy `tests` pass: phone → laptop:443 allowed; laptop → phone denied; any other tailnet device → laptop denied.
6. Session expires exactly 10 min after the last user-initiated request (and at 12 h regardless); upload, delete, shutdown/restart, window close, clipboard read and opening a sensitive app each prompt Face ID.
7. Over Tailscale on mobile data, across 20 trials measured in the agent's request log: snapshot served **p90 < 1.5 s**; action result returned **p90 < 2 s**.
8. A **500 MB** file uploads and downloads inside the standalone PWA without corruption (SHA-256 match).
9. All automated tests green; audit log contains every action, download, clipboard read and auth event from criteria 1–8.

## Open Questions
1. **Pins in v0.1?** Default: keep (small, big UX win); cut first if v0.1 slips.

## Resolved
- **Owner identity:** the Tailscale account that owns both the laptop and the phone; read automatically at setup.
- **Laptop's other tailnet access:** not needed. `tag:connector` gets no outbound grants.
- **Slice 0 S3:** approved. A real *Clock out* at the end of a workday, and *Send* in a throwaway Claude session.
- **Phone OS:** iOS 26+; features listed in *iOS 26 platform features*.
