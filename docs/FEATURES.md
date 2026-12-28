# Features

What the console does, in one page. Each line names a capability and links its
owner; [`README.md`](../README.md), *What it does today*, says how each screen
behaves and *Known limits* what it does not do yet, and
[`TECH-STACK.md`](TECH-STACK.md) what the console is built with. This page
restates no port, count or version.

## The workspace

- Pages built from widgets on an editable grid: the built-in ones and the
  operator's own, where any widget can go on any page
  ([`built-in-pages.ts`](../src/Admin.Web/src/app/workspace/built-in-pages.ts),
  [`workspace-grid.ts`](../src/Admin.Web/src/app/workspace/workspace-grid.ts)).
- The layout is kept on the host, migrated forward when the console changes,
  and exported or imported as one document
  ([`WorkspaceStore`](../src/Admin.Host/Workspace/WorkspaceStore.cs),
  [`WorkspaceMigrations`](../src/Admin.Host/Workspace/WorkspaceMigrations.cs)).
- Diagram widgets: the platform's topology drawn live, a request sequence drawn
  from a trace, and a note that holds Markdown or a sanitised Mermaid diagram
  ([`topology/`](../src/Admin.Web/src/app/workspace/widgets/topology/),
  [`sequence/`](../src/Admin.Web/src/app/workspace/widgets/sequence/),
  [`note/`](../src/Admin.Web/src/app/workspace/widgets/note/)).
- Work keeps running when its page is left, and the top bar shows it; job
  output streams live and, after a reconnect, resumes from the buffer the host
  keeps ([`running-work.ts`](../src/Admin.Web/src/app/workspace/running-work.ts),
  [`JobStream`](../src/Admin.Host/Jobs/JobStream.cs)).
- A command palette for pages, the scenario and a pasted correlation id
  ([`command-palette/`](../src/Admin.Web/src/app/shared/command-palette/)).
- English and Russian, and a light, dark or system theme
  ([`i18n/`](../src/Admin.Web/src/app/core/i18n/),
  [`theme-service.ts`](../src/Admin.Web/src/app/core/theme/theme-service.ts)).
- Job output is a log a screen reader reads on demand, with only a job's start
  and exit announced
  ([`output-pane.ts`](../src/Admin.Web/src/app/shared/output-pane/output-pane.ts)).
