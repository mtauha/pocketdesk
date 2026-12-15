# Contributing

Thanks for helping. Bug reports, fixes and well-scoped features are all welcome.

## Before you start

- **Bugs:** open an issue with what you did, what you expected, and what happened. Say which phone and browser
  (for example iPhone 16, iOS 26.2, Home Screen app; or Pixel 9, Chrome 143), and the Windows version.
- **Security issues:** don't open an issue; see [SECURITY.md](SECURITY.md).
- **Features:** open an issue first. [SPEC.md](SPEC.md) is the source of truth for what Connector does and doesn't do,
  including its *Non-goals* and *Boundaries*. A change in behaviour comes with a SPEC amendment in the same pull request.

## Building and testing

You need Windows 11, the .NET 10 SDK and Node 24+.

```bash
npm --prefix web ci
npm --prefix web test
npm --prefix web run lint
npm --prefix web run build      # builds into agent/src/Connector.Agent/wwwroot

dotnet build agent/Connector.slnx
dotnet test --solution agent/Connector.slnx
```

Build the web app before the agent. CI runs all of the above on every pull request.

## Pull requests

- Keep each pull request to one change, with tests. Security-relevant code (auth, Host/Origin checks, path safety,
  push, anything on the network) needs tests for the refusal cases, not just the happy path.
- Follow the *Code Style* section of the SPEC: file-scoped namespaces and records in C#; strict TypeScript, function
  components and TanStack Query hooks in `web/src/lib/api`.
- Anything that differs between iPhone and Android goes in `web/src/lib/platform.ts`, never in a screen.
- User-facing text is short and plain, and says what happens rather than what failed.

By contributing, you agree that your contribution is licensed under the [Apache License 2.0](LICENSE).
