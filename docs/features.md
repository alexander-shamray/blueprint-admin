# Features

What the console does, in one page. Each line names a capability and its
owner; [`README.md`](../README.md), *What it does today*, says how each screen
behaves and *Known limits* what it does not do yet. This page restates no
port, count or version.

## The workspace

- Pages built from widgets: the built-in ones and the operator's own, each
  editable, kept on the host and exportable (`SCREENS` in
  `src/Admin.Web/src/app/screens.ts`, `src/Admin.Host/Workspace/`).
- Work keeps running when its page is left, and the top bar shows it
  (`src/Admin.Host/Jobs/`).
- A command palette for pages, the scenario and a pasted correlation id
  (`src/Admin.Web/src/app/shared/command-palette/`).
- English and Russian (`src/Admin.Web/src/app/core/i18n/`).
- Loopback only, with an origin guard, a content security policy and framing
  protection (`src/Admin.Host/Security/`, the design's §8).

## Running the stack

- A workstation doctor before the stack starts
  (`src/Admin.Host/Stack/WorkstationDoctor.cs`).
- Compose services up and down, a destructive reset behind a typed
  confirmation, and the reference client's dev server
  (`src/Admin.Host/Compose/`, `ResetService` in `src/Admin.Host/Stack/`,
  `src/Admin.Host/Frontend/`).
- A load run, and a stepped stress run that names the service that gave up
  first
  (`src/Admin.Host/Stack/`).
- Game-day runbooks: cause a failure, watch its alert, undo it
  (`src/Admin.Host/Runbooks/`).

## Watching the platform

- Golden signals and outbox lanes per service, and the alert strip
  (`src/Admin.Host/Telemetry/`).
- Logs followed and filtered, and a trace that puts one correlation id's logs
  and spans on one timeline, naming saga steps (`src/Admin.Host/Trace/`).
- A platform map of services, routes and queues, and where they disagree
  (`src/Admin.Host/Platform/PlatformMap.cs`).
- The mail sink, read only, and an operator transcript of every command and
  request the host made, scrubbed and copyable as a script
  (`src/Admin.Host/Mail/`, `src/Admin.Host/Transcript/`).

## Exercising the platform

- Any gateway operation sent as anonymous, a realm user or a custom login,
  with drift from the recorded OpenAPI baseline (`src/Admin.Host/Api/`).
- The broker's queues, exchanges, bindings and permissions; dead letters
  replayed or discarded after a dry run; the BFF's projection repaired or
  rebuilt (`src/Admin.Host/Broker/`).
- Erasure requests raised and followed across their holders
  (`src/Admin.Host/Privacy/`).
- A scenario library of end-to-end scripts that stop at the first failed step,
  link each step to its trace and export a finished run as Markdown
  (`src/Admin.Web/src/app/features/scenario/`, `src/Admin.Host/Scenario/`).

## Adopters

- A manifest through which a product built on the platform adds its services,
  queues, routes, spans, processes and scenarios to the console
  (`AdopterManifest` and `StackServices` in `src/Admin.Host/Config/`).

## Assistant and MCP

- An assistant panel that explains each page and answers from read-only,
  redacted tools; off unless configured (`AssistantOptions`,
  `AdminReadTools` in `src/Admin.Host/Assistant/`).
- An MCP server over stdio that gives an agent the same read-only tools and
  changes nothing (`McpServer` in `src/Admin.Mcp/`).

## Without a platform

- FakePlatform answers every process and HTTP surface from fixtures, most of
  them scrubbed recordings (`FixtureRecordings` names which), with no Docker
  and no clones, and the Playwright smoke runs
  against it (`src/Admin.Host/Fakes/`, [`testing.md`](testing.md)).
