# Tech stack

What the console is built with, in one page. Each line names a technology or a
practice and links where it is used; [`FEATURES.md`](FEATURES.md) lists what
the console does with it. This page restates no version, port or count:
[`global.json`](../global.json) pins the .NET SDK,
[`Directory.Packages.props`](../Directory.Packages.props) every NuGet package,
[`package.json`](../src/Admin.Web/package.json) every npm package of
the SPA and [`.nvmrc`](../.nvmrc) Node.

## Languages

- C# for the host, the MCP server and their tests
  ([`src/Admin.Host/`](../src/Admin.Host/),
  [`src/Admin.Mcp/`](../src/Admin.Mcp/),
  [`tests/`](../tests/Admin.Host.Tests/)).
- TypeScript for the single-page application and its end-to-end tests
  ([`src/Admin.Web/`](../src/Admin.Web/)).
- Python for the repository's gates, the game-day runner and the token report
  ([`.github/`](../.github/), [`tools/`](../tools/)).
- PowerShell for the blocks of `run-locally.md` the host runs as written, and
  Bash for the local check scripts
  ([`LoadRunService`](../src/Admin.Host/Stack/LoadRunService.cs),
  [`.claude/scripts/`](../.claude/scripts/)).
- PromQL for the backend dashboards' panels and LogQL for a correlation id's
  lines ([`GoldenSignals`](../src/Admin.Host/Telemetry/GoldenSignals.cs),
  [`EventTraceService`](../src/Admin.Host/Trace/EventTraceService.cs)).

## Frameworks and libraries

- ASP.NET Core minimal APIs, with typed options, hosted services and an
  injected `TimeProvider` ([`Program.cs`](../src/Admin.Host/Program.cs)).
- Angular: standalone components, signals, zoneless change detection, the
  router, forms, Angular Material with the CDK, and `@angular/localize`
  ([`app.config.ts`](../src/Admin.Web/src/app/app.config.ts)).
- RxJS for the SPA's streams
  ([`host-client.ts`](../src/Admin.Web/src/app/core/host/host-client.ts)).
- angular-gridster2 for the editable widget grid
  ([`workspace-grid.ts`](../src/Admin.Web/src/app/workspace/workspace-grid.ts)).
- Cytoscape with the dagre layout for the platform diagram, and Mermaid for a
  note's diagram and the request sequence, each loaded when it is first drawn
  ([`graph-loader.ts`](../src/Admin.Web/src/app/workspace/widgets/topology/graph-loader.ts),
  [`mermaid-loader.ts`](../src/Admin.Web/src/app/workspace/widgets/note/mermaid-loader.ts)).
- The Anthropic .NET SDK, behind the backend's `Common.Assistant` and
  `Common.Assistant.Anthropic` packages from GitHub Packages
  ([`AnthropicProviderFactory`](../src/Admin.Host/Assistant/AnthropicProviderFactory.cs),
  [`nuget.config`](../nuget.config)).
- The sibling frontend's `@alexander-shamray/blueprint-assistant`, the
  assistant's browser client, and the `blueprint-core` package it needs
  ([`assistant-service.ts`](../src/Admin.Web/src/app/assistant/assistant-service.ts),
  [`.npmrc`](../src/Admin.Web/.npmrc)).

## Protocols

- HTTP and REST: the host's own `/api`, and each platform call it proxies with
  its status and body as they came
  ([`RequestProxy`](../src/Admin.Host/Api/RequestProxy.cs)).
- OpenAPI: the services' documents build the API page and are compared with a
  kept baseline ([`OpenApiReader`](../src/Admin.Host/Api/OpenApiReader.cs),
  [`OpenApiChanges`](../src/Admin.Host/Api/OpenApiChanges.cs)).
- OAuth 2.0 and JWT: a password grant at Keycloak's OpenID Connect token
  endpoint, and the token's claims decoded for display, not validated
  ([`TokenService`](../src/Admin.Host/Identity/TokenService.cs),
  [`JwtPayload`](../src/Admin.Host/Identity/JwtPayload.cs)).
