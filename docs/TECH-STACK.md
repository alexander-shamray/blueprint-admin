# Tech stack

The technical profile of `blueprint-admin`: what it is written in, what it
speaks, what it runs and how it is tested and held to its rules.
[`FEATURES.md`](FEATURES.md) lists what it does. Versions are never restated
here: [`global.json`](../global.json) pins the .NET SDK,
[`Directory.Packages.props`](../Directory.Packages.props) every NuGet package,
[`src/Admin.Web/package.json`](../src/Admin.Web/package.json) every npm package
and [`.nvmrc`](../.nvmrc) Node.

## Languages

- **C#**, for the host, the MCP server and the host's tests.
  [`src/Admin.Host/`](../src/Admin.Host/), [`src/Admin.Mcp/`](../src/Admin.Mcp/)
- **TypeScript**, for the single-page application and its end-to-end tests.
  [`src/Admin.Web/`](../src/Admin.Web/)
- **Python**, for the repository's gates, the game-day runner and the
  token report. [`.github/`](../.github/), [`tools/`](../tools/)
- **PowerShell and Bash**, run as the platform's own documented blocks
  (the load and stress runs) and as the local check scripts.
  [`LoadRunService`](../src/Admin.Host/Stack/LoadRunService.cs),
  [`.claude/scripts/`](../.claude/scripts/)
- **PromQL and LogQL**, the backend dashboards' queries run against
  Prometheus and Loki. [`GoldenSignals`](../src/Admin.Host/Telemetry/GoldenSignals.cs),
  [`OutboxSignals`](../src/Admin.Host/Telemetry/OutboxSignals.cs)

## Frameworks and libraries

- **ASP.NET Core minimal APIs** on .NET, with typed options, hosted
  services and `TimeProvider`. [`Program.cs`](../src/Admin.Host/Program.cs)
- **Angular**: standalone components, signals, the router, forms,
  Angular Material and the CDK, and `@angular/localize` for i18n.
  [`app.config.ts`](../src/Admin.Web/src/app/app.config.ts)
- **RxJS** for the SPA's streams.
- **angular-gridster2** for the editable widget grid.
  [`workspace-grid.ts`](../src/Admin.Web/src/app/workspace/workspace-grid.ts)
- **Cytoscape** with the dagre layout for the platform topology, and
  **Mermaid** for diagrams in notes.
  [`widgets/`](../src/Admin.Web/src/app/workspace/widgets/)
- **Anthropic .NET SDK**, through the platform's own `Common.Assistant`
  and `Common.Assistant.Anthropic` packages, consumed from GitHub Packages.
  [`AnthropicProviderFactory`](../src/Admin.Host/Assistant/AnthropicProviderFactory.cs),
  [`nuget.config`](../nuget.config)
- **Shared front-end packages** `@alexander-shamray/blueprint-assistant` and
  `@alexander-shamray/blueprint-core`, published by the sibling frontend.
  [`src/Admin.Web/.npmrc`](../src/Admin.Web/.npmrc)

## Protocols

- **HTTP/REST**: the host's own `/api`, and every platform call it proxies
  through the gateway without rewriting status or body.
  [`RequestProxy`](../src/Admin.Host/Api/RequestProxy.cs)
- **OpenAPI**: the services' documents are read to build the API page and
  diffed for operation, status and schema changes.
  [`OpenApiReader`](../src/Admin.Host/Api/OpenApiReader.cs),
  [`OpenApiChanges`](../src/Admin.Host/Api/OpenApiChanges.cs)
- **OAuth 2.0 / OpenID Connect and JWT**: tokens from Keycloak's token
  endpoint for realm users, their claims decoded for display.
  [`TokenService`](../src/Admin.Host/Identity/TokenService.cs),
  [`JwtPayload`](../src/Admin.Host/Identity/JwtPayload.cs)
- **Server-Sent Events**: live job output, resumable by `Last-Event-ID`
  from a ring buffer, and the assistant's streamed replies.
  [`JobStream`](../src/Admin.Host/Jobs/JobStream.cs),
  [`AssistantEndpoints`](../src/Admin.Host/Assistant/AssistantEndpoints.cs)
- **Model Context Protocol** (JSON-RPC over stdio) for external agents.
  [`McpServer`](../src/Admin.Mcp/McpServer.cs)
- **HTTP conditional requests**: the saved workspace is written only with an
  `If-Match` of the entity tag it was based on.
  [`WorkspaceEndpoints`](../src/Admin.Host/Workspace/WorkspaceEndpoints.cs)