- Loopback only, with an origin guard, a content security policy and framing
  protection ([`Security/`](../src/Admin.Host/Security/), the
  [design's §8](superpowers/specs/2026-09-14-blueprint-admin-design.md#8-security-posture)).
- A closed list of reads answered to the operator's phone over Tailscale, and
  every other call refused there
  ([`PhoneAccess`](../src/Admin.Host/Security/PhoneAccess.cs)), on a page of its
  own: one column, two on a foldable opened, and no control
  that changes the platform. It installs as an app, and says since when what it
  shows stands once the connection is lost
  ([`phone-app.ts`](../src/Admin.Web/src/app/phone/phone-app.ts)).

## Running the stack

- A workstation doctor before the stack starts: the tools, the ports and the
  state of both sibling clones
  ([`WorkstationDoctor`](../src/Admin.Host/Stack/WorkstationDoctor.cs)).
- Compose services listed with their state, and brought up and down; a
  destructive reset sits behind a typed confirmation and runs as one job that
  waits until the stack is ready
  ([`ComposeService`](../src/Admin.Host/Compose/ComposeService.cs),
  [`ResetService`](../src/Admin.Host/Stack/ResetService.cs)).
- Whether the gateway and the services behind it, the image store and its edge,
  Keycloak, Grafana and the reference client answer, a refused connection told
  apart from a failed readiness check
  ([`PlatformProbe`](../src/Admin.Host/Stack/PlatformProbe.cs)).
- One gate for all that moves the stack: Up, Down, the reset, a projection
  rebuild, a game-day cause or restore, the stress run and a scenario's lease
  refuse to run over each other
  ([`ComposeGate`](../src/Admin.Host/Compose/ComposeGate.cs)).
- The reference client's dev server started and stopped with its output shown,
  and Start refused while its `node_modules` is missing or differs from its
  lockfile
  ([`FrontendSupervisor`](../src/Admin.Host/Frontend/FrontendSupervisor.cs),
  [`FrontendInstall`](../src/Admin.Host/Frontend/FrontendInstall.cs)).
- The reference client built for the Android emulator, and what its first run
  on a device would fail on; the emulator and the app are started by hand
  ([`FrontendSupervisor`](../src/Admin.Host/Frontend/FrontendSupervisor.cs),
  [`DeviceReads`](../src/Admin.Host/Frontend/DeviceReads.cs)).
- A load run, and a stepped stress run drawn as a staircase that names the knee
  and the service that gave up first
  ([`LoadRunService`](../src/Admin.Host/Stack/LoadRunService.cs),
  [`StressRunService`](../src/Admin.Host/Stack/StressRunService.cs)).
- Game-day runbooks, listed by the backend's own tool: read the text beside its
  alerts' state, cause a failure behind the confirmation the tool names, watch
  its alert, undo it
  ([`GameDayService`](../src/Admin.Host/Runbooks/GameDayService.cs),
  [`runbooks/`](../src/Admin.Web/src/app/features/runbooks/)).

## Watching the platform

- Golden signals per service and each outbox lane's backlog, by the backend
  dashboards' own queries
  ([`GoldenSignals`](../src/Admin.Host/Telemetry/GoldenSignals.cs),
  [`OutboxSignals`](../src/Admin.Host/Telemetry/OutboxSignals.cs)).
- An alert strip, firing first, with the rules that still wait for a metric
  listed apart ([`AlertStripService`](../src/Admin.Host/Telemetry/AlertStripService.cs),
  [`WaitingAlerts`](../src/Admin.Host/Telemetry/WaitingAlerts.cs)).
- Logs followed and filtered by service and text, with a correlation id
  highlighted ([`LogFollower`](../src/Admin.Host/Stack/LogFollower.cs),
  [`logs/`](../src/Admin.Web/src/app/features/logs/)).
- A trace that puts one correlation id's logs and spans on one timeline across
  the broker, names the saga's steps, links into Grafana Explore and ends with
  the queues it crossed
  ([`EventTraceService`](../src/Admin.Host/Trace/EventTraceService.cs),
  [`SpanRecogniser`](../src/Admin.Host/Trace/SpanRecogniser.cs),
  [`ExploreLink`](../src/Admin.Host/Trace/ExploreLink.cs)).
- A reloaded trace says what arrived or left since the last read
  ([`trace-history.ts`](../src/Admin.Web/src/app/features/trace/trace-history.ts)).
- A platform map of services, routes and queues, with each queue's depth and
  its rate of change, and where the tables and the broker disagree
  ([`PlatformMapService`](../src/Admin.Host/Platform/PlatformMap.cs),
  [`map-feed.ts`](../src/Admin.Web/src/app/features/map/map-feed.ts)).
- The mail sink, read only, filtered by correlation id and linked to its trace,
  with an HTML message in a frame that runs no script
  ([`MailSinkClient`](../src/Admin.Host/Mail/MailSinkClient.cs),
  [`mail/`](../src/Admin.Web/src/app/features/mail/)).
- An operator transcript of the commands the host ran and the requests it
  proxied, scrubbed and copyable as one script
  ([`OperatorTranscript`](../src/Admin.Host/Transcript/OperatorTranscript.cs)).

## Exercising the platform

- Any gateway operation in the catalogue sent as anonymous, a realm user or a
  custom login, with a correlation id, and the answer shown as the platform
  gave it ([`ApiCatalog`](../src/Admin.Host/Api/ApiCatalog.cs),
  [`RequestProxy`](../src/Admin.Host/Api/RequestProxy.cs),
  [`TokenService`](../src/Admin.Host/Identity/TokenService.cs)).
- OpenAPI change detection: the operations, response codes and schema fields
  added or removed since the baseline kept for each service
  ([`OpenApiChanges`](../src/Admin.Host/Api/OpenApiChanges.cs),
  [`OpenApiBaselines`](../src/Admin.Host/Api/OpenApiBaselines.cs)).
- The broker's queues, exchanges, bindings and permissions, each queue named
  with its consumer, and a parked one marked; one of the platform's that holds
  a message is linked to its runbook
  ([`BrokerService`](../src/Admin.Host/Broker/BrokerService.cs),
  [`PlatformQueues`](../src/Admin.Host/Broker/PlatformQueues.cs)).
- A dead-letter workbench: parked messages with their fault and body, replayed
  or discarded only after a dry run and a typed confirmation, under a broker
  password minted for the run and cleared after it
  ([`DeadLetterService`](../src/Admin.Host/Broker/DeadLetterService.cs)).
- The BFF's order projection repaired, or rebuilt behind a typed confirmation;
  a host that dies while the rebuild has the BFF stopped starts it again at the
  next start
  ([`ProjectionRebuildService`](../src/Admin.Host/Broker/ProjectionRebuildService.cs),
  [`RebuildReconciler`](../src/Admin.Host/Broker/RebuildReconciler.cs)).
- Erasure requests raised and followed across their holders, and an overdue one
  issued again ([`ErasureHolders`](../src/Admin.Host/Privacy/ErasureHolders.cs),
  [`erasure/`](../src/Admin.Web/src/app/features/erasure/)).
- A scenario library of end-to-end scripts, from the happy path to failures
  caused on purpose, that stop at the first failed step and link each step sent
  under a correlation id to its trace
  ([`scenario-run.ts`](../src/Admin.Web/src/app/features/scenario/scenario-run.ts),
  the [scripts' spec](superpowers/specs/2026-10-15-scenario-scripts.md)).
- A saga strip beside the steps: the order as the buyer sees it against the
  saga's own state, each transition timed and a stall marked
  ([`scenario-saga.ts`](../src/Admin.Web/src/app/features/scenario/scenario-saga.ts)).
- A finished run exported as one scrubbed Markdown document, with its
  transcript, steps, traces and queue depths
  ([`scenario-export.ts`](../src/Admin.Web/src/app/features/scenario/scenario-export.ts),
  [`ExportEndpoints`](../src/Admin.Host/Scenario/ExportEndpoints.cs)).
- A scenario that changes the stack holds a lease with a deadline, journalled
  before the change, so a crash in the middle is undone at the next host start
  ([`ScenarioLeaseService`](../src/Admin.Host/Stack/ScenarioLeaseService.cs),
  [`LeaseReconciler`](../src/Admin.Host/Stack/LeaseReconciler.cs)).

## Adopters

- A manifest through which a product built on the platform adds its services,
  queues, routes, spans, processes and scenarios to the console; it is refused
  whole when a check of its tables or its Compose files fails, and a scenario
  that fails its own checks is refused alone
  ([`AdopterManifest`](../src/Admin.Host/Config/AdopterManifest.cs),
  [`StackServices`](../src/Admin.Host/Config/StackServices.cs),
  [`ComposeModelCheck`](../src/Admin.Host/Compose/ComposeModelCheck.cs)).

## Assistant and MCP

- An assistant panel that explains each page, opens the one asked for and
  answers from read-only tools; a reply is drawn as elements, never as HTML
  ([`AssistantRuntime`](../src/Admin.Host/Assistant/AssistantRuntime.cs),
  [`AdminReadTools`](../src/Admin.Host/Assistant/AdminReadTools.cs),
  [`assistant/`](../src/Admin.Web/src/app/assistant/)).
- Off unless a provider is configured: Anthropic's API, or scripted answers,
  which are the default under FakePlatform
  ([`AssistantOptions`](../src/Admin.Host/Assistant/AssistantOptions.cs)).
- Redaction before a model sees a result: the fixture scrubber's rules, and
  the secrets the host holds by exact value, all but a password the realm
  export already publishes
  ([`AdminRedactor`](../src/Admin.Host/Assistant/AdminRedactor.cs)).
- An MCP server over stdio that gives an external agent the same read-only
  tools and the console's catalogue, talks to a loopback host alone and changes
  nothing ([`McpServer`](../src/Admin.Mcp/McpServer.cs),
  [`Program.cs`](../src/Admin.Mcp/Program.cs),
  [`ServerToolCalls`](../src/Admin.Host/Assistant/ServerToolCalls.cs)).

## Without a platform

- FakePlatform answers every process and HTTP surface from fixtures, most of
  them scrubbed recordings, with no Docker and no clones, and the Playwright
  smoke runs against it ([`Fakes/`](../src/Admin.Host/Fakes/),
  [`FixtureRecordings`](../src/Admin.Host/Fakes/FixtureRecordings.cs) names
  which are recorded, [`testing.md`](testing.md)).
- A record-and-scrub mode that writes the live platform's answers over the
  recorded fixtures, each scrubbed of tokens and passwords first
  ([`RecordingHandler`](../src/Admin.Host/Fakes/RecordingHandler.cs),
  [`RecordingProcessRunner`](../src/Admin.Host/Fakes/RecordingProcessRunner.cs),
  [`FixtureScrubber`](../src/Admin.Host/Fakes/FixtureScrubber.cs)).
