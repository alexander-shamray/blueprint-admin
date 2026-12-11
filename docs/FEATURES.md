# Features

`blueprint-admin` is a local operations console for
[`blueprint-backend`](https://github.com/alexander-shamray/blueprint-backend),
a microservices platform: one loopback-only page that starts, stops, observes
and exercises the whole stack, doing verbatim what the platform's
`run-locally.md` tells a developer to do by hand. Its screens are pages of
configurable widgets, an assistant answers questions about them, and an
external AI agent can ask the same read-only questions. Everything it does
also runs offline against recorded fakes. This file lists what it does;
[`TECH-STACK.md`](TECH-STACK.md) lists what it is built with,
[`README.md`](../README.md) owns how to run it and each screen's detail, and the
[design spec](superpowers/specs/2026-09-14-blueprint-admin-design.md)
owns why.

## Platform control

- **Stack lifecycle.** Compose services listed with their state and
  reachability; Up, Down, and a typed-confirmation `down -v` and Reset that
  run as one job with a readiness checklist and a countdown to its cap.
  [`Stack/`](../src/Admin.Host/Stack/), [`ComposeService`](../src/Admin.Host/Compose/ComposeService.cs),
  [`ResetService`](../src/Admin.Host/Stack/ResetService.cs)
- **One gate for everything that moves the stack.** Up, Down, reset,
  projection rebuild, game-day causes, the stress run and Scenario leases
  share a single claim, so two jobs can never interleave half-applied
  Compose commands. [`ComposeGate`](../src/Admin.Host/Compose/ComposeGate.cs)
- **Workstation doctor.** Before Up, it checks Docker, published ports and
  what holds them, the gateway's CORS origins, Node against the client's
  `.nvmrc`, Python and k6, both sibling clones against their last fetch,
  image age and the object store's provisioning.
  [`WorkstationDoctor`](../src/Admin.Host/Stack/WorkstationDoctor.cs)
- **Reference client supervision.** Starts and stops the sibling
  frontend's dev server with live output, refusing Start while its
  `node_modules` is missing or differs from its lockfile, since the console
  never runs `npm ci` there.
  [`FrontendSupervisor`](../src/Admin.Host/Frontend/FrontendSupervisor.cs),
  [`FrontendInstall`](../src/Admin.Host/Frontend/FrontendInstall.cs)
- **Load and stress runs.** The backend's k6 SLO run and its stepped stress
  run, executed block by block as written, drawn live as elapsed time and
  users, with the stress run's staircase, knee and first service to give up.
  [`LoadRunService`](../src/Admin.Host/Stack/LoadRunService.cs),
  [`StressRunService`](../src/Admin.Host/Stack/StressRunService.cs)
- **Crash-safe leases.** A Scenario that changes the stack holds a lease
  and restores it whatever happens; a host that died holding one, or
  holding a stopped BFF or a minted broker password, repairs it at the next
  start. [`ScenarioLeaseService`](../src/Admin.Host/Stack/ScenarioLeaseService.cs),
  [`LeaseReconciler`](../src/Admin.Host/Stack/LeaseReconciler.cs),
  [`RebuildReconciler`](../src/Admin.Host/Broker/RebuildReconciler.cs),
  [`DeadLetterPasswordReconciler`](../src/Admin.Host/Broker/DeadLetterPasswordReconciler.cs)
- **Runbooks and game day.** Lists the backend's runbooks from its own
  tool on every request, shows each alert's state beside the runbook text,
  and runs a runbook's cause and restore behind confirmations scaled to the
  damage. [`GameDayService`](../src/Admin.Host/Runbooks/GameDayService.cs)

## API exerciser and end-to-end scenarios

- **API page.** Every service's OpenAPI operations through the gateway,
  sent as anonymous, a realm user or custom credentials with a correlation
  id; status, headers and body come back exactly as the platform answered.
  [`RequestProxy`](../src/Admin.Host/Api/RequestProxy.cs),
  [`ApiCatalog`](../src/Admin.Host/Api/ApiCatalog.cs),
  [`TokenService`](../src/Admin.Host/Identity/TokenService.cs)
- **OpenAPI change detection.** Keeps a baseline per service and reports
  operations, response codes and schema fields added or removed since then.
  [`OpenApiChanges`](../src/Admin.Host/Api/OpenApiChanges.cs),
  [`OpenApiBaselines`](../src/Admin.Host/Api/OpenApiBaselines.cs)
- **Scenario runner.** A library of end-to-end scripts (happy path, cancel,
  declined payment, out of stock, carrier failures, saga timeouts, image
  upload) that drive the platform as a user and stop at the first step that
  does not succeed, each step linked to its trace.
  [`scenario-scripts spec`](superpowers/specs/2026-10-15-scenario-scripts.md),
  [`features/scenario/`](../src/Admin.Web/src/app/features/scenario/)
- **Saga strip.** Shows the order's state as the buyer sees it beside the
  saga's own, timing each transition and flagging a stall long before the
  backend's alert would. [Spec §5.13](superpowers/specs/2026-09-14-blueprint-admin-design.md)
- **Scenario export.** A finished run, with transcript, steps, correlation
  ids, trace timelines and queue depths, as one scrubbed Markdown document
  ready to paste into an issue. [`ExportEndpoints`](../src/Admin.Host/Scenario/ExportEndpoints.cs)
- **Adopter manifests.** A team that replaces the reference domain can
  declare its own services, queues, routes, processes and scenarios; the
  console validates the manifest and its Compose files against the
  platform's before merging them.
  [`AdopterManifest`](../src/Admin.Host/Config/AdopterManifest.cs),
  [`ComposeModelCheck`](../src/Admin.Host/Compose/ComposeModelCheck.cs)

## Messaging and data repair

- **Broker inspection.** Queues, exchanges, bindings and permissions read
  through `rabbitmqctl`, with error and skipped queues marked, each queue
  named with its consumer and a non-empty one linked to its runbook.
  [`BrokerService`](../src/Admin.Host/Broker/BrokerService.cs),
  [`PlatformQueues`](../src/Admin.Host/Broker/PlatformQueues.cs)
- **Dead-letter workbench.** Lists parked messages with fault, type and
  body; replay or discard always runs dry first, the real run needs a typed
  confirmation, and the broker account's password is minted per run and
  cleared after it. [`DeadLetterService`](../src/Admin.Host/Broker/DeadLetterService.cs)
- **Projection repair and rebuild.** Runs the BFF's outbox replay as a
  repair, or as a confirmed rebuild that stops the BFF, deletes its
  projection, replays and restarts it, journalled so a crash mid-way is
  recovered. [`ProjectionRebuildService`](../src/Admin.Host/Broker/ProjectionRebuildService.cs),
  [`RebuildJournal`](../src/Admin.Host/Broker/RebuildJournal.cs)
- **GDPR erasure tracking.** Raises an erasure request and shows each data
  holder's answer, its queue depth, and an overdue request's reissue.
  [`ErasureEndpoints`](../src/Admin.Host/Privacy/ErasureEndpoints.cs),
  [`ErasureHolders`](../src/Admin.Host/Privacy/ErasureHolders.cs)
- **Mail sink viewer.** Notifications' outgoing mail, filterable by
  correlation id and linked to its trace, with HTML bodies in a sandboxed,
  script-free frame. [`MailSinkClient`](../src/Admin.Host/Mail/MailSinkClient.cs)

## Observability

- **Golden signals and outbox health.** Per-service request rate, error
  share, latency and refusal counts, and each outbox lane's age and backlog,
  queried from Prometheus with the backend dashboards' own expressions.
  [`GoldenSignals`](../src/Admin.Host/Telemetry/GoldenSignals.cs),
  [`OutboxSignals`](../src/Admin.Host/Telemetry/OutboxSignals.cs)
- **Alert strip.** The rules Prometheus loaded, firing first, and the rules
  still waiting on a metric listed apart with what they lack.
  [`AlertStripService`](../src/Admin.Host/Telemetry/AlertStripService.cs),
  [`WaitingAlerts`](../src/Admin.Host/Telemetry/WaitingAlerts.cs)
- **Cross-service trace timeline.** Joins a correlation id's Loki lines and
  Tempo spans into one timeline that follows a request across the broker,
  names saga steps, links each row into Grafana Explore and ends with a
  snapshot of the queues it crossed; reloads show what changed.
  [`EventTraceService`](../src/Admin.Host/Trace/EventTraceService.cs),
  [`SpanRecogniser`](../src/Admin.Host/Trace/SpanRecogniser.cs),
  [`ExploreLink`](../src/Admin.Host/Trace/ExploreLink.cs)
- **Live logs.** Follow, service and text filters, and correlation-id
  highlighting. [`LogFollower`](../src/Admin.Host/Stack/LogFollower.cs)
- **Platform map.** Each service with the routes that reach it, the queues
  it consumes, their depth and rate of change, built from the host's tables
  and the broker's live reads, listing any disagreement between them.
  [`PlatformMap`](../src/Admin.Host/Platform/PlatformMap.cs)
- **Operator transcript.** Every command the host ran and every request it
  sent, as the shell line or `curl` a person would type, secrets scrubbed,
  copyable as one bash script.
  [`OperatorTranscript`](../src/Admin.Host/Transcript/OperatorTranscript.cs)

## Configurable workspace UI

- **Widget pages.** Every screen is a page of widgets on an editable grid:
  add, move, resize, configure, or build new pages; any widget can go on any
  page. Layouts are saved on the host, migrate forward when the console
  changes, and export or import as one document.
  [`workspace/`](../src/Admin.Web/src/app/workspace/),
  [`WorkspaceStore`](../src/Admin.Host/Workspace/WorkspaceStore.cs),
  [`WorkspaceMigrations`](../src/Admin.Host/Workspace/WorkspaceMigrations.cs)
- **Diagram widgets.** A live platform topology, a request sequence drawn
  from a trace, and a note that renders Markdown or a sanitised Mermaid
  diagram. [`widgets/`](../src/Admin.Web/src/app/workspace/widgets/)
- **Background work and live output.** Work a page starts keeps running
  when the page is left, the top bar says what is running, and job output
  streams live and picks up where it left off after a reconnect.
  [`JobStream`](../src/Admin.Host/Jobs/JobStream.cs),
  [`running-work.ts`](../src/Admin.Web/src/app/workspace/running-work.ts)
- **Command palette.** Ctrl+K to jump to a page, run a scenario or paste a
  correlation id straight into its trace.
  [`command-palette/`](../src/Admin.Web/src/app/shared/command-palette/)
- **Internationalisation and accessibility.** English and Russian through
  Angular's i18n, and job output exposed as a screen-reader log that
  announces only start and exit.
  [`src/locale/`](../src/Admin.Web/src/locale/)

## AI assistant and MCP server

- **In-console assistant.** Answers what a page is for and where to find
  something, opens it, and reports what the platform is doing now from the
  console's own read-only tools; replies render as elements, never raw HTML.
  [`AssistantRuntime`](../src/Admin.Host/Assistant/AssistantRuntime.cs),
  [`AdminReadTools`](../src/Admin.Host/Assistant/AdminReadTools.cs),
  [`assistant/`](../src/Admin.Web/src/app/assistant/)
- **Redaction before the model sees anything.** Every tool result passes
  the fixture scrubber's rules and then every secret the host knows, by
  exact value. [`AdminRedactor`](../src/Admin.Host/Assistant/AdminRedactor.cs)
- **Pluggable provider, off by default.** Anthropic's API through the
  backend's shared assistant packages, scripted answers under FakePlatform,
  or entirely off with no trace in the UI.
  [`AssistantOptions`](../src/Admin.Host/Assistant/AssistantOptions.cs),
  [`AnthropicProviderFactory`](../src/Admin.Host/Assistant/AnthropicProviderFactory.cs)
- **MCP server for external agents.** A stdio Model Context Protocol server
  that offers Claude Code or Claude Desktop the same read-only tools and the
  console's catalogue, talking only to a loopback host and admitting nothing
  the host's policy and redactor did not.
  [`McpServer`](../src/Admin.Mcp/McpServer.cs),
  [`ServerToolCalls`](../src/Admin.Host/Assistant/ServerToolCalls.cs)

## FakePlatform: offline mode

- **Full replay without Docker.** One flag swaps every process and HTTP
  surface — gateway, Keycloak, Grafana, broker, mail sink, object store,
  carrier, runbooks, load runs — for recordings, so the whole UI runs and
  is tested with no stack and no clones.
  [`Fakes/`](../src/Admin.Host/Fakes/),
  [`FakePlatformHandler`](../src/Admin.Host/Fakes/FakePlatformHandler.cs),
  [`FakeProcessRunner`](../src/Admin.Host/Fakes/FakeProcessRunner.cs)
- **Record and scrub.** A record mode captures the live platform's answers,
  scrubbed of tokens and passwords before they are written, so the fakes
  can be refreshed whenever the platform changes.
  [`RecordingHandler`](../src/Admin.Host/Fakes/RecordingHandler.cs),
  [`FixtureScrubber`](../src/Admin.Host/Fakes/FixtureScrubber.cs)