- Server-Sent Events: job output, resumed by `Last-Event-ID` from a ring
  buffer, and the assistant's replies
  ([`JobStream`](../src/Admin.Host/Jobs/JobStream.cs),
  [`AssistantEndpoints`](../src/Admin.Host/Assistant/AssistantEndpoints.cs)).
- Model Context Protocol: JSON-RPC over stdio, for an external agent
  ([`McpServer`](../src/Admin.Mcp/McpServer.cs)).
- HTTP conditional requests: a save of the workspace needs the `If-Match` of the
  document it was based on, while an import replaces it whatever it was
  ([`WorkspaceEndpoints`](../src/Admin.Host/Workspace/WorkspaceEndpoints.cs)).
- Pre-signed uploads: a product image is `PUT` to the URL the BFF signed
  ([`ProductImageUploader`](../src/Admin.Host/Api/ProductImageUploader.cs)).

## Data and messaging

The stores are the platform's, reached from outside; the console's own state
is files.

- RabbitMQ, inspected through `rabbitmqctl` in its container, and worked with
  the backend's dead-letter and replay tools
  ([`BrokerService`](../src/Admin.Host/Broker/BrokerService.cs),
  [`DeadLetterService`](../src/Admin.Host/Broker/DeadLetterService.cs),
  [`ProjectionRebuildService`](../src/Admin.Host/Broker/ProjectionRebuildService.cs)).
- SQL Server, where the backend's replay tool reads the outboxes over the
  connections the console hands it, and the load and stress runs' blocks read
  product prices through `sqlcmd`
  ([`BffReplayConnections`](../src/Admin.Host/Broker/BffReplayConnections.cs),
  [`LoadRunService`](../src/Admin.Host/Stack/LoadRunService.cs)).
- The platform's object store and image edge, checked for provisioning and
  exercised by an upload and a read back
  ([`WorkstationDoctor`](../src/Admin.Host/Stack/WorkstationDoctor.cs),
  [`scenario-image.ts`](../src/Admin.Web/src/app/features/scenario/scenario-image.ts)).
- Mailpit, the platform's mail sink, read only
  ([`MailSinkClient`](../src/Admin.Host/Mail/MailSinkClient.cs)).
- Local files under `Admin:DataDir` for the workspace, the OpenAPI baselines
  and the journals a restart reads
  ([`WorkspaceStore`](../src/Admin.Host/Workspace/WorkspaceStore.cs),
  [`OpenApiBaselines`](../src/Admin.Host/Api/OpenApiBaselines.cs),
  [`RebuildJournal`](../src/Admin.Host/Broker/RebuildJournal.cs)).

## Infrastructure

