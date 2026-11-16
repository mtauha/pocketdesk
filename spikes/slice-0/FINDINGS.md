# Slice 0 — Feasibility findings

Spec: [SPEC.md › slice-0](../../SPEC.md). Each item ends in **GO / NO-GO**; SPEC.md is updated with the results before module work starts. Logs land in `logs/`.

| # | Question | How to run | Status | Result |
|---|---|---|---|---|
| S1a | Long lock, lid open, **display on** (60+ min) | `s1-long-lock.ps1 -Label lid-open` (no `-DisplayOff`: S5 showed display-off means Modern Standby), then Win+L and leave | ⏭️ **skipped by user** (2026-11-16) | Deferred to v0.1 success criterion 3. Evidence so far: short locks fine (UIA spike). Script stays available. |
| S1b | Long lock, lid closed on AC (60+ min) | `s1-long-lock.ps1 -Label lid-closed`, lock, close lid; afterwards check System log for Kernel-Power 506/507 | ⏭️ **skipped by user** | Expected NO-GO if closing the lid turns the display off and enters Modern Standby, as in S5. Until verified, setup tells the user to keep the lid open. |

**Slice 0 closed 2026-11-16.** GO: S2 (Electron), S3 (accepted), S4. NO-GO: S5 (wake display cut; display must stay on). Skipped: S1.
| S2 | Hidden / tray / minimized windows | `s2-hidden.ps1 -App <name>` (hides or un-minimizes, reads, restores original state) | ✅ **GO for Electron apps**, ⚠️ gaps elsewhere | Workfolio has no tray mode (per user), so this was tested on other apps. **Electron apps stay fully readable:** Claude Desktop hidden for 10 s kept 43/43 controls; Slack hidden kept 86/86; Slack minimized kept 87. **WhatsApp (WebView2-based) exposes nothing** but its window frame, minimized or restored without focus (3 controls after 14 s). Content probably needs real activation; not tested, to avoid stealing focus. **Settings and Realtek (modern Windows apps) expose 0 elements** while Windows has them suspended in the background. |
| S3a | Real *Clock out* (unlocked + locked) | end of workday — run together with Claude | ✅ **accepted by user without a live test** (2026-11-16) | Accepted on the evidence: *Clock out* is a standard `Invoke` button; Invoke and Toggle actions landed both unlocked and locked (spike runs 1–2); the controls stay readable while locked. The real press will be confirmed during v0.1 success criterion 1. |
| S3b | Real *Send* in throwaway Claude session (unlocked + locked) | run together with Claude | ✅ **accepted by user** (2026-11-16); real press to be confirmed in v0.1 criterion 2 | Unlocked, no send: `ValuePattern.SetValue` on Claude Desktop's *Prompt* **does register with the app**. A **Send** button appeared, enabled, and replaced *Reply / Dictate a reply / Start a side chat*. Clearing the text restored the original buttons. This answers the review's main concern (that SetValue might not update the editor's state). Still to do: actually press Send in a throwaway session, unlocked and locked. |
| S4 | Passkey + cookies + download in iOS 26 Home Screen web app | minimal server in `s4-passkey/` behind `tailscale serve` | ✅ **GO** | iPhone 15, iOS 26 (Safari 26.4). The passkey registers in Safari with user verification (Face ID). Button and autofill sign-in both work, in Safari and in the Home Screen app. The Home Screen app arrived already holding Safari's session cookie (state copied at install). Background download: 5 MB, hash match, ~0.85–1.3 s. **A navigating download traps the Home Screen app** (file preview, no back button); the share-sheet download works and dismissing it returns to the app (now a SPEC rule). Session survived switching apps and reopening: *reported by the user, not captured in logs*. Supported: Navigation API, View Transitions, conditional UI. |
| S5 | Wake display while locked | `s5-wake-display.ps1`, lock, watch screen, note which M# woke it | ❌ **NO-GO**, with a bigger finding | Turning the display off while locked **puts the laptop into Modern Standby immediately** (System log: Kernel-Power 506 "entering Modern Standby" at 19:41:01, the same second as display-off; 507 "exiting" at 19:41:30 on user wake). This happens even with AC sleep = Never. The script was **frozen for the whole standby period** and only resumed after the user woke the laptop. M2–M4 then ran (19:42:00–19:42:30) with the display already on, so they prove nothing. M1 failed on a script bug (`0x80000002` overflowed into a signed int in PowerShell). A user-level agent therefore can't wake the display, and **can't do anything at all once the display is off**. Wake display is cut from v0.1; see the SPEC power assumption. First run hung on a broadcast `SendMessage`, fixed with `PostMessage`. |

## Prerequisites
- [ ] Power settings: on AC, sleep = Never; lid close = Do nothing; display off = Never. **Correction (2026-11-16, later):** the earlier "already OK" reading was wrong; a broken PowerShell parse produced zeros. The agent's setup probe (`PowerReadACValueIndex`), confirmed by `powercfg /q`, shows **AC sleep = 300 s, display off = 300 s, lid = hibernate (2)**. Not yet fixed by the user. Device uses Modern Standby (S0). S5's conclusion is unaffected (display-off → standby at the same second); S1, had it run, would have hit the 5-min sleep.
- [ ] Tailscale: HTTPS certificates enabled
- [x] .NET 10 SDK installed (10.0.404)

## Notes

### App survey (2026-11-16, unlocked, read-only — `survey-apps.ps1`)
| App | Actionable controls | Snapshot time (managed UIA) |
|---|---|---|
| Slack | 86 | ~1.9 s |
| Chrome | 47–55 | 2.2–3.1 s |
| Claude Desktop (2 windows) | 38 / 43 | 1.0–3.7 s (first pass slowest) |
| Workfolio | 10 | 0.3 s |
| WhatsApp (minimized), Settings, Realtek Audio Console, Invisiwind | 0 | — |

**Performance risk:** with the spike's managed `System.Windows.Automation` client and per-element pattern queries, snapshots take 1–3.7 s, against SPEC criterion 7 (p90 < 1.5 s). The real agent must use FlaUI UIA3 with a `CacheRequest` (one round trip for the properties and patterns it needs), and should measure this early in the `windows` module.

### S4 setup blocker: Windows Firewall (2026-11-16)
- **Symptom:** iPhone Safari hung on `https://laptop.tailnet-example.ts.net` and on `https://100.64.0.10`; the server got no requests.
- **Ruled out:**
  - Tailscale tunnel: disco and TSMP pings both OK.
  - Tailnet policy: the laptop's packet filter shows iPhone → `100.64.0.10:443`.
  - Name lookup: the bare IP hung the same way.
  - A second VPN on the iPhone.
  - Kaspersky reports: no blocks.
- **Evidence:** `tailscale debug capture` over 150 s recorded 39 iPhone → laptop packets (10 SYNs to 443) and **0** laptop → iPhone packets. Windows' TCP stack never saw a connection.
- **Cause:** Windows Firewall's default inbound action is **Block**, and the only Tailscale rule (`Tailscale-Process`) allows **UDP** only. Serve's listener (`tailscaled` on `100.64.0.10:443`, a normal OS socket on Windows) gets no inbound TCP.
- **Fix (part 1, not enough on its own):** an admin-added rule allowing inbound TCP 443 for `tailscaled.exe`, local `100.64.0.10`, remote `100.64.0.30`. The page still hung, even with Kaspersky's firewall paused.
- **Further evidence:** `pktmon` recorded **0 packets** from the iPhone in the Windows network stack, and 0 drops. Decoding the Tailscale capture showed the SYNs as `FromPeer` only, never delivered to the OS.
- **Real cause:** Tailscale **`ShieldsUp=true`** ("Block incoming connections") on the laptop. Tailscale drops all inbound traffic itself before the OS sees it; disco and TSMP pings are unaffected, which made the link look healthy.
- **Fix (part 2):** user enabled "Allow incoming connections". The page loads on the iPhone. Both checks are now in SPEC setup checks. Whether the firewall rule is also required is still to be confirmed.
