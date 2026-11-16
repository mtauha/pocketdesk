# Spike: Windows UI Automation feasibility (2026-11-16)

**Question:** Can a user-level agent see and operate *any* allowed app's controls (generic, not per-app) via Windows UI Automation — including while the laptop is locked?

**Apps tested:** Workfolio 0.1.55 (Electron), Claude Desktop (Electron). Windows 11 Pro, Windows PowerShell 5.1 + `System.Windows.Automation` (UIA, managed client).

## Results

| Test | Workfolio | Claude Desktop |
|---|---|---|
| Control tree readable (unlocked) | ✅ 44 nodes, all labelled: Clock out, Take a break, timer text, quick links | ⚠️ Frame only on first query → ✅ full tree (285 nodes) on second query |
| Actionable controls found generically | 10 | 32 (Prompt edit, Stop, model picker, panel toggles, message actions…) |
| Act while unlocked | ✅ Toggle (theme) flipped and restored | ✅ `ValuePattern.SetValue` on Prompt, read back, restored |
| Act while locked | ✅ Toggle applied (both toggles landed) | ✅ SetValue applied |
| Read while locked | ✅ 10/10 controls present (run 2) · ⚠️ stale names / not-found right after lock (run 1) | ✅ 31/32 (only diff = content that legitimately changed) |
| Lock→unlock transition | ⚠️ Momentary 0/10 at the instant of unlock | — |

Not exercised (deliberately — real side effects): pressing Workfolio **Clock out**, pressing Claude **Send**. Both are ordinary `Invoke` buttons, same mechanism as the controls tested.

## What this means for the design

1. **Generic approach works.** "List every on-screen, named control that supports Invoke / Toggle / Value / ExpandCollapse / SelectionItem" produced a sensible, minimal control list for both apps without any app-specific code. This becomes the phone's per-app view.
2. **Chromium/Electron apps need an accessibility warm-up.** First UIA query activates Chromium's renderer accessibility; the agent should query allowed windows once at startup/allow-time and re-query if the tree looks like a bare frame.
3. **Reads can be stale or briefly empty** around lock/unlock transitions. The agent must:
   - re-snapshot on demand and retry when a tree is suddenly empty;
   - after any action, re-read the element before reporting success (don't trust the immediate value).
4. **Locked laptop is viable** for UIA reads and actions (based on a short ~10 s lock + one action run). The "forgot to clock out" case is expected to work.
5. **Lock detection:** `LogonUI.exe` lingers after unlock on this machine — unreliable. Use `OpenInputDesktop` (input desktop name ≠ `Default` ⇒ locked) or WTS session notifications.

## Still open
- [ ] **Long locks** (10+ min, display off, Modern Standby): Chromium may throttle/suspend background renderers. Build this check into the agent as a self-diagnostic rather than a manual test.
- [ ] **Send in Claude / Clock out in Workfolio** end-to-end — verify in the first real build on a throwaway Claude session.
- [ ] **Tray-minimized windows** — Workfolio was open; behaviour when hidden to tray not yet tested.
- [ ] Non-Chromium apps (WPF, WinUI, Win32, Qt) — expected to be equal or better, not tested.

## Scripts
- `uia-dump.ps1` — dump a process's control tree with patterns.
- `uia-act.ps1` — reversible actions (toggle twice, set/restore value), optional wait-for-lock.
- `uia-locked-all.ps1` — generic actionable-control snapshot; compares baseline vs. while-locked every 3 s.
