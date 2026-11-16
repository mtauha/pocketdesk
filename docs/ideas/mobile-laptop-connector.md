# Mobile Laptop Connector

## Problem Statement
How might we control anything on a Windows laptop — any allowed app, the file system, the system itself — from an iPhone, anywhere, in one simple place, with access flowing only phone → laptop?

## Recommended Direction
A **general control panel built from five primitives**, no per-app integrations:

| Primitive | Covers |
|---|---|
| **Windows** (allowed apps only) | Any GUI app — Workfolio, Claude Desktop (Claude Code + Cowork), Docker Desktop, browsers |
| **Terminal** | Any CLI — Claude Code CLI, Codex, `docker`, scripts, processes waiting for input |
| **Files** | Browse / download / upload / rename / delete within allowed roots |
| **Processes** | List, CPU/RAM, kill, launch |
| **System** | Lock, sleep, wake display, keep-awake, shutdown, clipboard |

GUI apps are driven via **Windows UI Automation**: the agent reads an app's real controls and renders them as native, thumb-sized phone controls; tapping invokes the real control (no mouse simulation). A **single-window stream with tap-through** is the fallback for apps that expose nothing useful. **Pins** let the user long-press any control (Claude's prompt box, Workfolio's Stop) to build a home screen of personal remotes — no app-specific code.

Laptop runs a **per-user tray agent** started at logon (not a Windows service — services live in session 0 and can't see or drive the user's apps), listening only on loopback behind `tailscale serve` (which provides HTTPS on the laptop's `ts.net` name). See SPEC.md for the full trust layout. Phone runs a **home-screen PWA**. **Tailscale ACLs** enforce one-way access: phone → laptop:PORT, nothing back.

The Windows app's one job is the **allowlist**: nothing (app, folder, capability) is visible on the phone until allowed there. UI on both sides: minimal, calm, one design system.

## Tech Stack
- **Agent:** C# / .NET 9 — best-in-class access to UI Automation (FlaUI / UIA3), Windows.Graphics.Capture (per-window capture), ConPTY (interactive terminals), power APIs.
- **Agent API:** ASP.NET Core (Kestrel) — REST for actions, WebSockets for live data (terminal, window frames, events). SQLite for allowlist, pins, audit log.
- **Frontend:** React + TypeScript + Vite, one codebase used twice:
  - the **phone PWA**, served over HTTPS via `tailscale serve` (gives a real cert on `<laptop>.<tailnet>.ts.net`, required for passkeys and PWA install);
  - the **Windows allowlist/settings window**, rendered in WebView2 inside the tray app → identical look and feel on both sides.
- **Terminal UI:** xterm.js. **Window stream:** WebP/JPEG frames over WebSocket for MVP; WebRTC/H.264 later if needed.
- **Auth:** WebAuthn passkeys (Face ID) via Fido2NetLib, layered on top of Tailscale identity.

## Security Model
- **Network:** Tailscale only; agent binds to loopback behind `tailscale serve`; tailnet policy grants only the phone's node → laptop:443; laptop has no grant to the phone; Funnel never enabled.
- **Session:** Face ID unlock creates a session. Every 10 minutes the session is checked: if there was activity in that window it is refreshed, otherwise it expires and the next open requires Face ID again.
- **Step-up (Face ID per action, regardless of session):** anything that grants admin-level power —
  - opening a Terminal session
  - killing/launching processes
  - file write/delete/upload (read-only browsing stays on session auth)
  - shutdown / restart / sign-out
  - changing allowlist or security settings (Windows-side only; never from phone)
- **Allowlist:** deny by default for apps, folders, primitives.
- **Audit log:** every action recorded on the laptop with timestamp, device, result; viewable in the Windows app.

## Display / Lock Behavior
- Screen generally stays on (user habit). For the edge case where it's off, the agent can **wake the display** and hold it on while the phone is connected (`SetThreadExecutionState`).
- Optional keep-awake while any pinned/active item is in use.
- **Unlocking a locked Windows session from the phone is NOT possible from a user-level app** — the lock screen is a secure desktop that rejects injected input. Typing the Windows password remotely would require a custom credential provider (system-level, security-critical). Deferred; see Not Doing.

## Key Assumptions to Validate
- [x] **UI Automation works while the session is locked** — reads and actions succeeded during a short lock; long locks still to verify. See `spikes/uia-feasibility/FINDINGS.md`.
- [x] **Claude Desktop exposes a usable UIA tree** — yes, after a Chromium accessibility warm-up (32 actionable controls incl. Prompt, Stop, model picker).
- [x] **Workfolio exposes usable controls** — yes (Clock out, Take a break, timer). Tray-minimized case still untested.
- [ ] **PWA feels smooth** on mobile data — window stream and terminal latency over Tailscale.
- [ ] **Passkeys work on a `*.ts.net` HTTPS origin** from an installed iOS PWA.
- [ ] **Tailscale ACL enforces one-way** between two personal devices.

## MVP Scope (v0.1)
**In:** tray agent; allowlist UI; PWA shell; Tailscale + passkey auth with 10-min sliding session and step-up; audit log; **Windows** (UIA view + stream fallback + pins); **Files** (browse/download; upload/delete with step-up); **System** (lock, sleep, wake display, keep-awake, clipboard).

**Next (v0.2):** **Terminal** (interactive, sessions survive phone disconnects), **Processes**, push notifications.

## Not Doing (and Why)
- **Per-app integrations** (Docker API, Claude API, Task Scheduler) — the five primitives cover them; integrations multiply maintenance.
- **Full-desktop remote control** — that's RDP, which felt clunky; we expose single allowed windows.
- **Native iOS app** — PWA proves the product without Mac/App Store friction; revisit only if it feels sluggish.
- **Laptop → phone access** — one-way by requirement, enforced at the network layer.
- **Remote unlock of the Windows lock screen** — needs a credential provider; high risk, revisit after v0.2.
- **Changing allowlist/security from the phone** — the laptop is the trust anchor.
- **macOS/Linux agents, trackpad/keyboard mode, AI "do it for me" layer** — future releases; primitives keep them possible.

## Open Questions
- Pins: per-device or synced? (Single phone for now → simple.)
- What exactly counts as "activity" for session refresh — any request, or only user-initiated taps? (Proposed: user-initiated only, so an open-but-idle live stream doesn't keep the session alive forever.)