- **Pre-signed object-store uploads**: an image `PUT` to the URL the BFF
  signed. [`ProductImageUploader`](../src/Admin.Host/Api/ProductImageUploader.cs)

## Data stores and messaging

- **RabbitMQ**: queues, exchanges, bindings and permissions read through
  `rabbitmqctl` in its container, and the backend's dead-letter and replay
  tools run against it. [`BrokerService`](../src/Admin.Host/Broker/BrokerService.cs),
  [`DeadLetterService`](../src/Admin.Host/Broker/DeadLetterService.cs)
- **S3-compatible object store and image edge**, checked for provisioning
  and exercised by an upload. [`WorkstationDoctor`](../src/Admin.Host/Stack/WorkstationDoctor.cs)
- **Mailpit** as the mail sink. [`MailSinkClient`](../src/Admin.Host/Mail/MailSinkClient.cs)
- **Local JSON files** for the workspace, OpenAPI baselines and journals,
  under one configured data directory.
  [`WorkspaceStore`](../src/Admin.Host/Workspace/WorkspaceStore.cs),
  [`RebuildJournal`](../src/Admin.Host/Broker/RebuildJournal.cs)

## Infrastructure and containers

- **Docker Compose**, driven as child processes with the platform's own
  files and overrides, its model validated before an adopter's files are
  merged. [`ComposeService`](../src/Admin.Host/Compose/ComposeService.cs),
  [`ComposeModelCheck`](../src/Admin.Host/Compose/ComposeModelCheck.cs)
- **Keycloak** for identity, **k6** for load and stress runs.
  [`StressRunService`](../src/Admin.Host/Stack/StressRunService.cs)
- **Cross-platform process control**: whole-tree kill, a Win32 job object
  so no descendant outlives the host, `PATHEXT` resolution for `npm.cmd`,
  and IPv4-first connects. [`ProcessRunner`](../src/Admin.Host/Jobs/ProcessRunner.cs),
  [`WindowsJobObject`](../src/Admin.Host/Jobs/WindowsJobObject.cs),
  [`ExecutableResolver`](../src/Admin.Host/Jobs/ExecutableResolver.cs),
  [`Ipv4FirstConnect`](../src/Admin.Host/Platform/Ipv4FirstConnect.cs)

## Observability

- **Prometheus** metrics and alert rules, queried through **Grafana**'s
  datasource proxy. [`GrafanaClient`](../src/Admin.Host/Telemetry/GrafanaClient.cs),
  [`AlertStripService`](../src/Admin.Host/Telemetry/AlertStripService.cs)
- **Loki** logs and **Tempo** traces (OTLP attributes and severities),
  joined per correlation id into one timeline, with deep links into
  Grafana Explore. [`EventTraceService`](../src/Admin.Host/Trace/EventTraceService.cs),
  [`ExploreLink`](../src/Admin.Host/Trace/ExploreLink.cs)

## Security

- Loopback-only bind enforced against configuration, no CORS, an
  `Origin`/`Sec-Fetch-Site` guard against cross-site requests, framing
  denied, and a Content-Security-Policy with script hashes read from the
  build. [`Security/`](../src/Admin.Host/Security/)
- A credential scrubber shared by fixtures, the transcript and exports, and
  a redactor in front of the language model.
  [`FixtureScrubber`](../src/Admin.Host/Fakes/FixtureScrubber.cs),
  [`AdminRedactor`](../src/Admin.Host/Assistant/AdminRedactor.cs)

## Testing

- **xunit v3**, **Shouldly**, `Microsoft.AspNetCore.Mvc.Testing` and the
  fake `TimeProvider` for the host.
  [`tests/Admin.Host.Tests/`](../tests/Admin.Host.Tests/)
- **Drift tests** that read every fact copied from the backend back at its
  source, with a coverage test that fails on an unchecked citation.
  [`DriftCoverageTests`](../tests/Admin.Host.Tests/Drift/DriftCoverageTests.cs)
- **Vitest** with jsdom for the SPA, and **Playwright** end-to-end smoke
  against FakePlatform, failing on any CSP violation.
  [`e2e/`](../src/Admin.Web/e2e/)
- **FakePlatform**: recorded fixtures and scripted fakes for every process
  and HTTP surface. [`Fakes/`](../src/Admin.Host/Fakes/)
