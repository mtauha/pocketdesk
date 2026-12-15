# Mobile Laptop Connector

Control what you allow on your Windows laptop from your phone (iPhone or Android): any app's on-screen controls,
your files and system actions, from anywhere, over your own private [Tailscale](https://tailscale.com) network.

Access is **one-way**: the phone reaches the laptop, and the laptop never reaches the phone. Nothing is exposed to
the public internet, and nothing is visible to the phone until you allow it on the laptop.

> **Status:** early (v0.1). Used daily on Windows 11 with an iPhone. Android support is new and less tested.
> There is no installer yet; you build it from source.

## What you can do from your phone

- **Apps:** open an allowed app and see every button, field and piece of text on its screen, then press, type and
  select as if you were at the laptop. This uses Windows UI Automation, not screen streaming.
- **Files:** browse allowed folders, preview files (PDF, Word, Markdown, spreadsheets, images, code), save or share
  them, upload into folders you allowed for writing, and move files to the Recycle Bin.
- **System:** lock, sleep, keep awake, shut down or restart, and send or read the clipboard (text).
- **Mouse and keyboard:** use the phone as a trackpad and keyboard for the whole screen.
- **Schedules and workflows:** run actions later or on repeat, chain steps with conditions and loops, and get an
  optional notification on the phone just before a schedule runs.

Sensitive apps and powerful actions ask for Face ID or your fingerprint each time.

## How it works

```
 phone (PWA)  ──HTTPS over your tailnet──▶  tailscale serve :443  ──▶  Connector agent on 127.0.0.1:47821
```

- **Laptop:** a .NET 10 tray app (`agent/`). It runs as you, never as a service. It serves the phone app and the
  API on `127.0.0.1` only.
- **Network:** Tailscale Serve gives the laptop a real HTTPS name (`<laptop>.<tailnet>.ts.net`) that only devices on
  your tailnet can reach. Funnel (public internet) is never used; the setup checks fail if it's on.
- **Phone:** a React web app (`web/`), installed to the home screen as a PWA. There is one app for both iPhone and
  Android. Pairing uses a QR code that you confirm on the laptop, then a passkey.
- **Allowlist:** on the laptop you choose exactly which apps, folders and system actions the phone may use. The
  default is nothing.

[SPEC.md](SPEC.md) describes the full design and security model. [SECURITY.md](SECURITY.md) covers how to report
a vulnerability.

## Requirements

- Windows 11 laptop
- iPhone on iOS 26+ (Safari, Home Screen app) or Android phone with current Chrome
- Tailscale on both, signed in to the **same account**, with MagicDNS and HTTPS certificates enabled for the tailnet
- To build: .NET 10 SDK and Node 24+

## Getting started

1. **Build** (web first, because it builds into the agent's `wwwroot`):
   ```bash
   npm --prefix web ci
   npm --prefix web run build
   dotnet build agent/Connector.slnx
   ```
2. **Run** the agent:
   ```bash
   dotnet run --project agent/src/Connector.Agent
   ```
   A tray icon appears. Open tray → **Setup checks…**. Each failing check shows the exact command to fix it. Usually
   that means allowing incoming Tailscale connections, a Windows Firewall rule for TCP 443 to `tailscaled.exe`, and
   power settings that keep the laptop reachable.
3. **Publish it to your tailnet:**
   ```bash
   tailscale serve --bg http://127.0.0.1:47821
   ```
   Optionally, lock the tailnet down further with the example policy in [docs/tailnet-policy.hujson](docs/tailnet-policy.hujson).
4. **Pair your phone:** tray → **Pair phone…**, scan the QR code with the phone, confirm on the laptop, and create
   the passkey. Then add Connector to your home screen:
   - iPhone: Share → *Add to Home Screen*
   - Android (Chrome): ⋮ → *Install app*
5. **Allow things:** in the laptop's settings, add the apps, folders and system actions the phone may use.

## Development

```bash
npm --prefix web test           # web unit tests (Vitest)
npm --prefix web run lint       # oxlint
npm --prefix web run dev        # phone app with hot reload; proxies /api to the running agent
dotnet test --solution agent/Connector.slnx
```

| Path | What |
|---|---|
| `agent/src/Connector.Agent` | Tray app, settings window, pairing window |
| `agent/src/Connector.Core` | Everything else: API, auth, allowlist, UI Automation, files, schedules, push |
| `agent/tests` | Agent tests |
| `web/src/phone` | Phone app screens |
| `web/src/desktop` | Laptop settings window (shown in the tray app) |
| `web/src/lib/platform.ts` | Every iPhone/Android difference, in one place |
| `docs/` | Idea one-pager, workflow JSON format, example tailnet policy |
| `tools/` | Acceptance and file-transfer check scripts |

See [CONTRIBUTING.md](CONTRIBUTING.md) before opening a pull request.

## Known issues

- `npm audit` reports low/moderate advisories in `vite-plugin-pwa`'s build-time tooling. Nothing from it ships to the phone.
- Apps running elevated (as administrator) can't be controlled, because Windows blocks a non-elevated process from
  driving them.

## Licence

[Apache License 2.0](LICENSE). See [NOTICE](NOTICE).