The console itself is neither containerised nor deployed: both are non-goals of
the [design](superpowers/specs/2026-09-14-blueprint-admin-design.md#13-non-goals).

- Docker Compose, run as child processes over the platform's own files, and
  its merged model checked before an adopter's files are used
  ([`ComposeService`](../src/Admin.Host/Compose/ComposeService.cs),
  [`ComposeModelCheck`](../src/Admin.Host/Compose/ComposeModelCheck.cs)).
- Keycloak for the platform's identities, and k6 for its load and stress runs
  ([`TokenService`](../src/Admin.Host/Identity/TokenService.cs),
  [`StressRunService`](../src/Admin.Host/Stack/StressRunService.cs)).
- Process control: a whole tree killed on Stop, a Win32 job object that ends a
  command's tree with the host on Windows, and `PATHEXT` resolution for
  `npm.cmd` ([`ProcessRunner`](../src/Admin.Host/Jobs/ProcessRunner.cs),
  [`WindowsJobObject`](../src/Admin.Host/Jobs/WindowsJobObject.cs),
  [`ExecutableResolver`](../src/Admin.Host/Jobs/ExecutableResolver.cs)).
- IPv4 tried first, since Compose publishes on it alone and a refused `::1` is
  slow on Windows
  ([`Ipv4FirstConnect`](../src/Admin.Host/Platform/Ipv4FirstConnect.cs)).

## Observability

- Prometheus metrics and alert rules, read through Grafana's datasource proxy
  ([`GrafanaClient`](../src/Admin.Host/Telemetry/GrafanaClient.cs),
  [`AlertStripService`](../src/Admin.Host/Telemetry/AlertStripService.cs)).
- Loki lines and Tempo spans, with their OpenTelemetry attributes and
  severities, joined into one timeline per correlation id, each row linked
  into Grafana Explore
  ([`EventTraceService`](../src/Admin.Host/Trace/EventTraceService.cs),
  [`ExploreLink`](../src/Admin.Host/Trace/ExploreLink.cs)).

## Security

- A console with no login, so a loopback-only bind, a cross-site origin guard,
  framing protection and a Content-Security-Policy stand in for one
  ([`Security/`](../src/Admin.Host/Security/), the
  [design's §8](superpowers/specs/2026-09-14-blueprint-admin-design.md#8-security-posture)).
- One credential scrubber for the fixtures, the transcript and the scenario
  export, and a redactor built on it in front of the language model
  ([`FixtureScrubber`](../src/Admin.Host/Fakes/FixtureScrubber.cs),
  [`AdminRedactor`](../src/Admin.Host/Assistant/AdminRedactor.cs)).

## Testing

[`testing.md`](testing.md) owns what runs where and what each suite needs.

- xUnit, Shouldly, `Microsoft.AspNetCore.Mvc.Testing` and the fake
  `TimeProvider` for the host
  ([`tests/Admin.Host.Tests/`](../tests/Admin.Host.Tests/)).
- Vitest with jsdom for the SPA, and a Playwright smoke against FakePlatform
  that fails on a Content-Security-Policy violation
  ([`angular.json`](../src/Admin.Web/angular.json),
  [`e2e/fixtures.ts`](../src/Admin.Web/e2e/fixtures.ts)).
- Drift tests that read the facts copied from the backend back at their
  source, and a coverage test that fails on a file that cites the backend with
  neither a check nor a listed reason
  ([`Drift/`](../tests/Admin.Host.Tests/Drift/),
  [`DriftCoverageTests`](../tests/Admin.Host.Tests/Drift/DriftCoverageTests.cs)).
- FakePlatform as the test double for every process and HTTP surface
  ([`Fakes/`](../src/Admin.Host/Fakes/)).
- A game day of the console's own, which causes real failures against a
  running stack and checks what `/api` says of each
  ([`tools/game-day/`](../tools/game-day/README.md)).
- Python `unittest` for the gates and the tools
  ([`test_pin_gate.py`](../.github/pin-gate/test_pin_gate.py) is one).

## CI and gates

- GitHub Actions: the host on Linux and Windows, the SPA's checks, a sharded
  Playwright smoke, a build of every commit before the head, and drift against
  a pinned backend commit ([`ci.yml`](../.github/workflows/ci.yml)).
- Repository gates, each in a directory of its own under
  [`.github/`](../.github/) with a `README.md` that states its claim. Several
  are judged by the base commit's copy, so that a pull request cannot weaken
  the gate that judges it ([`gates.yml`](../.github/workflows/gates.yml)).
- Supply chain: exact pins on both toolchains, `npm ci` from the lockfile,
  actions pinned by commit, Dependabot and CodeQL
  ([`pin-gate/`](../.github/pin-gate/README.md),
  [`dependabot.yml`](../.github/dependabot.yml),
  [`codeql.yml`](../.github/workflows/codeql.yml)).
- Build policy: .NET analysers with warnings as errors, ESLint and Prettier
  ([`Directory.Build.props`](../Directory.Build.props),
  [`eslint.config.js`](../src/Admin.Web/eslint.config.js),
  [`working-rules.md`](working-rules.md#build-policy)).

## Architecture and practices

- Specification first: behaviour is traced to a numbered section of a design
  document ([`superpowers/specs/`](superpowers/specs/)).
- One owner per fact, every other mention a citation, and each change held to
  a declared class and touch set by a gate
  ([`change-locality.md`](change-locality.md),
  [`locality-gate/`](../.github/locality-gate/README.md)).
- Ports at the edges: one seam for processes and one for HTTP make the real
  platform and the fake interchangeable
  ([`IProcessRunner`](../src/Admin.Host/Jobs/IProcessRunner.cs),
  [`FakePlatformHandler`](../src/Admin.Host/Fakes/FakePlatformHandler.cs)).
- Recovery by reconciliation: at start the host undoes the lease, the stopped
  BFF and the broker password a dead host left
  ([`LeaseReconciler`](../src/Admin.Host/Stack/LeaseReconciler.cs),
  [`RebuildReconciler`](../src/Admin.Host/Broker/RebuildReconciler.cs),
  [`DeadLetterPasswordReconciler`](../src/Admin.Host/Broker/DeadLetterPasswordReconciler.cs)).
- Serialised side effects: one gate for the jobs that stop or start the
  platform's services, and a cap on the commands such a job waits for, but for
  the stress run's steps, which have a Stop instead
  ([`ComposeGate`](../src/Admin.Host/Compose/ComposeGate.cs),
  [`JobCap`](../src/Admin.Host/Jobs/JobCap.cs)).
- Versioned documents: a saved workspace is migrated forward when it is read
  ([`WorkspaceMigrations`](../src/Admin.Host/Workspace/WorkspaceMigrations.cs)).

## Developer tooling and the agent harness

- Claude Code commands that take a change to a merged pull request through a
  local review loop, sweep for bugs and security faults, run a team of peers
  and land Dependabot's updates ([`.claude/commands/`](../.claude/commands/)).
- Reviewer and auditor agents with no tool that edits or runs anything, and
  guard hooks on edits and git commands
  ([`.claude/agents/`](../.claude/agents/),
  [`.claude/hooks/`](../.claude/hooks/)).
- The harness is shared: it is synced from a repository of its own, and a gate
  refuses a managed file that differs from it
  ([`.harness/`](../.harness/),
  [`harness-drift/`](../.github/harness-drift/README.md)).
- A local code index served over MCP, and a report of where a session's tokens
  go ([`.mcp.json`](../.mcp.json),
  [`tools/token-usage/`](../tools/token-usage/README.md)).

## Skills the work shows

- Full-stack development in C# and TypeScript, from a written specification to
  a tested product ([`specs/`](superpowers/specs/),
  [`src/`](../src/), [`tests/`](../tests/)).
- Operating a distributed system: sagas, outboxes, dead letters, projections
  and correlation ids followed across a broker
  ([`SpanRecogniser`](../src/Admin.Host/Trace/SpanRecogniser.cs),
  [`OutboxSignals`](../src/Admin.Host/Telemetry/OutboxSignals.cs),
  [`Broker/`](../src/Admin.Host/Broker/)).
- Observability across metrics, logs and traces
  ([`Telemetry/`](../src/Admin.Host/Telemetry/),
  [`Trace/`](../src/Admin.Host/Trace/)).
- Security by default: a loopback bind, cross-site and clickjacking defences, a
  content security policy, scrubbed secrets and redacted model input
  ([`Security/`](../src/Admin.Host/Security/),
  [`AdminRedactor`](../src/Admin.Host/Assistant/AdminRedactor.cs)).
- Systems programming: process trees, Win32 job objects, crash recovery and
  bounded waits ([`Jobs/`](../src/Admin.Host/Jobs/)).
- Testability as architecture: a fake platform that ships with the product,
  recorded fixtures, and drift tests against a sibling repository
  ([`Fakes/`](../src/Admin.Host/Fakes/),
  [`Drift/`](../tests/Admin.Host.Tests/Drift/)).
- Applied AI: an assistant that uses tools and an MCP server, neither with a
  tool that changes the platform
  ([`AdminReadTools`](../src/Admin.Host/Assistant/AdminReadTools.cs),
  [`McpServer`](../src/Admin.Mcp/McpServer.cs)).
- Engineering process: gates with suites of their own, pinned dependencies,
  and AI coding agents held to hooks, gates and review
  ([`.github/`](../.github/), [`.claude/`](../.claude/)).