- **Python `unittest`** suites for each gate and tool, and a game-day
  runner that causes real failures against the stack.
  [`tools/game-day/`](../tools/game-day/)
- [`docs/testing.md`](testing.md) owns what runs where.

## CI/CD and quality gates

- **GitHub Actions**: host tests on Linux and Windows, SPA lint, format,
  test and build, sharded Playwright in a digest-pinned image, a build of
  every commit, a pinned-backend drift job, and red-`main` handling.
  [`workflows/`](../.github/workflows/)
- **Repository gates**: change locality, commit form, closure, comments,
  duplication and harness drift run from the base commit's copy, in
  [`gates.yml`](../.github/workflows/gates.yml), and package pins in
  [`pin-gate.yml`](../.github/workflows/pin-gate.yml); build output, issue
  forms, plan size and the Playwright image run in
  [`ci.yml`](../.github/workflows/ci.yml), and workflow lint runs actionlint.
- **Supply chain**: exact pins on both toolchains, `npm ci` from the
  lockfile, actions pinned by commit, Dependabot for NuGet, npm and Actions,
  and CodeQL. [`dependabot.yml`](../.github/dependabot.yml),
  [`codeql.yml`](../.github/workflows/codeql.yml)
- **Build policy**: .NET analysers with warnings as errors, `.editorconfig`
  style enforced at build, ESLint and Prettier for the SPA.
  [`Directory.Build.props`](../Directory.Build.props),
  [`.editorconfig`](../.editorconfig), [`eslint.config.js`](../src/Admin.Web/eslint.config.js)

## Architecture and practices

- **Specification-driven design**: behaviour traced to numbered sections
  of the design specs. [`docs/superpowers/specs/`](superpowers/specs/)
- **Single ownership of facts**: each fact has one owner and every other
  mention cites it, enforced by a change-class contract and gate.
  [`docs/change-locality.md`](change-locality.md)
- **Ports and adapters at the edges**: a process-runner seam and an HTTP
  handler seam make the real platform and the fakes interchangeable.
  [`IProcessRunner`](../src/Admin.Host/Jobs/IProcessRunner.cs),
  [`FakePlatformHandler`](../src/Admin.Host/Fakes/FakePlatformHandler.cs)
- **Crash recovery by reconciliation**: hosted services restore leases,
  rebuilds and broker passwords a dead host left behind.
  [`LeaseReconciler`](../src/Admin.Host/Stack/LeaseReconciler.cs)
- **Serialised side effects**: one gate for every job that changes the
  stack, and a cap on every awaited command.
  [`ComposeGate`](../src/Admin.Host/Compose/ComposeGate.cs),
  [`JobCap`](../src/Admin.Host/Jobs/JobCap.cs)
- **Versioned persisted documents** with forward migrations.
  [`WorkspaceMigrations`](../src/Admin.Host/Workspace/WorkspaceMigrations.cs)

## Developer tooling and AI-agent harness

- **Claude Code** commands that ship a change end to end with a local
  review loop, audit for bugs and security, run peer teams and land
  Dependabot updates. [`.claude/commands/`](../.claude/commands/)
- **Capability-restricted agents** for review and audit, and **guard
  hooks** on edits and git. [`.claude/agents/`](../.claude/agents/),
  [`.claude/hooks/`](../.claude/hooks/)
- **A shared harness** synced from its own repository, held by a drift gate.
  [`.harness/`](../.harness/)
- **A local code index** served over MCP, and a token-usage report.
  [`codebase-index`](../.claude/skills/codebase-index/),
  [`tools/token-usage/`](../tools/token-usage/)

## Skills demonstrated

- **Full-stack development** in C# and TypeScript, from a written
  specification to a tested product.
- **Distributed-systems operations**: sagas, outboxes, dead letters,
  projections and correlation-id tracing across a message broker.
- **Observability engineering** across metrics, logs and traces.
- **Security by default**: loopback binding, CSRF and clickjacking
  defences, CSP, secret scrubbing and LLM-input redaction.
- **Systems programming across operating systems**: process trees, Win32
  job objects, crash recovery and bounded waits.
- **Testability as architecture**: a first-class fake platform, recorded
  fixtures, and drift tests against a sibling repository.
- **Applied AI integration**: a tool-using assistant and an MCP server,
  both read-only by construction.
- **Engineering process**: CI gates that test their own coverage,
  supply-chain pinning, and a harness that lets AI coding agents work the
  repository safely.
