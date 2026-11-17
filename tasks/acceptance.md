# v0.1 acceptance (M10)

SPEC › Success Criteria. "Auto" = covered by automated tests (run `dotnet test agent/tests/Connector.Core.Tests` and `npm --prefix web test`). "You" = needs the iPhone.

| # | Criterion | How it's checked | Status |
|---|-----------|------------------|--------|
| 1 | Workfolio *Clock out* from the phone on mobile data | You — step A | ✅ 2026-11-17 (audit: Workfolio toggle *Resume work*, ok) |
| 2 | Claude Desktop: Face ID → type → *Send* in a throwaway chat | You — step B | ✅ 2026-11-17 (audit: *Prompt* set, *Send* pressed) |
| 3 | 1 and 2 again after ≥ 60 min locked, display on | You — step C | ☐ |
| 4 | Non-allowed app / folder / capability not visible, not callable (404) | Auto — `AcceptanceTests` (17 endpoints + empty lists), plus per-module tests | ✅ |
| 5 | Policy tests: phone → laptop:443 only; laptop → phone denied; other devices → laptop denied | You — step D (Tailscale runs the tests when you save) | ✅ 2026-11-17, policy saved, all tests passed |
| 6 | Session ends 10 min after last tap (12 h cap); Face ID for upload, delete, shutdown/restart, clipboard read, sensitive apps | Auto — session + step-up tests; session ends now audited (`auth.session-end`). You — step E for the real 10 min | ✅ ended after 10 min. The end wasn't audited; fixed with a 30 s sweep (b84ddae) — confirm in Activity next time |
| 7 | Mobile data, 20 trials: snapshot p90 < 1.5 s, action p90 < 2 s | You use it (steps A–C), then `tools/acceptance-report.ps1` | ☐ |
| 8 | 500 MB down + up inside the Home Screen app, SHA-256 match | You — step F with `tools/big-file-check.ps1` | ☐ |
| 9 | All tests green; audit has every action, download, clipboard read and auth event from 1–8 | Auto (261 agent + 38 web) + a look at Settings → Activity after A–F | ☐ |

Not in v0.1 (deferred, so not checked): window close, pins, live WebSocket updates.

## Your steps

Turn **Wi-Fi off** on the iPhone for A–F (mobile data only). Open Connector from the **Home Screen**, not Safari.

**A. Workfolio.** Clock in on the laptop first. On the phone: Apps → Workfolio → the timer shows → **Press** on *Clock out*. On the laptop, Workfolio shows you clocked out. Repeat a few times across the day; refresh-heavy use counts toward criterion 7.

**B. Claude.** Apps → Claude → *Unlock with Face ID* → open a throwaway chat on the laptop → type into *Prompt*, tap **Set** → **Press** on *Send*. The message appears in Claude Desktop.

**C. Long lock.** Lock the laptop (Win+L), display on, on AC. Wait at least 60 minutes. Repeat A and B from the phone.

**D. Tailnet policy.** Admin console → Access controls → JSON editor. Merge in `docs/tailnet-policy.hujson` (hosts, the grant, the tests) and **Save**. If Tailscale refuses with a failed test, copy the message to me: it names the rule that still allows too much.

**E. 10-minute session.** Use the app, note the time of your last tap, lock the phone. After 9 min: open it, it still works (that tap renews). Leave it 10+ min untouched: it asks for Face ID. Settings → Activity on the laptop shows `auth.session-end … idle 10 min`.

**F. 500 MB.** On the laptop:
```
.\tools\big-file-check.ps1 -Create -Folder D:\Projects
```
On the phone: Files → Projects → `connector-500MB-test.bin` → *Save or share* → Save to Files. Then **Upload** that saved file back into Projects (it becomes `connector-500MB-test (2).bin`). On the laptop:
```
.\tools\big-file-check.ps1 -Verify -Folder D:\Projects
.\tools\big-file-check.ps1 -Clean -Folder D:\Projects
```
If the download fails on the phone (500 MB in memory may be too much for iOS), tell me; that's the measurement the spec asks for.

**Afterwards (criterion 7):**
```
.\tools\acceptance-report.ps1
```
