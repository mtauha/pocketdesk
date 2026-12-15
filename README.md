# Mobile Laptop Connector

Control what you allow on your Windows laptop from your iPhone or Android phone — any app's on-screen controls, files and system actions — over your private Tailscale network, one-way (phone → laptop only).

- **What and why:** [SPEC.md](SPEC.md) (approved v0.1 spec) · [docs/ideas/mobile-laptop-connector.md](docs/ideas/mobile-laptop-connector.md)
- **Progress:** [tasks/plan.md](tasks/plan.md) · [tasks/todo.md](tasks/todo.md)
- **Feasibility results:** [spikes/slice-0/FINDINGS.md](spikes/slice-0/FINDINGS.md)

## Layout
| Path | What |
|---|---|
| `agent/` | .NET 10 tray agent (`Connector.Agent`), core logic (`Connector.Core`), tests |
| `web/` | React + TypeScript app — phone web app and desktop settings; builds into the agent |
| `docs/` | One-pager, reference tailnet policy |
| `spikes/` | Throwaway experiments and their findings |

## Prerequisites
- Windows 11, .NET 10 SDK, Node 24+
- Tailscale on laptop and phone (same account), MagicDNS + HTTPS certificates enabled
- On the laptop: Tailscale **Allow incoming connections** on, and a Windows Firewall rule allowing TCP 443 to `tailscaled.exe` from the phone (the tray's **Setup checks** shows exact commands)

## Commands
```bash
# web app (builds into agent/src/Connector.Agent/wwwroot)
npm --prefix web install
npm --prefix web test
npm --prefix web run lint
npm --prefix web run build

# agent
dotnet build agent/Connector.slnx
dotnet test --solution agent/Connector.slnx
dotnet run --project agent/src/Connector.Agent

# expose to the phone over the tailnet (HTTPS on <laptop>.<tailnet>.ts.net)
tailscale serve --bg http://127.0.0.1:47821
```

Build the web app before the agent so `wwwroot` is copied next to `Connector.exe`.

## Known
- `npm audit` reports low/moderate advisories in `vite-plugin-pwa`'s build-time tooling; nothing from it ships to the phone.
