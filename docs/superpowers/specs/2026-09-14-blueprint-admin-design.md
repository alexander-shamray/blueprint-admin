# Blueprint admin — design

**A local admin console for `blueprint-backend`: one page that runs, stops,
observes and exercises the platform, doing verbatim what `run-locally.md` says
a developer does by hand.**

| | |
|---|---|
| **Status** | Approved design, 2026-09-14. Implementation plan follows. |
| **Backend** | `alexander-shamray/blueprint-backend`, checked out beside this repository at `../blueprint-backend` |
| **Frontend** | `alexander-shamray/blueprint-frontend`, checked out beside this repository at `../blueprint-frontend` |
| **Toolkit** | .NET 10 / C# 14 minimal API host; Angular 22 standalone SPA; xunit, Vitest, Playwright |
| **Runs on** | The developer's workstation, loopback only. Never deployed, never multi-user |
| **Prerequisites** | Docker Desktop, Node 22.22 or newer, .NET 10 SDK, both sibling clones, and `GITHUB_PACKAGES_TOKEN` set to a classic personal access token with `read:packages` and no other scope: the assistant's core and its browser client are packages on GitHub Packages, which asks for one even for a public package (`nuget.config`, `src/Admin.Web/.npmrc`), and every build, script and agent the shell starts inherits the variable. `gh auth token` would do, after `gh auth refresh -s read:packages`, but it is the CLI login's own token, with `repo` and often `workflow` beside it |

## 1. Purpose

`run-locally.md` (kept at the workspace root beside the three clones) lists
what a developer does to bring the platform up and prove it works: start the
Compose stack, start the client, mint a token, call the APIs in a particular
order, inspect the broker, join logs and traces by correlation id, tear down.
Every step is a shell command or a browser tab, and the order matters because
Ordering prices from a projection that the broker fills asynchronously.

This repository is that document as a web console. Its one job is to make each
of those operations a click, and to show the developer what the platform did
in response, across services. It does not replace Grafana, Keycloak's console
or the reference client; it links to them where they are better.

Three properties follow, and each design choice below is argued against them:

1. **The console runs the platform's own commands.** Starting the backend is
   `docker compose -f deploy/compose/docker-compose.yml up -d --wait`, in the
   backend clone, with its output shown: Compose asked to report as JSON, and
   the images it pulls and the containers it brings up or takes down shown as
   tables above the rest, and a job that runs several steps as a strip of them
   (§5.3). Nothing is
   reimplemented that the Compose files or `package.json` already own.
2. **Nothing is invented that the backend owns.** Routes come from the
   gateway's configuration and the services' OpenAPI documents; permission
   names, status codes and error bodies pass through untouched. Where the
   console must hard-code a platform fact it cites the owner by file and
   symbol.
3. **Every operation leaves a trail that can be followed.** A call made from
   the console carries a correlation id, and the console can show what that id
   produced in logs, traces and the broker.

## 2. What the console operates

Owners, for the citation rule in §1: the Compose model is
`blueprint-backend/deploy/compose/` (index `docker-compose.yml`, baseline
`infrastructure.yml`, one file per unit under `services/`); the gateway's
routes are `Gateway.Api/appsettings.json`; health endpoints are mapped by
`Common.Web.HealthCheckExtensions`; the correlation header is
`Common.Web.CorrelationIdExtensions.Header`; the realm and its users are
`deploy/compose/keycloak/`; the client's port is `blueprint-frontend/angular.json`.

The console operates the platform these sections list, and nothing else
unless an adopter's manifest is loaded
(`2026-12-09-adopter-manifest-design.md`, "the manifest note"; built, as
its status line says). Where `Admin:ServiceManifest` names a
manifest that passes that note's §5, the services, queues, gateway routes and
span labels it adds join the tables below and their owners in code, after the
platform's rows (the span labels after its labelled rows, that note's §6) and
never in their place, and the processes it names are read on the Scenario
screen beside the saga (§5.13): each such service is listed and mapped, each with a URL
probed and proxied, every URL it adds is loopback, and none of them
is started or stopped by a command of its own, since the manifest adds no
command to §2.1: the Compose files it names join the `-f` list of every
Compose line the host builds after the platform's file (that note's §4.5),
the one part of a command line it changes, so Compose's model holds their
containers; the load and stress runs' blocks run as written and take none.
Absent or refused, the console is the platform's alone.
Each manifest row cites its owner in the adopter's stack, as property 2 of §1
asks of a platform fact.

### 2.1 Processes

| Operation | Command, in which clone |
|---|---|
| Start backend | `docker compose -f deploy/compose/docker-compose.yml --progress json up -d --wait`, backend (the document's line, with Compose's output as JSON for the pull progress, §5.3) |
| Stop backend | `docker compose -f deploy/compose/docker-compose.yml down`, backend |
| Stop and wipe | `... down -v`, backend. Destroys databases and broker state |
| Backend status | `... ps --format json`, backend |
| Backend logs | `... logs -f [service...]`, backend |
| Broker inspection | `... exec rabbitmq rabbitmqctl list_queues name messages --formatter json` and the `list_exchanges name type`, `list_bindings source_name source_kind destination_name destination_kind routing_key`, `list_permissions` forms, backend |
| Stop and start the BFF | `... stop web-bff` and `... start web-bff`, backend; only around a projection rebuild |
| Repair the BFF projection | `dotnet run --project tools/bff-replay`, backend, with the connections `run-locally.md` sets as `$env:` lines |
| Rebuild the BFF projection | `dotnet run --project tools/bff-replay -- --reset`, backend, between the stop and the start above. Deletes the projection |
| Give the dead-letter operator a password, and take it away | `<password> \| ... exec -T rabbitmq rabbitmqctl change_password dead-letter-operator`, the password on stdin, and `... clear_password dead-letter-operator`, backend; around every dead-letter run, with a password minted for that run, and the clear once more at each host start |
| Read a parked queue | `py -3.12 tools/dead-letters/dead_letters.py inspect <queue> --limit 20 --json`, backend, with the password in `DEAD_LETTERS_PASSWORD` |
| Replay or discard a dead letter | `py -3.12 tools/dead-letters/dead_letters.py replay\|discard <queue> --message-id <id>`, backend; a dry run, and with `--execute --record <file> --audit-log <file>` the real run, which takes each message off the queue |
| Start frontend | `npm start` (`ng serve`, port 5173), frontend |
| Stop frontend | kill the `npm start` process tree |
| Build the client for the emulator | `npm run emulator:android` (`ng build --configuration android && cap sync android`), frontend; `run-locally.md` step 4 |
| Read the device lane | three reads from `run-locally.md` step 4, each run as written through PowerShell: `adb.exe devices`, a `curl.exe` CORS preflight to the gateway, and the running realm's `mobile-app` redirects through Keycloak's admin API. None changes anything |
| Stop and restore Inventory for a Scenario | `... stop inventory-api`, and `... up -d --no-deps inventory-api` to restore it, backend; only for a script whose cause `run-locally.md` gives as stopping it (§5.3, *Scenario service control*) |
| Load run | `run-locally.md`'s "Load run (k6)" blocks, each run whole through PowerShell, backend: the k6 read, Prometheus through Grafana, the `slo-run` client made if missing, its token, a product and its restock, then `k6 run ... deploy/observability/slo/slo.js` (§5.3) |
| Stress run | `run-locally.md`'s "Stress run (k6)" blocks, each run whole through PowerShell, backend: the k6 read, the full-stack `up -d --build --wait` with `docker-compose.stress.yml` added, the document's idle minute, Prometheus through Grafana, then the block that starts `sample.mjs`, `k6 run ... deploy/observability/stress/stress.js` and `summarise.mjs`; the way back is the section's last block, the Stack's own `up -d --wait` (§5.3) |
| Shorten the saga's waits for a Scenario | `docker compose -f deploy/compose/docker-compose.yml -f deploy/compose/docker-compose.short-timeouts.yml up -d --no-deps ordering-api`, backend (ADR-128), and the same without the second file to restore it; only for a script whose cause is one of those waits (§5.3) |

`npm ci` is not a console operation. It is a prerequisite and the console
reports its absence (no `node_modules`) or its staleness (a `node_modules`
whose installed versions differ from `package-lock.json`, which `ng serve`
meets as dozens of compile errors that read as a broken frontend `main`)
rather than running it.

### 2.2 HTTP surfaces on the workstation

| Piece | URL | Used for |
|---|---|---|
| Gateway | `http://localhost:5000` | every API call the console proxies; `/health/ready` |
| Catalog API | `http://localhost:5102` | `/openapi/v1.json` (token required); `/health/ready` |
| Ordering API | `http://localhost:5101` | `/openapi/v1.json` (token required); `/health/ready` |
| Web BFF | `http://localhost:5200` | `/health/ready` |
| Inventory API | `http://localhost:5103` | `/openapi/v1.json` (token required); `/health/ready` |
| Payments API | `http://localhost:5104` | `/openapi/v1.json` (token required); `/health/ready` |
| Privacy API | `http://localhost:5105` | `/openapi/v1.json` (token required); `/health/ready`; its erasure requests are reached through the gateway (§2.3) |
| Receipts API | `http://localhost:5110` | `/openapi/v1.json` (token required); `/health/ready`; a receipt is read through the gateway (§2.3) |
| Exchange API | `http://localhost:5114` | `/openapi/v1.json` (token required); `/health/ready`; its flows, refusals and sale documents are reached through the gateway (§2.3) |
| Payment simulator | `http://localhost:5190` | `/__admin/requests`, what Payments asked the provider; a decline is caused by the order's amount |
| Carrier simulator | `http://localhost:5191` | `/__admin/requests`, what Shipping asked the carrier; Shipping is a worker with no API, so this is its only by-hand view |
| Mail sink | `http://localhost:8025` | Mailpit's API, `GET` alone: the message list, one message's headers and the message itself (§5.12); not a surface of the proxy (§8) |
| Object store | `http://127.0.0.1:8333` | `GET /status`, the readiness the Compose healthcheck asks; the one pre-signed `PUT` of a product image, which the host sends (§5.7) and the proxy cannot (ADR-106) |
| Image edge | `http://127.0.0.1:9000` | `GET /healthz`; a published image read back at `/products/{seller}/{file}`, anonymous, `GET` and `HEAD` only, served with `nosniff` (§10.8) |
| Keycloak | `http://localhost:8080` | password grant on realm `commerce`, client `web-app` |
| Grafana | `http://localhost:3000` | `GET /api/datasources`, then the datasource proxy for Tempo, Loki and Prometheus (§5.8) |
| Reference client | `http://localhost:5173` | a link, and the port the gateway's CORS admits |

The Grafana container is the `grafana/otel-lgtm` bundle, which enables
anonymous admin access and provisions Tempo, Loki and Prometheus datasources.
The console reaches all three through Grafana's query API, so no port is added
to the backend's Compose files. The RabbitMQ management UI on 15672 has no
login, which is why broker inspection goes through `rabbitmqctl`.

### 2.3 Routes the gateway exposes

`GatewayRoutes.Routes` in `src/Admin.Host/Api/GatewayRoutes.cs` gives the edge
policy of every method and path the gateway routes, a narrower route with the
same policy falling under its prefix's row, and the drift gate holds it to the
gateway's own configuration both ways. The segment after `/api/v1/` names the
service a route reaches, and `/bff/` reaches the Web BFF. An operation a
service's document lists that no row admits is shown with the policy
`no gateway route`, as Payments' provider notification is: its provider calls
it, and the gateway forwards nothing to it.

The gateway strips `/api` or `/bff` before forwarding. Catalog, Ordering,
Inventory, Payments, Privacy, Receipts and Exchange publish OpenAPI; the gateway
and BFF do not. The console's operation tree is therefore six of those documents
rebased onto the gateway prefix and Receipts's, whose recorded document lists no
operation yet, plus a curated list for the BFF's
`POST /bff/v1/checkout/quote` and its buyer order reads
(`GET /bff/v1/orders`, `GET /bff/v1/orders/{id}`), its product-image upload
(`POST /bff/v1/product-images`) and saved address (`GET` and `PUT
/bff/v1/saved-address`), a stored image read through the edge, every host's
`/health/ready` and the payment and carrier simulators' request logs, plus a
free-form request form for anything else.

### 2.4 Identities

| User | Password | Holds |
|---|---|---|
| `demo` | `demo` | `catalog:write`, `catalog:admin`, `orders:write`, `orders:cancel`, `inventory:admin`, `payments:admin`, `orders:saga-read`, `orders:list`, `orders:fulfil`, `exchange:admin` |
| `browser` | `browser` | nothing |
| `privacy` | `privacy` | `privacy:erase` and nothing else; a login of its own because the role destroys a customer's records and `demo` stays without it. The Erasure screen sends as it |
| anonymous | — | the catalog GET route only |

Access tokens live 300 seconds (`accessTokenLifespan` in the realm export).
The console re-mints on expiry rather than refreshing.

## 3. Approach

**Chosen: a shell-out host.** A .NET process on the workstation runs the
commands in §2.1 as child processes with the two clones as working
directories, and speaks plain HTTP to the surfaces in §2.2. A browser SPA in
front of it is the console. This is the approach because it honours §1.1 by
construction: the console cannot drift from `run-locally.md` when it runs the
same lines.

**Rejected: the Docker Engine API.** Structured container events and log
streams without a CLI, but Compose `up`/`down` and `npm start` still need a
shell, so it is two mechanisms for one job, with Windows named-pipe handling
on top.

**Rejected: a Compose overlay that containerises the console.** It cannot run
the client's `npm start` on the host, it couples this repository to the
backend's Compose tree, and mounting the Docker socket into a container that
holds admin credentials is the wrong default for a tool that exists to be
safe to leave running.

**Why a host at all.** A browser page cannot spawn processes, and the
gateway's CORS admits only origin 5173, so even the API calls need a server
in the middle. Once one exists, everything routes through it and the SPA has
a single origin to talk to.

## 4. Repository shape

```
blueprint-admin/
  README.md                        what this is, how to run it, the ports
  CLAUDE.md                        primer: what the repo is, where things are, how to act here
  run-locally.md                   NOT here; the workspace copy is the source and §2 cites it
  global.json                      .NET SDK pin, same version as the backend
  Directory.Build.props            analyser policy and warnings-as-errors, copied from the backend
  Directory.Packages.props         central package versions, the backend's assistant packages among them
  nuget.config                     nuget.org, and GitHub Packages for the assistant's core (AI assistant note §13)
  .editorconfig, .gitattributes    CRLF for .cs, LF for everything else, as the siblings do
  BlueprintAdmin.slnx
  src/Admin.Host/                  the .NET 10 minimal API host (§5)
  src/Admin.Web/                   the Angular 22 SPA (§6); its build lands in Admin.Host/wwwroot
  tests/Admin.Host.Tests/          xunit
  .github/workflows/ci.yml         dotnet build and test; npm ci, lint, test, build
  docs/superpowers/specs/          this document
  docs/FEATURES.md                 what the console does, each line linking its owner
  docs/TECH-STACK.md               what it is built with, likewise
```

Ports: the host listens on `http://127.0.0.1:5300`. In development the SPA's
dev server listens on `http://127.0.0.1:5301` and proxies `/api` to 5300. A
published build serves the SPA from the host's `wwwroot`, so the console is
one URL. Neither port is used by the platform.

The host is a single project. Its modules (§5) are namespaces with one
public service each and an interface where a test needs a fake; they are not
separate assemblies until one of them has a second consumer. The assistant's
core is the one that has: the backend's BFF is to host it too, so it is a
library of its own from the start (AI assistant note §13).

## 5. The host

### 5.1 Config

`AdminOptions`, bound from `appsettings.json` and environment variables with
the `BLUEPRINT_` prefix:

| Key | Default | Meaning |
|---|---|---|
| `BackendDir` | `../blueprint-backend` | the backend clone; resolved against the repo root |
| `FrontendDir` | `../blueprint-frontend` | the client clone |
| `ComposeFile` | `deploy/compose/docker-compose.yml` | relative to `BackendDir` |
| `ServiceManifest` | empty | an adopter's service manifest (adopter manifest design §3), resolved as `BackendDir` is; empty is none |
| `GatewayUrl`, `CatalogUrl`, `OrderingUrl`, `BffUrl`, `KeycloakUrl`, `GrafanaUrl`, `ClientUrl` | the §2.2 values | the workstation surfaces |
| `Realm`, `ClientId` | `commerce`, `web-app` | the password-grant target |
| `Users` | `demo`/`demo`, `browser`/`browser` | the realm user table shown in the identity picker |
| `FakePlatform` | `false` | swap every process and HTTP dependency for recorded fakes (§9) |
| `Record`, `RecordDir` | `false`, `src/Admin.Host/Fakes/fixtures` | write the fixtures from the live platform's answers, scrubbed (§10); the directory resolves against this checkout |

Startup validates that both directories exist and contain what they should
(the Compose file; `package.json`) and refuses to start otherwise, naming the
key to fix. It refuses `Record` together with `FakePlatform`, whose answers
are the fixtures, and a `RecordDir` that does not exist. A `ServiceManifest`
that fails a check of the adopter manifest design §5 does not stop it: the
host logs the path and every failure and runs on the platform's rows alone.
Against a stack, a manifest naming Compose files is read by Compose before the
first request is served (that note's §5.7).

The platform's services are one list, `PlatformServices.All`
(`src/Admin.Host/Config/PlatformServices.cs`): per service its name, Compose
service, URL selector, whether it serves an OpenAPI document, its gateway
route prefix (§2.3) and the backend namespace its queues live under (§5.5),
and the `service.name` the span table (§5.9) reads where it needs one. The
proxy's allow-list, the readiness probe, the health operations, the API
catalogue (§5.7), the platform map (§5.15), the stress run's unpublished
rows, the names on `ps` rows and the assistant's platform reads enumerate it
through `StackServices` (`src/Admin.Host/Config/StackServices.cs`), which
puts a loaded manifest's services after it; the fakes' OpenAPI documents and
recordings take its `Platform`, the platform's rows alone, and the drift
gates enumerate the list itself (the fakes' workstation recordings and the
Scenario lease's Compose names still name services by hand).
`StackServicesReadersTests` fails for any other host C# that names the list,
outside its owner, the merge and the manifest's load checks, so a new host
reader cannot skip a manifest silently; the SPA's topology widget names a
manifest service's Compose service by its `ps` row's name, keeping its own
copy of the platform's for the rest. Adding a service is one record
plus its fixtures, and `PlatformServiceDriftTests` fails for a record whose
gateway prefix or queues the other tables do not carry.

One setting is not in the table, because `AdminOptions` must not be able to
carry it: the phone's host name, which `PhoneAccess` reads from the
environment alone (§8).

### 5.2 ProcessRunner and Jobs

`ProcessRunner.Start(command, args, cwd)` launches a child process, reads
stdout and stderr line by line into a `Job`, and returns it. A `Job` has an
id, the command line, `Running`/`Exited` state, the exit code, a bounded ring
buffer of the last 2000 lines with a monotonic sequence number, and a
broadcast channel that live subscribers read from. A read whose output is
parsed whole, and is longer than that, names a larger buffer in its
`ProcessSpec.OutputCapacity`: the Compose model's `config` read does. A job
that runs Compose with
`--progress json` also keeps the last line of each resource it names (a layer,
an image, a container), and a subscriber that replays from the start receives
those that have left the ring first, so a page opened late into a long pull
still sees every image. A job that runs several steps under one (the load and
stress runs, Reset, the projection rebuild) names them in `ProcessSpec.Steps`,
and its stream sends them as a `steps` event before its first line. The reads
that are not the stream (`GET /api/jobs/{id}`, the assistant's log read, and so
the MCP route's) return Compose's JSON lines in the plain form Compose wrote
before the flag. `Stop(jobId)` kills the
process tree: on Windows each started process is assigned to its own Job
Object (kill-on-close), and Stop terminates the job, reaching orphaned
descendants that a parent-link walk would miss; elsewhere, and as the Windows
fallback when assignment fails, it is `Process.Kill(entireProcessTree: true)`.
Stop waits at most 10 s after the kill, then marks the job exited -1 and logs,
so a stop never hangs. These commands end even when nobody stops them: Up,
Down, a service's stop and start, the projection rebuild's tool, the
dead-letter tool and a game-day half each carry a cap, owned beside the
command (`ComposeService.UpCap`, `ComposeService.CommandCap`,
`ProjectionRebuildService.ReplayCap`, `DeadLetterService.ToolCap`,
`GameDayService.Cap`), past which `JobCap` writes that it did not finish and
stops it, so a hung child cannot hold its job, or the `ComposeGate` claim
(§5.3) that job keeps, until the host restarts. The load run's and the stress
run's steps carry no cap: each run has a Stop that ends its current step.
Bare command names resolve through PATH/PATHEXT on
Windows (`npm` is `npm.cmd`). The operating system is known only inside
`src/Admin.Host/Jobs/` (`ProcessRunner.cs`, `WindowsJobObject.cs`,
`ExecutableResolver.cs`), which is the reason `ng serve` can be stopped at all
on Windows.

Jobs are kept in memory for the life of the host, `Exited` jobs are trimmed
past the last 50. `up` and `down` are one-shot jobs kept the same way, so that
their output is visible the same way. `ps` and the `exec` reads are jobs too —
bounded, stoppable and killed at shutdown like any other — but the registry
does not keep them (`ProcessSpec.Listed`): their output reaches a screen only
as the view the caller parses, and kept, the Stack screen's `ps` poll alone
would push an exited `npm start`, and the output that says why it died, past
`JobRegistry.KeepExited` within minutes. An `exec` the operator caused rather
than a screen polled, a dead-letter run's password set and clear (§5.5),
is kept (`ComposeService.ExecListedAsync`).

### 5.3 Compose

`ComposeService` builds every command from `AdminOptions` and runs it through
`ProcessRunner` in `BackendDir`:

- `Up()`: `--progress json up -d --wait`. Returns the job. The flag changes how
  Compose reports, not what it does, as `ps --format json` does, so the line is
  still run-locally.md's (`RunLocallyCommandsDriftTests` lets the host add a
  flag). It is what names the image each layer belongs to and the layer's size,
  which the plain output leaves out: the output pane reads it into one row per
  image pulled (`PullTracker`) and writes the rest back as Compose's plain lines.
  The same pane reads the `Container <name>  <Verb>` lines, plain or JSON, into
  a second table (`ComposeTracker`): one row per container with its latest verb
  as a state, the seconds from its first line to its settled one, and a summary
  "N of M settled". A Down reads the same table the other way (Stopping to
  Removed); a Reset's Up, a stress run's Up and a recreate show it inside their
  job; a container that exited (a migrator, an init job) is settled, and one whose
  line says `Error` is failed. A line the table is made of leaves the log behind
  one "Show the lines behind the tables" toggle; `Volume` and `Network` lines and
  any line the readers do not recognise stay in the log. The Stack controls tile
  keeps only its "N of M services settled" count: the list is the Job output's.
- A job with `ProcessSpec.Steps` shows a strip above its log (`StepTracker`):
  every step pending, running, done, failed or not run, each started by its marker
  line, `== <step>` or a `$ <command line>` that contains the step's name, with
  the seconds it took and, for a failed one, the line the job wrote when it
  failed. A failed step is not always where the job stopped: the projection
  rebuild starts the BFF again after a failed replay, so a later step can be
  done after it. Reset writes `== readiness` for its last step, which has no
  command; the stress run's last step is the summary it copies in. Nothing is
  shown that the job does not print: the steps are the host's names for what it
  runs, and a step the job never reaches is "not run".
- A k6 run's per-second lines become a bar above the log (`K6Tracker`): the
  latest `running (…), n/max VUs, … complete and … interrupted iterations` line
  gives the elapsed time, the users against the most and the iterations, and the
  scenarios' bars under it leave the log behind the same toggle. The length of the
  run is shown only where exactly one scenario prints it (the stress run's
  `journey`); the load run's scenarios start at offsets k6 does not print, so it
  shows elapsed time and users and no percentage. For the stress run the bar also
  draws the staircase the host has counted (`StressProgress`, §5.3): a ramp and a
  hold per step reached, the one k6 is in marked. The staircase is the backend's
  and can change, so no step that k6 has not reached is drawn; the Job output
  reads the host's count (`GET /stack`) only once its job has printed a k6 line.
- Reset's readiness wait is a checklist (`ReadinessTracker`) with a countdown. The
  host writes the cap into the wait's marker line, `== readiness: up to <n> s`
  (`ResetService.ReadinessCap`), so the SPA restates no value. Unless the first
  probe finds every surface up, the host then writes every surface it judges
  once, `surfaces: a, b, c`, which the checklist lists, the ones already up
  included; a surface is ticked when a poll's `waiting for:` no longer names it,
  all are ticked on `ready:` and the named ones marked failed on
  `not ready after`. The surface list and the polls leave the log behind the
  toggle; the marker and the verdict stay in it. The count starts at the marker's own host time, so a pane
  re-attached after a page change counts from the same moment.
- `Down(wipeVolumes)`: `down` or `down -v`. The endpoint requires
  `confirm: "down -v"` in the body when `wipeVolumes` is true.
- `Ps()`: `ps --format json`, parsed into `ServiceStatus { Service, State,
  Health, PublishedPorts }`. A `docker` that is not on `PATH` or a daemon that
  is not running yields an `Unreachable` result carrying the last stderr line,
  not an exception.
- `FollowLogs(services)`: `logs -f --tail 200 [services]`, a long-running job.
- `Exec(service, args)`: `exec -T service args`, a one-shot job whose stdout
  the caller parses; like `Ps()`, a job the registry does not keep (§5.2).
- `Config()` and `Images()`: `config --format json` and
  `images --format json`, read the same way, for the workstation doctor.

`WorkstationDoctor` reads the workstation before Up, so a failure Compose
would report late is named first. Every read is a line of `run-locally.md`'s
step 0, run as written, `config` and `images` with a loaded manifest's Compose
files in their `-f` list (adopter manifest design §4.5), and bounded to 30 s
like `ps` (the Frontend install row below is the one exception: two files the
host reads itself); none changes anything, none leaves the machine, and none
fetches, so a clone is judged against its last fetch. Each row is ok, a
problem, or could-not-tell where the row cannot be judged — a read that did
not answer, or nothing yet to compare — never a guess. Docker, Node or Python
not answering is a problem rather than could-not-tell, because that silence is
itself what Up (or the dead-letter workbench, for Python) will meet:

- Docker: `docker info` answers.
- Ports: the published ports of the resolved Compose model, against every
  listener and its process (a PowerShell line). A port held by anything but
  Docker's own process is one Up cannot publish.
- Gateway CORS: the gateway's resolved `Cors__Origins__*` admit the client
  origin `ClientUrl` names. Read and reported, never fixed from here.
- Node: `node --version` against the frontend clone's `.nvmrc`.
- Python: `py -3.12 --version` answers `Python 3.12.x`. The stack runs without
  it; the Broker screen's dead-letter workbench (§5.5) runs its tool under
  that same `py -3.12`, so a `py` that does not start, or answers another
  version, is a problem before the first Open on a parked queue meets it.
- k6: the step's k6 read answers with a version. The stack runs without it;
  the load run (below) does not. The read installs nothing and, when k6 is
  missing, says so and names the install, so its own line is the problem's
  detail. It is a PowerShell read, so a PowerShell that did not answer cannot
  tell.
- Each clone: on `main`, and not behind its upstream as last fetched.
- Frontend install (#369): the frontend clone's `node_modules` agrees with its
  `package-lock.json`. The one row that is not a line of step 0: the host reads
  the two files itself, because the question is the version of every package, which
  no single command prints. Ok when every package the lock lists is installed at
  the lock's version, as `node_modules/.package-lock.json` records it (a package
  the lock marks `optional` or `devOptional` may be absent, because a platform's
  own binaries are marked so and refusing a healthy install is the worse error;
  an installed package the lock does not list is ignored); a problem when
  `node_modules` is absent, or a version differs or a package is missing, naming
  the first few and the dates of the two files; could not tell when a lock file is
  missing, unreadable, or lists no packages (a `lockfileVersion` 1 lock). Start is
  refused on the same reading (§5.4). FakePlatform replays "agrees".
- Images: no image Compose built predates the backend's last commit, since Up
  does not rebuild an image that exists.
- Object store: `object-store` and `image-edge` are running and healthy and
  `object-store-init`, the one-shot that makes the bucket and its policies,
  exited 0. An Up that leaves the store unprovisioned reads green on every
  other row, and the failure arrives later as a publish with an image. A
  service still starting, or a stack with none of the three, is could-not-tell.

A Compose port override has no row: the Compose files declare no port
variable, and `-f` keeps Compose from reading an override file. The
listener, `.nvmrc` and k6 reads are PowerShell's, so off Windows the Ports,
Node and k6 rows cannot tell.

`ResetService` is "back to a known state" as one listed job: `Down(true)`,
then `Up()`, then the reachability probe of §5.10's `GET /stack` until every
platform surface answers (the reference client is not waited for). It polls
at `ResetService.ReadinessInterval` up to `ResetService.ReadinessCap`, saying
on each poll what it is still waiting for, and a step that fails ends it
there. The reset job owns no process: it carries its steps' output, in order,
under one id. It wipes volumes, so its endpoint takes the same typed
confirmation as `down -v`. There is no seed step: the backend has no seed to
run yet.

`ComposeGate` lets one job at a time stop or start the stack's services. Up,
Down, Down and wipe, the reset, §5.5's projection rebuild and its start-time
BFF restart, §5.14's game-day
cause and restore, the stress run (below) and a Scenario's lease (below) claim
it. The lease is a claim that outlives any one
command rather than a running job, and every "another `ComposeGate` job" in §5.10
includes it; a lease request is itself refused with 409, naming the kind and the
job, while any of the others runs. A Compose read claims nothing. While one of them runs, a request of
the same kind is answered with the running job and any other kind is refused
with 409 naming the kind and the job id, so a rebuild's `stop web-bff` and
`start web-bff` never land inside a reset's `down -v` and `up`. Down and Down
and wipe are two kinds because a plain Down answered with a running wipe would
show a volume wipe under a request that did not ask for one. A repair stops and
starts nothing and does not claim it.

**Scenario service control.** A Scenario script whose cause `run-locally.md`
gives as changing a service may change it, and no other script may; a manifest
scenario's game day, below, is the one change a Scenario makes outside this
table. Two changes
exist: stopping `inventory-api`, and recreating `ordering-api` with the
backend's `docker-compose.short-timeouts.yml` added to the `-f` list, so the
saga's waits run in seconds instead of minutes. The values are that file's
(ADR-128); the console sets none of its own. They are
a code-owned table (`ScenarioControl.Table`, which cites the document and the
backend's override file) and the host runs no other service change for any
screen but the game day's (§5.14, and *One service change outside the table*
below). The rules are these, and a change to any of them is a change to this
paragraph first:

- **A lease, not a switch.** The changes a script needs are held as one lease
  (one or more of the table's, each once: the stock timeout needs Inventory
  stopped and the short waits together) under its own `ComposeGate` kind (`ComposeGate.LeaseKind`). They
  are made in the order asked and undone last first. At most one lease exists. While it is held, Up, Down, Down
  and wipe, the reset and a projection rebuild are refused with 409 naming the
  lease (the §5.10 rows that refuse "another `ComposeGate` job" mean this too),
  so the stack is never taken apart under a run that depends on it.
  **A held lease can take one more change**, because a cause may need the stack
  changed only after an earlier step has run: the release timeout needs Inventory
  stopped *after* its stock has reserved, and stopping it first would end the order
  out of stock instead. The change is journaled before it is made, joins the lease's
  list, and is undone first by the same restore; the deadline is the lease's own and
  does not move. A change that fails undoes the whole lease, as a failed acquire does.
- **Written before it is made.** The lease is journaled to a file under
  `Admin:DataDir` (service, change, the run, when) before the first command of
  the change runs, and removed only after the restore has been verified. One
  exception: when the first change's command cannot be started at all, so no job
  began and there is nothing to restore, the host removes the journal as the
  failure is passed on; left there, it would refuse every later lease.
- **Always restored, by one line.** The restore of either change is
  `up -d --no-deps <service>` on the base compose file alone. Compose starts a
  stopped container and recreates one whose environment differs, so one line
  undoes both, and it also works on a service whose container a Down removed. It
  adds `--wait`, and the lease is dropped only once `ps` shows the service
  running. The host runs it when a change fails, when the request that asked for
  one goes away mid-change, on request (a Scenario's own call at its end, and on
  its cancellation), and at the lease's deadline, which is what restores a run a
  reload of the console ended. It runs
  again from the journal when the host starts, so a host that was killed leaves
  nothing changed past its next start. A restore that fails keeps the lease, the
  journal and the gate, and says so; it is never dropped silently, and Restore
  tries again. Once the lease is held, a later change's or a restore's command
  that cannot be started at all fails as one that exits non-zero does.
- **A deadline.** Every lease has one. The Scenario asks to hold a change for
  1 to 600 seconds, no change may be held longer, and the host restores at the
  deadline by itself, so a page that closed without asking still leaves nothing
  changed for as long as the host runs. The deadline is armed when the lease is
  taken, from the hold asked for, so a change that takes long does not extend it:
  a lease whose changes end past it is undone and answered as failed.
  A command still running when it is abandoned (a change that did not finish
  within three minutes, or whose request was cancelled) is ended before its
  restore starts, so the two never touch the service together. A restore that
  failed is tried again by the host every 30 seconds, as well as by Restore.
- **The limit, stated.** A host killed outright cannot run its own `finally`.
  Until the next start the stack stays as the run left it. The Stack screen
  shows the lease the host holds, what it changed and since when, with a Restore
  button. The journal is read in the background at host start: until
  that restore sets the lease the screen shows none. A journal the gate will not
  let it restore yet, whose file it cannot open, or whose restore cannot be
  started, is tried again every 30 seconds; one it cannot parse, or that names
  a change it does not know, is logged and left in place for a person. While a
  journal waits with no lease held, a new lease is refused, so its record is
  never overwritten.
- **Visible and stoppable.** Before Run the Scenario page names what the script
  will change, in the host's own words from `GET /stack/lease`, and the longest
  the host will hold it. A script that holds a lease has a `lease` step first and
  a `restore` step last. The `restore` step does not wait for the steps between
  to have succeeded: a failed step and Cancel each end the run through it.
  Leaving the page does not end the run (§9). Every watch shows what it waits for and what it last read, and
  Cancel ends the wait, sends nothing further and restores. A restore that
  failed is said on the step, with the host's retry, and the Stack screen's
  banner has Restore now. Run is the confirmation; there is no typed text, since
  nothing is destroyed.
- **FakePlatform is first-class.** The fakes take the same changes and show the
  same lease, so the smoke covers the control without a stack.

**One service change outside the table: a manifest scenario's game day.** A
scenario of an adopter's service manifest (the manifest note §4.7) changes the
stack only by a `cause` step and its `restore`: the backend's game day for a
runbook its `tools/game-day` lists, sent as the Runbooks screen sends it
(`POST /runbooks/{name}/cause` and `/restore`, §5.14) and run as §5.14's jobs
under `ComposeGate`, never under a lease. The confirmation is the tool's
catalogue's, which the host checks from its own read
(`GameDayService.ConfirmationFor`): the Scenario page names each cause, its
impact and that confirmation before Run, and Run stays disabled until each one
that takes a confirmation is given it, so a scenario cannot make a cause easier
to confirm than the tool made it. A manifest adds no row to
`ScenarioControl.Table` and takes no lease. Every cause is followed, later in the
scenario, by a restore of its runbook, which the load checks hold (the manifest
note §5.8); the runner takes each restore whatever happened before it, as it
takes a lease's `restore` step, for a runbook whose cause the host took, once
that cause's job has ended (a cause cut short by Cancel still holds
`ComposeGate`), and a restore that fails fails the run.

**The load run.** The golden-signal strip (§5.8) had only ever shown a platform
nobody was loading. `LoadRunService` runs the backend's §13.7 SLO run,
`deploy/observability/slo/slo.js`, as one listed job on the Stack screen,
beside the strip, so the strip is read under load. Every step is a block of
`run-locally.md`'s "Load run (k6)", run whole through PowerShell from the
backend clone and in that document's order: the k6 read of step 0, Prometheus
answering through Grafana, the `slo-run` client made if missing and granted
its two roles, its token checked, a product chosen and restocked, then k6. Two
of the document's blocks are not run: whether the client exists, which the
client block reads again, and the secret, which the run block reads into k6's
environment itself, so no secret is ever printed. The console runs the
backend's script and carries none, so a change to the run there needs nothing
here; the blocks are copied and held to the document word for word
(`LoadRunDriftTests`).

- **One job, its steps' output in order.** Like the reset, the load-run job
  owns no process: each step is a listed job of its own (so it is in the
  transcript, §5.11), and its lines are carried under a line naming it. A step
  that fails ends the run there; the two reads that exit 0 whatever they found
  are judged by the line the document says they print. The run's exit is k6's,
  and the job's last line says what the document says that code means
  (`LoadRunService.Verdicts`).
- **One at a time, no gate.** A Run while one goes answers with the one going.
  It claims no `ComposeGate`: it stops and starts nothing, and a Down under it
  fails the step it lands in.
- **Stop ends it at once.** Stop kills the step's process tree (§5.2), which is
  not k6's Ctrl+C: the document says ending the process skips `teardown()`, so
  a run stopped in its run block has no verdict, and the job says so; the block
  reads the secret and the product before its k6 line, so it says "if k6 had
  started". What it placed stays, as a finished run's does. A Stop at an
  earlier step names the step it ended and says no load was driven; one that arrives after k6 has ended by itself kills
  nothing and leaves k6's verdict standing.
- **What the screen says.** A local run is not a staging baseline and proves
  nothing about the SLO (§13.7), and its orders, the client and the restocked
  count are left as they are. Run is the confirmation; nothing is destroyed.
- **FakePlatform.** Each block replays what a live run of it printed, and the
  run's block puts the fake strip on the signals recorded during that run for
  a minute (`LoadRunRecordings`, `FakeStack.LoadWindow`), or until a Down,
  which removes the container those samples live in (`FakeStack.Unload`).

**The stress run.** The load run is a fixed, gentle load from one account; it
cannot say what gives out when hundreds of users arrive. `StressRunService`
runs the backend's stress run, `deploy/observability/stress/stress.js`, as one
listed job beside the load run. Every step is a block of `run-locally.md`'s
"Stress run (k6)", run whole through PowerShell from the backend clone and in
that document's order: the k6 read of step 0, the full-stack up with the
stress override, the minute the document leaves the stack idle, Prometheus
answering through Grafana, then the block that chooses its products, starts
the sampler and k6, and writes the summary. The console runs the backend's
scripts and carries none: the staircase, the journey, the metrics and the
knee are theirs, and the blocks are held to the document word for word
(`StressRunDriftTests`).

- **One job, under the gate.** It is built as the load run is (§5.3 above),
  but it claims `ComposeGate`, because its up recreates each service the
  override changes: an Up, a Down, a reset or a lease is refused while it runs, and a
  second Run answers with the run going when it asks the same level and stop
  rule, and is refused with a 409 naming the run's own when it asks another,
  which would otherwise be dropped unseen. One k6 run at a time: a load run
  going refuses a stress run, and the other way round, since each would read
  the other's traffic as its own.
- **The level and the stop rule are the operator's.** Two lists beside Run
  choose how hard the run pushes, `low`, `medium`, `high` or `xhigh`
  (default `low`), and when it stops: at the first knee (default) or at real
  errors, "to see what falls over, not only what slows down". The choice
  reaches the run block as the variables `run-locally.md` sets before it,
  `STRESS_PROFILE` and `STRESS_STOP`, and `STRESS_MAX_USERS` where `xhigh`
  needs a larger cap, through `ProcessSpec.Environment`; the block's command
  line stays the document's, and the levels' steps are the backend's, never
  copied (`StressChoice`, held to the document by `StressRunDriftTests`).
  `POST /stack/stress-run` takes the two as an optional JSON body and refuses a
  value the backend does not name before anything starts. This browser
  remembers the lists between runs. The run says what it was asked for
  (`StressRunView.Choice`), and, once summarise.mjs has printed them, why it
  ended (`Ended:`) and the service that crossed first (`First to give up:`),
  each shown under the knee and read by the assistant and the MCP route with
  the stack.
- **The step is k6's.** The step shown is read off k6's once-a-second
  progress lines (`StressStaircase`): the users running, with k6's ceiling,
  which is the run's cap and not the staircase's top since a level doubles on
  past its own steps, so the screen shows the users as the target the run is at.
  A count held for `StressStaircase.HoldTicks` lines is a hold, each
  new one the next step. The staircase can be changed from the environment, so
  it is not copied. The golden-signal strip stays live beside it.
- **The override is never invisible.** Compose labels each container with the
  files it was created from, so whether the stack runs on the override is read
  from `ps` with the stack, never remembered: each service the override
  changes whose running container was created with it is named on the Stack
  screen, in the stress widget and above the Stack controls, whoever left it
  so. Which services the override changes is read from the clone's override
  file on every read (`StressRunService.ServicesOf`), never copied, so a
  service the backend adds to it is named the moment it is there, save one
  the Up never starts, which `ServicesOf` leaves out; FakePlatform,
  with no clone, reads the ones its own `ps` labels. The way back is the
  section's last block, which is the command Up already runs; it is offered
  once the run has ended or been stopped, and its title names what it
  recreates.
- **An Up that recreates the observability container says so first.** When
  `StressRunService.ObservabilityService` is among the services on the
  override, the Up that is the way back recreates it, and since it keeps no
  volume of its own the run's metrics, logs and traces go with it; the stress
  widget and the Stack controls say so beside their Ups
  (`StackView.UpRecreatesObservability`). It does not stop the Up.
- **A port the override takes away is not a service down.** The override may
  reset a service's host port (blueprint-backend ADR-158 does Ordering's, which
  runs as replicas the gateway reaches by name), so its §2.2 URL has nothing
  behind it while the profile lasts. A surface that does not answer, whose
  service runs on the override and none of whose containers publishes a port,
  is reported unpublished rather than down (`StressRunService.MarkUnpublished`),
  read from `ps` like the override itself; the reachability strip says it has
  no host port and the topology colours it by its Compose state.
- **Stop and the report.** Stop kills the step's process tree as the load
  run's does: during k6 no summary is written, so the run names no knee and is
  neither a pass nor a fail, and the stack stays on the override. Once k6 has
  printed its exit, the block still waits on the sampler and runs
  summarise.mjs, so a Stop then waits for the summary, for
  `StressRunService.SummaryGrace` at most, before it ends the block after all. A finished
  run's job carries `summary.md`, read from the clone's `artifacts/stress/`,
  and its last line says what the document says k6's code means (0, 108 for a
  stop at the knee, 99 for one at errors, 107 for a refusal), with the `Knee:`,
  `Ended:` and `First to give up:` lines summarise.mjs printed. A stress run reports and never passes or
  fails, and the screen says a local run names which part gives out first,
  never what production can carry.
- **FakePlatform.** The up puts the fake stack on the override, which the fake
  `ps` labels; the run block prints the chosen level's staircase cut short a
  line at a time, ending as the stop rule says (at its break under the knee
  rule, past its last step under errors, and `xhigh` on the generator), and the
  strip's series rise with its users (`StressRunRecordings`,
  `FakeStack.StressUsers`). No live run has been
  recorded, so that output is written by hand to the scripts' shapes.

### 5.4 FrontendSupervisor

Holds at most one `npm start` job in `FrontendDir`. `Start()` refuses if one
is running or if `node_modules` is absent or differs from `package-lock.json`
(`FrontendInstall`, #369, compares the version of every package npm recorded in
`node_modules/.package-lock.json` with the lock; a lock that cannot be read does
not block). `Stop()` kills the tree. `Status()` reports the job, whether the
install is usable with the reason when it is not, and whether port 5173 answers.

The device lane sits beside it on the Stack screen. `StartDeviceBuild()` runs
`npm run emulator:android` in `FrontendDir` under the same gate, as a second
job that ends by itself (no Stop), refused while one is running or if
`node_modules` is absent or stale, and not waiting on the dev server. `DeviceReads` makes
the three reads of §2.1 before it is pressed and reports each as the doctor's
rows are (`Ok`, `Problem`, `Unknown`): an emulator is attached (one line ending
`device`, none `offline` or `unauthorized`), the gateway answers a preflight from
`https://localhost` with that origin, and the running realm's `mobile-app` client
redirects to exactly the client's `nativeRedirectUri`. A mismatch is reported and
raised in the repository that owns it (the gateway's CORS list and the realm are
the backend's), never fixed from here. Starting the AVD, installing and starting
the app and the sign-in on the device stay by hand, as `run-locally.md` has them;
the adb `reverse` it also lists changes the emulator's forwarding and is not run.

### 5.5 Broker

`BrokerService` runs the four `rabbitmqctl` forms from §2.1 with
`--formatter json` through `ComposeService.Exec` and returns queues,
exchanges, bindings and permissions. A binding is an exchange (empty for the
default exchange) bound to a queue or to another exchange, with its routing
key, sorted by source. It marks queues whose name ends in `_error` or
`_skipped` (`ParkedQueues`, a cited copy of the dead-letter tool's suffixes
and the runbook that owns each kind), links the runbook of one that holds a
message, names each queue's consumer from `StackServices.Queues`
(`PlatformQueues.Table`, a cited copy of the backend's queue constants, which
the drift gate reads both ways, then a loaded manifest's queues; a parked
queue is named by its endpoint's consumer, and a manifest queue's parked
twin links no runbook, since the runbooks are the backend's), and answers
`IsDrained(queues, PlatformQueues.Projection)` — declared and holding no
messages — which `GET /broker/queues` carries as `projection` for the Broker
screen and the API screen's "wait for the projection" affordance. The drain
names the one queue it read and claims nothing about the others. A
broker that does not answer, or output that is not the formatter's JSON
array, is `reachable: false` with the error, and each `rabbitmqctl` is
bounded to 30 s like `ps`.

`ProjectionRebuildService` puts the BFF's order projection right as one job,
the way `ResetService` resets the stack: a repair is the backend's
`tools/bff-replay` with no argument, and a rebuild stops `web-bff`, runs the
tool with `--reset` and starts `web-bff` again, because the tool's README says
a reset needs the BFF's consumption stopped. The BFF is started again even
when the tool fails, since leaving it down would turn a partial projection
into an outage. A host that ends between the stop and the start cannot start
it, so a rebuild writes a journal under `Admin:DataDir` before the stop and
deletes it once the start has run, whatever its exit; a stop that did not
finish keeps it too. At the next host start a journal still there runs
`start web-bff` in the background as a listed job under `ComposeGate` (§5.3),
tried again every 30 seconds while another job holds the gate, and is deleted
once that start has run; `start` leaves a running BFF as it is, and a start
that fails says an Up starts it. FakePlatform's journal is the host's own, as
the lease's is. The connections the tool reads are handed to the child as
environment variables (`ProcessSpec.Environment`, never part of the command
line; no child inherits the host's own `Admin` keys or the assistant's
credential, `ProcessRunner.DropHostOnly`), built from `AdminOptions` and held by the drift gate to the Compose
model and to `run-locally.md`; the transcript prints them scrubbed. A run ends
by watching every queue the tool sends to (`PlatformQueues.BffProjections`,
held by the drift gate to the tool's own list) until all are empty in one
reading or two minutes pass, and says which; neither fails a run whose tool
succeeded. The screen states, before
either button, what the tool cannot restore, in sentences the drift gate holds
to the tool's README. A rebuild deletes the projection, so it takes a typed
confirmation (`bff-replay --reset`) as a wipe does (§8); a repair deletes
nothing and takes none.

`DeadLetterService` reads, replays and discards a parked message with the
backend's `tools/dead-letters`, as `run-locally.md`'s "Replay or discard a dead
letter" does it by hand; the console parses no queue and moves no message
itself. The tool runs as the broker account `dead-letter-operator`, which ships
with no password. Each run mints a random one, sets it with `rabbitmqctl
change_password` on stdin (`ProcessSpec.StandardInput`, never argv, where any
process on the machine could read it), hands it to the tool as `DEAD_LETTERS_PASSWORD`
(`ProcessSpec.Environment`, never argv), and clears it when the run ends,
whether the tool succeeded or not, and whenever the set was attempted, since a
set that timed out may still have landed; so between runs the account has none, and
runs are one at a time, since one run's clear would end another's login. A host
that dies between a set and its clear cannot clear, so each start clears the
password once, in the background, holding the operator as a run does, and
unlisted, as no operator caused it (§5.11); the clear
is idempotent and the account ships with none, so no journal is kept, a broker
that refuses it is logged, and FakePlatform, with no broker to clear, skips it. A
read is `inspect --json`, the contract the tool's README fixes for this
console (schema 1), and puts every message back, flagged redelivered, so it
takes no confirmation, and is a POST, since it changes the broker to do it (§8).
A replay or discard names its messages by id and is a listed job. The real run
with `--execute` takes the typed confirmation (`--execute`) as a wipe does (§8), and always passes `--record` and
`--audit-log` under `Admin:DataDir`'s `dead-letters/`; FakePlatform, whose
records no incident could need, writes them under the temp directory instead.
The host takes the real run on its own; it is the screen that offers it only
for the message and verb a dry run was last started for, and the dry run's
output, in the job pane below the messages, says what the real run would do. The pane
reads the tool's per-message lines into a table above its log (`MoveResultReader`):
one row per message id with its outcome (replayed, would be replayed, not found and
the like), the destination and the tool's reason, under a count line that says
"dry run" when the lines are `would-` ones. A line is a row only when its action
word is one `finish` prints (held by `DeadLetterDriftTests`); the lines the table
is made of leave the log behind the same "Show the lines behind the tables" toggle
as a pull's, and the tool's other lines, `truncated` and the dry run's closing
note among them, stay in the log. A `not found` row is marked, since the message
may have been moved or have expired since the queue was read. A stderr line the tool
prefixes `unrecorded` is the last copy of a message it took and could not
record, so the job keeps it in a file beside the record and says where. The
drift gate holds the tool's path, the account, the variable, the prefix and the
contract's fields to the backend.

### 5.6 Identity

`TokenService.Get(identity)` performs the password grant against
`{KeycloakUrl}/realms/{Realm}/protocol/openid-connect/token` for a named
realm user or a custom username and password, caches the token until 30
seconds before expiry, and returns the access token with its decoded claims
for display. A token is dropped sooner where the Keycloak that signed it may be
gone: every one when the Stack screen's Up or Down ends, a reset's two among
them, and one the platform answered 401 to, which is what covers a Keycloak
replaced any other way, a stress run's own up included. The next request mints
another.
`Anonymous` is an identity that yields no token. Keycloak's error body on a
failed grant is returned as-is. The wire identity is
`{ username, password }`: no username is anonymous, a username alone is
looked up in `Users`, both is a custom identity; `GET /identity/users`
returns usernames only.

The token clock (`POST /identity/clock`) reads the token the host already
holds for an identity without minting one, and never returns the token: its
expiry, `RenewsAt` (expiry less the reuse margin, after which the next call
mints a new one), and the permissions in its `permission` claim. The API
screen's identity picker shows it, so a 403 is explained by the grant it
lacks. The margin has one owner, `TokenService`, and the page holds no
threshold of its own. The Scenario reads the same clock before each call it
sends: past `RenewsAt`, or with no token held once the run has sent, that
call mints a new one, and the step says so. Nothing is retried on the page's
behalf; a 401 ends the step as the gateway returned it.

### 5.7 ApiCatalog and RequestProxy

`ApiCatalog.Load()` fetches `/openapi/v1.json` from Catalog, Ordering, Inventory, Payments, Privacy, Receipts and Exchange with
a `demo` token, rewrites each path onto the gateway (`/v1/catalog/...` becomes
`/api/v1/catalog/...`; a service with no gateway route is addressed at its own
URL), and merges the curated operations from §2.3. Each
operation carries method, gateway path, path parameters, an example body (the
one `run-locally.md` sends for that operation where there is one, otherwise
the document's own `example` on the request's media type, otherwise
placeholders built from the request schema), and the edge policy from a cited
copy of the gateway's route table (`Api/GatewayRoutes.cs`). The catalog is
cached and reloaded on demand; when a service is down its operations are
listed as unavailable rather than dropped.

Each document read is also compared with the one kept for its service
(`OpenApiBaselines`, under `Admin:DataDir`), and the source carries the
difference: operations, response codes and schema fields added or removed.
The first document seen for a service becomes its baseline. After that the
baseline stays until it is accepted again, so a change keeps showing until
someone has read it. This is a read of documents the catalog already fetches,
with no new upstream call. FakePlatform keeps its baselines in a directory of
its own per process.

`RequestProxy.Send(request)` takes method, an absolute URL restricted to the
configured surfaces (the gateway, Catalog, Ordering, BFF, Inventory, Payments, Privacy, Receipts, Exchange,
the payment and carrier simulator origins and the image edge), headers,
body, an identity and an optional correlation id. It attaches the token, sets
`X-Correlation-Id` (generated if absent; a supplied id that breaks those rules
is refused, because the backend would silently replace it; the header's rules
are letters, digits, `-`, `_`, up to 128 characters), sends,
and returns status, headers, body, elapsed time and the correlation id used.
Status and body are never rewritten: a 401, a 403 and the three different 409s
must read exactly as the reference client sees them.

The proxy's body is text, so it cannot carry an image. `ProductImageUploader`
is the one other outbound call: it `PUT`s the console's sample image (a real
one-pixel PNG, `SampleImage`, because the store's consumer sniffs the bytes and
refuses anything else) to a pre-signed URL the BFF returned, and only where
that URL names the configured object store. It signs nothing and holds no
credential; the signature is in the URL and the store judges it. Its answer is
returned in the proxy's shape and the request is kept in the transcript (§5.11)
as the curl that would send it, naming the file as `run-locally.md` does.

### 5.8 Telemetry

`GrafanaClient` resolves the Tempo, Loki and Prometheus datasource uids from
`GET /api/datasources` at first use and reads through Grafana's **datasource
proxy**, not `POST /api/ds/query`. Measured 2026-09-16: `/api/ds/query` answers
Grafana's internal data frames, while the proxy returns Loki's and Tempo's own
documented shapes, and for a trace-by-id fetch there is no frame-free
alternative at all. The three calls are:

- Loki: `GET …/proxy/uid/{loki}/loki/api/v1/query_range` with
  `{service_name=~".+"} | CorrelationId = "<id>"` over a window (`start`/`end`
  in nanoseconds), returning each line with its service, level, message and
  `trace_id`. There is **no `| json` stage**: the backend exports logs over
  OTLP only, so the line body is the formatted message and `CorrelationId` is
  structured metadata. Measured 2026-09-16, a `| json` stage stamps
  `__error__: "JSONParserErr"` on every record.
- Tempo: `GET …/proxy/uid/{tempo}/api/traces/{traceIdHex}`. Ids in the answer
  are base64 and are decoded to hex before they are joined against Loki's
  `trace_id`.
- Prometheus: `GET …/proxy/uid/{prometheus}/api/v1/query`, an instant query,
  with the golden-signal queries the backend's
  `deploy/observability/dashboards/golden-signals.json` uses, for the Stack
  screen's health strip. The strip is every query panel of that dashboard: one
  table row per `service_name` for the panels that have a series per service,
  and a view of their own for the held-price panels, which have none.
  `GoldenSignals` owns the copied queries, and the drift gate checks them both
  ways. The query text stays the
  dashboard's, so the join (`TelemetryHealthService`) decides what an
  absence means: a status code with no series is a zero rate for a service
  the request rate names; an error share with no series is zero for a service
  with traffic, because the division has no numerator to match; a share over
  no requests, a quantile with no series and any value that is not finite
  stay absent. The 422 panel's per-route series are summed, because rates
  add. One failed query makes the whole strip unavailable, never a partial
  one. The targets in the §13.7 panel titles are the backend's, and the
  strip prints measured values only.
- Prometheus, outbox: the same instant query, with the queries of the
  backend's `deploy/observability/dashboards/outbox.json` lane-age, depth and
  delivery-lag panels, for the Stack screen's outbox strip (#1097). It copies
  those five panels only, not the dashboard; `OutboxSignals` owns them and the
  drift gate checks each against its panel. They select by `service_name`
  at "All", so the strip names every service that records the backend's
  outbox and messaging metrics, whether or not `PlatformServices.All` lists
  it. `OutboxSignalsService` joins them on `service_name` and `lane`: a row
  per lane the depth panels or the two single-lane age panels name, each
  with its oldest unprocessed row's age and its pending and abandoned rows,
  and per service the delivery-lag p95, which is measured where a message is
  consumed and so belongs to no lane. A gauge with no series stays absent,
  not zero, and one failed query makes the strip unavailable, as above.
- Prometheus, alert rules: `GET …/proxy/uid/{prometheus}/api/v1/rules?type=alert`,
  Prometheus's own rules read, for the alert strip beside the golden signals.
  The rules are Prometheus's and not Grafana-managed (the local `grafana`
  service mounts `platform-alerts.yaml` into the Prometheus its image bundles,
  backend#502), so Grafana's own alerting API would list none of them; the
  read goes through `GrafanaClient` to the configured Grafana URL and adds no
  origin. Each loaded rule shows its state (`inactive`, `pending`, `firing`),
  severity label and the instances alight, firing first. An empty list is
  said to be empty and is never shown as a quiet platform. **The rules in
  `awaiting-signal.yaml` are listed apart, as waiting, each with the metric it
  reads that nothing publishes yet**: no Prometheus loads that file, so they
  are never in the loaded list and never shown as inactive, because a rule
  that cannot fire says nothing about health. `WaitingAlerts` copies their
  names and metrics, and the drift gate checks both against the file, and
  against `platform-alerts.yaml`, in which none may appear. The waiting list
  is the host's and is returned whether or not Prometheus answered; the
  loaded list is unavailable, with the reason, when it did not.

How the correlation id reaches telemetry is a backend fact, and it decides
the join: `Common.Web.CorrelationIdExtensions` puts the id in a logging scope
named `CorrelationId` on every record of the request, and when the caller
sent none it uses the current trace id as the correlation id. No span carries
the id as an attribute. So the console finds spans through logs: the Loki
lines for a correlation id carry OpenTelemetry's `trace_id`, and those trace
ids are what Tempo is asked for. That trace runs on across the outbox into
every consume it leads to (§5.9). The `service_name` label is the
`service.name` resource attribute that `Common.Web`'s telemetry registration
sets from each host's service name.

### 5.9 EventTrace

`EventTraceService.Build(correlationId, window)` runs in three steps:

1. Loki: every line scoped to the correlation id, and the set of distinct
   `trace_id` values on those lines.
2. Tempo: each of those traces. **The broker hop is inside them.** The
   backend's outbox row stages the W3C trace context it was written under,
   and the dispatcher delivers each row as that trace's child
   (blueprint-backend c516c73f and b05cb5a5, 2026-10-07). So the request's
   own trace — inbound HTTP, handlers, the database write that stages the
   outbox row — runs on into the dispatcher's send, every consume of it, the
   saga's steps and each later handover. Measured 2026-10-18 on a live stack:
   one placed order's trace held the saga from `Initial` to `Confirmed`,
   Inventory's reservation, Payments' authorisation and Shipping's despatch.
   (The message-level `Guid CorrelationId` is not the HTTP correlation id;
   Catalog sets it to the product id.)
3. Broker: the current queue snapshot from §5.5, rendered as the timeline's
   terminal event: the projection queue, then every other queue of
   `StackServices.Queues` a span of the timeline named (a receive's endpoint
   or a send's destination; an exchange is not in the table and is left
   out), each with its depth. A message still waiting in one of them or
   parked in its `_error` or `_skipped` queue shows there rather than as
   silence. A sentence follows only where the rows alone would mislead: a
   timeline with no outbox write says nothing was handed over, and one with a
   handover but no consume yet says the depths show whether a message is
   still waiting.

The result is one ordered timeline of `TraceEvent { At, Source, Service,
Kind, Summary, TraceId, Link }`, where `Kind` is one of `HttpIn`, `Log`,
`Span`, `Outbox`, `Publish`, `Consume`, `Saga`, `Queued`, `Error`. `Outbox`
is the database write that names the outbox table
(`SpanRecogniser.OutboxTable`); `Publish`, `Consume` and `Saga` are recognised
from span names and attributes that MassTransit's instrumentation owns. The
dispatcher's own `outbox deliver` span carries only a message id, and the send
under it names the destination, so it is shown as `Span`. The recogniser is a
table of patterns, so a renamed span is a one-line change and an unrecognised
span is still shown as `Span`.
MassTransit tags a publish and a command send alike `send`, and both are a
handover (`Publish`). A row may name a step of the platform as well as a kind
of span: the fulfilment saga's step (`Saga`, with the states it moved
between), Inventory's reservation and Payments' authorisation (`Consume`,
matched on the contract's message URN), and Shipping's despatch (`Consume`,
matched on the `OrderPacked` URN and Shipping's service name, so another
service's consumer is not named as Shipping's). The tag values are those of the
MassTransit version `SpanRecogniser.MassTransitVersion` names, and the drift
gate holds that version to the backend's pin. The timeline walks
`StackServices.Spans`: that table, with a loaded manifest's span labels (the
manifest note §4.4, each a contract's consume, of one service where it names
one) after the step rows and before the generic ones.

Those step rows are fed on the live platform through step 2: the saga's
spans are in the trace of the request that placed the order (#54). FakePlatform's
recorded trace is a product publish, whose consume is Ordering's projection, so
it shows the crossing but no saga step.
Each row deep-links to Grafana Explore with the datasource and query
pre-filled.

**The review read.** An order can end in a review row nothing in the order read
shows (`ordering.OrderReviews`: a release that was never answered, a despatch that
never came). The backend's `FlagOrderForReviewHandler` logs `Order <id> flagged for
review: <reason>.` when it raises one (blueprint-backend#1079, option 2), and
`run-locally.md` names the Loki query that finds it by order id, which
`ReviewFlagService.LogQl` copies. The service reads it through `GrafanaClient`, keeps
the lines that match that sentence, and answers each as a flag. It is a trace and
not the queue: the line repeats on a redelivery and ages out with Loki's retention,
so a flag proves the row was raised and its absence proves nothing, and only the
`sqlcmd` read says whether an order is still awaiting review. The Scenario's
`flagged` step therefore waits for the reason it expects and fails only when Loki
cannot be read.

The Trace screen keeps the last few timelines per correlation id for the
browser session (`TraceHistory`, bounded by `KEPT_PER_ID` and `KEPT_IDS`),
in memory and never in storage. A refetch of the same id, over the same
window, names what arrived and what left since the previous fetch, or says
that nothing changed with both fetch times, so a stalled flow reads
differently from a finished one. The terminal `Queued` row is compared by
its summary alone, because its time is the snapshot's own. The diff is over
what the screen already read; it adds no upstream query.

### 5.10 Endpoints

All under `/api`, JSON, loopback only, but for the reads §8 admits at the phone's address.

| Method and path | Does |
|---|---|
| `GET /stack` | `ServiceStatus[]`, the frontend job summary, reachability of every HTTP surface of §2.2 that answers a readiness route, the object store and image edge among them, the Scenario lease in force or null, the last load run's job summary or null, the last stress run with its step and knee or null, the services running on the stress override, and whether the Up that is the way back recreates the observability container among them (§5.3) |
| `POST /stack/load-run`, `POST /stack/load-run/stop` | §5.3's load run: returns the job, or the run still going, 409 while a stress run goes; and Stop, 200 with the run once it has ended, 409 when none is going |
| `POST /stack/stress-run`, `POST /stack/stress-run/stop` | §5.3's stress run, with an optional body `{level, stop}` (400 for a value the backend does not name): returns the job, or the run still going, 409 naming the claim in the way while another `ComposeGate` job, a lease or the load run goes; and Stop, 200 with the run once it has ended, 409 when none is going |
| `GET /stack/lease`, `POST /stack/lease`, `POST /stack/lease/changes`, `POST /stack/lease/restore` | §5.3's lease: the table of changes with the lease held; body `{ changes, holdSeconds, label }`, which waits for each change in turn and answers the lease held, 400 for no change, a change twice or off the table, or a hold off its bounds, 409 naming the claim that refuses it (another lease, or another `ComposeGate` job), or while a journal a previous host left waits unrestored (§5.3), 500 for a change that failed, which it has already undone or says it could not; and the restore, 200 with nothing held too, 500 when the restore failed and the lease is still held; `POST /stack/lease/changes`, body `{ change }`, takes one more change into the lease held (§5.3), 200 with the lease, 400 for a change off the table or already in the lease, 409 when no lease is held, 500 for a change that failed, which undid the whole lease or says it could not |
| `GET /stack/doctor` | §5.3's workstation checks, one row each with its verdict and what the reads said |
| `POST /stack/backend/up` | Compose up; returns the job, or the Up still running; 409 while another `ComposeGate` job (§5.3) runs |
| `POST /stack/backend/down` | body `{ wipeVolumes, confirm }`; returns the job, or a Down with the same `wipeVolumes` still running; 409 while another `ComposeGate` job (§5.3) runs, a Down with the other `wipeVolumes` included |
| `POST /stack/backend/reset` | body `{ confirm }`, which must be `down -v`; §5.3's reset, returned as one job, or the one still running; 409 while another `ComposeGate` job runs |
| `POST /stack/frontend/start`, `POST /stack/frontend/stop` | supervisor |
| `POST /stack/frontend/device-build`, `GET /stack/frontend/device-reads` | §5.4's device lane: the build job, or 409 while one runs or without a current `node_modules`; and the three reads, one row each with its verdict |
| `GET /jobs`, `GET /jobs/{id}` | summaries; one job with its last lines |
| `GET /jobs/{id}/stream` | Server-Sent Events, one event per line, `id:` is the sequence number so `Last-Event-ID` resumes from the ring buffer |
| `POST /logs/follow` | body `{ services }`; stops the previous follow job if it is still running, starts one and returns it — the host keeps one |
| `POST /logs/follow/{id}/stop` | stops that follow job if it is still the current one; 204 either way. Named, so a Stop that reaches the host after the next Follow ends nothing. There is no generic job stop: it would reach `up`, `down -v` and the supervisor's `npm start` |
| `GET /broker/queues`, `/broker/exchanges`, `/broker/bindings`, `/broker/permissions` | §5.5; `queues` also carries `projection`, the drain state of `ordering-catalog-events` |
| `GET /broker/projection`, `POST /broker/projection/repair`, `POST /broker/projection/rebuild` | §5.5; the plan (queues, typed confirmation, the tool's limits), then a listed job; the rebuild is refused with 400 unless `confirm` is `bff-replay --reset`; a repair or rebuild is refused with 409 while a run of the other kind is going, and the same kind is returned as it is; a rebuild is also refused with 409 while any other `ComposeGate` job (§5.3) runs |
| `GET /broker/dead-letters`, `POST /broker/dead-letters/{queue}/inspect`, `POST /broker/dead-letters/{queue}/{replay\|discard}` | §5.5; the plan (typed confirmation, the read's limit, the record directory), a parked queue's messages, then a listed job for body `{ messageIds, execute, confirm }`. 400 for a queue that is not an `_error` or `_skipped` one, no ids or an id that could read as a flag, or `execute` without `confirm` of `--execute`; 409 while another dead-letter run holds the operator |
| `GET /erasure/holders` | §6's Erasure screen: the holders Privacy asks (`ErasureHolders.Table`, drift-checked against the backend's `Privacy__Responders__n`), each with the depth of its `*-privacy` queue, `privacy-completions`' depth and the overdue runbook's URL. The request itself is raised, read and reissued through `POST /proxy`, as the gateway answers it |
| `GET /mail/messages`, `GET /mail/messages/{id}` | §5.12; the list, and one message read, each 200 whatever the sink did, its 404 included. 400 for an id that is not 1-64 letters or digits, since it becomes a path segment of the URL the host builds |
| `GET /identity/users`, `POST /identity/token`, `POST /identity/clock` | §5.6 |
| `GET /catalog/operations`, `POST /catalog/reload` | §5.7 |
| `POST /catalog/baseline/{service}` | makes that service's last fetched document its baseline, then reloads; the body's `document` names the one whose changes were shown, and 409 answers when another has been fetched since; 404 for a name the catalog has not fetched |
| `GET /manifest` | what became of `Admin:ServiceManifest` at start (adopter manifest design §7): `{ state, path, counts, errors, processes, name, owner, scenarios }`, `state` one of `absent`, `loaded` or `refused`, the rows per table a loaded one added, every check a refused one failed, a loaded one's processes, each with the URL its read is sent to (§5.13), and a loaded one's `name`, `owner` and scenarios, each as the manifest writes it with the failures the manifest note §5.8 found in it, none for one that runs (§5.13). The shell shows a refused one as one notice naming the path and linking this read, and a loaded one with a refused scenario as one notice naming each such scenario |
| `POST /proxy` | §5.7 |
| `POST /product-images/upload` | body `{ uploadUrl, headers }`; §5.7's `PUT` of the sample image, in the proxy's result shape; 400 for a URL that is not the configured object store |
| `GET /trace/{correlationId}?window=15m` | §5.9. `window` is `90s`/`15m`/`2h` bounded to `[1m, 24h]`, default `15m`; a window outside it, and an id outside the backend's adoptable alphabet (the id reaches a LogQL string, so this is the injection boundary), are 400 problem details. |
| `GET /review/{orderId}?window=30m` | §5.9's review read: the flags Ordering logged for one order, from Loki, each `{ at, reason, line }`, with `reachable` and `error` when Loki is not. 400 for an id that is not a Guid (it reaches a LogQL string, so this is the injection boundary) and for a window as `/trace`'s |
| `GET /telemetry/health` | the golden-signal strip |
| `GET /telemetry/outbox` | the outbox strip, per service and lane |
| `GET /telemetry/alerts` | the alert strip: loaded rules and the waiting ones, apart |
| `GET /transcript`, `GET /transcript/script?after=n` | §5.11; the entries, and the same as one bash script in `text/plain`, with only the entries whose sequence is greater than `after` when it is given (§5.13: a Scenario export takes the lines its run caused) |
| `POST /scenario/export` | §5.13; body `{ markdown }`, answered as `text/markdown` after `FixtureScrubber.Scrub`; 400 for no document, 413 past `ExportEndpoints.MaxCharacters`; nothing is stored |
| `GET /runbooks`, `GET /runbooks/{name}`, `POST /runbooks/{name}/cause`, `POST /runbooks/{name}/restore` | §5.14; the game day's catalogue read from the tool each time (200 with `error` when it could not be, never a thrown 500), one runbook's Markdown from the backend clone (404 for a name that is no file there), then a listed job. A cause is 400 for an alert its script does not cause, or without the confirmation its phase takes; the restore takes none. Both are 400 for a runbook with no script or a name that is no runbook's, 404 for a runbook the tool does not list, 502 when the listing they check against could not be read, and 409 while another `ComposeGate` job (§5.3) runs, a game-day job included |
| `GET /workspace`, `PUT /workspace` | the widget workspace design's §6.2: the operator's pages, one document kept in `workspace.json` under `Admin:DataDir` (a temp directory under FakePlatform), served with its `ETag`, the default's eleven built-in pages when nothing is saved. `PUT` takes the whole document and `If-Match` the etag it was based on: 200 with the new `ETag`, 412 with the current document and etag when another tab saved first, 428 without `If-Match`, 400 for a document that fails the structural schema (the §4.1 shape, unique ids, grid bounds, a `config` over 64 KiB, a configuration key named like a secret), 413 past 1 MiB. A widget type this console does not know is kept and saved back untouched. A file that is not a workspace is set aside as `workspace.unreadable-*.json`, the default served and the path sent as `Workspace-Kept-Aside`; one a newer console wrote is left where it is, and `GET`, `PUT`, export and import answer 409 (that design's §6.3) |
| `GET /assistant`, `/assistant/conversations…` | the AI assistant note's §5.1: the status, always; and only while `Admin:Assistant:Provider` names a provider (or is unset under FakePlatform), a conversation opened, read, followed as Server-Sent Events that resume by `Last-Event-ID`, a turn started (409 while one runs), a client tool's result posted, a turn cancelled, a conversation forgotten. Off, every route but the status is the catch-all's 404 (AI assistant note §9.1) |
| `GET /workspace/export`, `POST /workspace/import` | the same document as a download; and the replacement of the workspace by an exported document, validated as `PUT` is and needing no `If-Match`, since the SPA asks the operator first |

Streams use Server-Sent Events rather than WebSockets because every stream is
server-to-client and line-oriented, and SSE reconnects for free.

### 5.11 OperatorTranscript

§1 says the console runs the platform's own commands, which only shows if a
person can take them away. `OperatorTranscript` keeps, for the host's life and
in memory only (§8), each child process the operator caused — the argv as given,
the working directory, the exit code once there is one — and each request
`RequestProxy` sent, rendered as the `curl` that sends it from the message as
built, with the identity it went as and the status that came back.

What the screens poll is left out by the line `/jobs` already draws:
`TranscribingProcessRunner` keeps a process only when `ProcessSpec.Listed`
says the registry would (§5.2), so `ps` and the `exec` reads never appear; the
password set and clear of a dead-letter run are `exec`s the operator caused,
and are listed (`ComposeService.ExecListedAsync`). A process is
let go once it exits and only its exit code kept, so the transcript never holds
an output ring the registry has trimmed. A request takes its place when it is
sent, not when it is answered, and is settled whatever became of it, so the
order is the order things began and a send abandoned mid-flight is still on the
record. A token the proxy attached, and any Authorization a caller pasted, keep
their scheme and lose their value, and a Cookie keeps its names and loses its
values: the headers the API screen's history drops, which no pattern can
recognise by value. Any other header whose name holds `key`, `token`, `secret`
or `auth`, such as `X-Api-Key`, loses its whole value for the same reason. A
value a spec names in `ProcessSpec.Secrets`, such as the
dead-letter operator's per-run password or the passwords inside the replay
tool's connection strings, is scrubbed by value for the same
reason, wherever an argument or a variable's value holds it, and so is it in the
spec's `CommandLine`, which the job list and the host's log print. Every word
then passes through `FixtureScrubber` before it
is quoted, so a transcript and a fixture are held to one definition of a
secret. The quoted line is not scrubbed again: the form rule's value may be a
quote, and a second pass would take a closing one. The token grant itself is `TokenService`'s and not a proxied
request, so it is not in the transcript; the script's header says to mint a
token as `run-locally.md` does. The entries kept are bounded by
`OperatorTranscript.Capacity`, and the oldest go first and are counted.

### 5.12 MailSinkClient

Notifications sends every message to a sink, Mailpit (`mailpit` in the
backend's Notifications unit), and the question "did the order tell anyone" is
answered there. `MailSinkClient` makes the three reads `run-locally.md` makes of
it by hand, against `Admin:MailSinkUrl` and the API of the Mailpit version
`MailSinkClient.Image` names, which a drift check holds the Compose unit to:
`GET /api/v1/messages` for the newest `MailSinkClient.Limit`, then each one's
`GET /api/v1/message/{id}/headers` for its `X-Correlation-Id`, and
`GET /api/v1/message/{id}` when one is opened. The header is the one
Notifications writes on every message (drift-checked), and it is offered as a
Trace link only where `CorrelationId.IsAdoptable` would adopt it, since the
trace endpoint refuses anything else. Each listed message also carries its
`Message-ID` as the sink lists it, `{event id}.{template key}@{domain}`
(blueprint-backend `MailMessageId`, drift-checked), which names the event the
message answered and is what the Scenario's mail count (§5.13) reads.

Opening a message marks it read in the sink, as opening it in the sink's own UI
does; the list and the headers do not. That is the only state the console
changes there. Clearing the sink stays in its UI, which the screen links, and
the chaos API the Compose unit enables (`PUT /api/v1/chaos`) is never called.
A sink that does not answer is `Reachable: false` with the reason, and a
message whose headers cannot be read is still listed, with no link.

The body is shown as the sink split it. An HTML part renders in an `iframe`
whose `sandbox` is empty, so no script in it runs and it has an opaque origin
that cannot reach the console's; the SPA hands it to the frame unsanitised,
because Angular's sanitiser would strip the template's styles, and the empty
sandbox is what makes that safe. No CSP is relaxed for it. The sandbox does
not stop fetches, so the part is given a policy of its own, a CSP `meta` that
admits inline styles and `data:` images and nothing remote: a mail's remote
image would otherwise tell its sender when it was opened. A plain-text part,
which is what the backend sends today, is shown as text.

### 5.13 The saga strip and the Scenario export

Two things sit on the Scenario screen that the steps alone do not give: where
the order's state is, and a way to take a finished run away.

**The strip.** Beside the steps, the order's state as the BFF last reported it.
Its only source is the read a watch already makes (`run-locally.md`'s buyer
order read, polled at the drain's interval and cap), so this column adds no
request and invents no state (the saga's column, below, adds one): every successful read of a run is kept (`SagaRead`, newest
`SAGA_READS_KEPT`), and `sagaStrip` shows the last one, with the console's clock
for when it was read beside the BFF's `asOf`, so a strip that has stopped
reading says it is "the last state read, not the order's state at this moment"
rather than posing as live (#11 was an indicator that said "caught up" when only a
queue was empty). The time of each transition is the difference between the
order read's own stamps (`placed`, `confirmed`, `dispatched`, `delivered` or
`cancelled`), the platform's clock and not the console's polls. A status that has
stood still across reads for `STALL_AFTER_MS`, and is not one the saga ends in
(`delivered`, `cancelled`, `declined`, `out_of_stock`), is marked `[stalled]` in
words. The strip says that it marks a stall long before any alert does: the
backend's `StuckProcess` rule, in `platform-alerts.yaml`, fires only once a saga
has stayed in a state well past the timer that should have ended it (#75).

**The saga's column (#71).** An order has two statuses, the saga's and the buyer's
(the BFF's), and the strip sets them side by side. The saga's is Ordering's own
read, `GET /api/v1/orders/{id}/saga` (blueprint-backend `GetOrderSagaState`,
`orders:saga-read`, which `demo` holds), the one `run-locally.md` makes beside the
BFF's. It adds one request to each poll of a watch, sent as the identity the run
sends as and under the step's correlation id, and it belongs to no step: a refusal
or a failure of it is shown as *unreadable*, never as a state and never as a failed
run. It is optional the way an older backend needs: a catalog without the operation
leaves the BFF's column alone, and says so. The console does not become a second
consumer of the BFF read it leans on (the issue's decision of 2026-09-20): it reads
what is served, and a break is a drift-gate failure here, not a constraint there.

A 404 is *no row*, which the backend's §9.6 reads as a finalised saga or an order it
never saw alike, so the strip words it so. "Last changed" is the platform's stamp on
both sides: the buyer's from the order read, the saga's from the read's
`stateEnteredAt`. `startedAt` is when the instance began, not when it entered its
state, and stands in for nothing. A read with no `stateEnteredAt` (an instance an
older release wrote, or an older backend) is shown as when the console first saw
that state, labelled as the console's clock. Which pairs agree is
§9.6's table in blueprint-backend `09-messaging.md`, *Reading the saga's state*,
copied as `SAGA_PAIRS` in `scenario-saga.ts` and read against the document by a
drift test: a pair in a row's own column *agrees*; one in its *ahead* column is the
buyer's status running ahead of the saga until it has consumed the same event
(*ahead*, said as that, with the stuck-saga runbook as the next read if it stays);
any other pair is a *disagreement*, shown in words (`[disagree]`) and carried into
the export, and never a reason the run stops. A saga state the table does not name
claims nothing. FakePlatform's saga follows the same moments as its BFF read, so its
two never disagree; the Playwright spec covers an agreeing pair, and a disagreeing
one by answering the saga read with a route.

The backend's `docs/runbooks/stuck-saga.md` starts with a `sqlcmd` read of
`ordering.OrderFulfilmentStates` for every saga unfinalised past a threshold. That
read is of the whole table, written against a deployed environment, and the
console does not make it: a developer by hand has the two reads of the order they
placed, which is what the strip shows. FakePlatform's scripted state
(`FakeOrders`) drives the strip; the Playwright spec covers a saga that advances to
delivered and one that stops at despatched; the stall mark is covered there too,
by holding the order read at confirmed with a route and running the page's clock
forward, since no fake saga stands still for `STALL_AFTER_MS` of its own accord,
and `sagaStrip`'s unit tests hold its edges.

**The process strip (#1102).** Below the saga's column, one row per process a
loaded manifest names (the manifest note §4.6, §6.1), each keyed by the run's
order id. The SPA learns them from `GET /manifest`'s `processes`, each with the
URL of its read: through the gateway under its service's `gatewayPrefix`, or on
its service's own `url` where it has none. Each poll of a watch reads each process
beside the saga's read, whether or not the catalog holds that: one `GET` with
`{id}` filled, sent as the identity the run sends as and under the step's
correlation id, and belonging to no step, as the saga's read is. A row shows
what the read answered in blueprint-backend's `ProcessState` shape (ADR-277),
read by `processWord` in `scenario-processes.ts`: `state`, `since` (the
platform's clock; a null one is said as unknown) and `waitsFor`, the codes as the
service wrote them; a 404 is *no instance kept*; an answer for another process, a
body not of that shape, a refusal (passed through as answered) or any other
failure is *unreadable*, never a state and never a failed run. No process is
marked late: a state's limit is the adopter's, and the strip names the
backend's `StuckProcess` rule over `business.process.overdue` as where to look.
With no manifest, or one with no processes, the strip is absent. The export
carries the rows. FakePlatform answers every process read 404 (the manifest note
§8); the Playwright spec finds the fixture manifest's two processes on the
manifest host, one answered by a route and one left to the fakes.

**The manifest's scenarios (#1113).** The library lists the platform's scripts
first, in `SCRIPT_KEYS`'s order, then a loaded manifest's scenarios (the manifest
note §4.7, §6.2), from `GET /manifest`'s `scenarios`, each titled with the
manifest's `name` so an adopter's flow is never taken for the platform's
(`ScenarioLibrary`, `scenario-library.ts`). One the host's load checks refused
(the manifest note §5.8) is listed with its failures and cannot be chosen. A
chosen one is resolved against the page's own reads (`resolveScenario`): each
operation in the catalog and available, each `as` a realm user the host lists,
each runbook and phase the game day lists with a script, and each `set` reaching
into its operation's example; one that fails any cannot start, with the
reasons. Before Run the page names each cause and its confirmation (§5.3, *One
service change outside the table*), and says that the steps are the adopter's,
from the manifest's `owner` and the scenario's. `ScenarioRunner` takes it beside
a platform script (`ManifestScenarioRun`, `scenario-manifest-run.ts`): a row per
step titled by its kind and `id`, each `call` and operation `wait` through the
proxy under `scenario-{run}-{id}` with the token clock read first, and Cancel
ending the polls and sending nothing more but the restores. Once a step has saved
`order`, each poll of a `wait` sends the strip's reads too, belonging to no step:
the BFF's order read as a request of its own, the saga's and each process's, and a
process `wait` takes its value from its process's read in that poll. The export
is a platform script's, the title marked with the manifest's `name`, a line
saying whose steps they are, and the strip omitted, saying why, for a scenario
that saves no order. FakePlatform adds nothing for it: its platform operations and
its causes are answered as a platform script's and the Runbooks screen's are, and
the Playwright spec runs the fixture manifest's scenario on the manifest host with
its process `wait` answered by a route.

**The export.** A finished run is one Markdown document for an issue. The page
writes it from what it holds (`buildExport`: the transcript script from where the run
began, the steps with
status, request, detail and body, the strip, the correlation ids, each id's trace
timeline read from `/trace`, the broker's queue depths at the drain step and when
the export is made), and posts it to `POST /scenario/export`, where
`FixtureScrubber` has the last word before the page downloads what comes back, so
a transcript, a fixture and an export are held to one definition of a secret. A
section whose source is missing says so in one line (the transcript the host would
not render; a trace Grafana did not answer; the mail the run caused, for a script
with no `mail` step). The document is built in the browser and
downloaded from it; the host stores nothing and writes to no sibling clone. The
page notes the transcript's highest sequence when a run begins and asks for the
script after it, so the section is the run's lines and not the session's; where
that sequence could not be read the section is the whole session and says so.

**The mail count (#66, #232, #235).** The deliver, cancel, declined, out-of-stock, carrier (`carrier-refused`, `-down`, `-slow`,
`-strange`) and timeout (`stock-`, `payment-`, `despatch-`, `release-timeout`) scripts end in a `mail` step (a timeout script's
comes before its `restore`, which runs whatever the step says): after the order
read says the script's last state, it reads the mail sink through the host's `GET /mail/messages`
(§5.12), the read the Mail screen makes, and counts the messages whose
`X-Correlation-Id` is the order's own id. Notifications stamps that header from the integration event's
`CorrelationId`, a `Guid` the order's id fills, so the `scenario-{run}-{step}` id the console sends reaches
Ordering and the traces but never the mail (read against a live Mailpit, #232). The event a message answered is read from its `Message-ID`, whose
local part Notifications derives from the event's id and the template key, so a
redelivery that sends twice sends the same id twice. `Script.mail` lists the template keys the run
must have sent, one message each, and `MAIL_EVENTS` pairs each key with the event it
answers (blueprint-backend `TemplateKeys` and `Intake/*Handler`, drift-checked in
`LiteralDriftTests`). The step's output names each event with its count; a second
message for one event fails the step at once, naming the event and the count, and a message
for an event the script does not expect fails it too, so neither can be read as success. A
message not yet sent is waited for, with the drain's interval and cap
(`DRAIN_POLL_MS`, `DRAIN_WATCH_MS`), because the send worker is asynchronous; a sink that
cannot be read fails the step and never reads as a run that sent nothing. The step sends
nothing as the user and has no trace. Only the newest `MailSinkClient.Limit` messages are
read, so a run's mail is counted among them only while it is among the newest. The sets were each read live over repeated runs and
stable in all of them, but for deliver's `receipt-issued`, which was never read live (the pack step, below): deliver is
placed, confirmed, dispatched, receipt-issued, delivered; cancel (asked a fraction of a second
after the place) is placed and cancelled, 14 of 14 runs; out-of-stock is placed and cancelled, 3 of 3; declined is
placed, cancelled and payment-declined, 4 of 4, because the saga compensates a declined payment by cancelling. A cancel
asked after the confirmation also mails a confirmation and a refund, which is why the cancel script
asks at once and no script that cancels after a wait for the confirmation has a `mail` step. The carrier scripts are placed and
confirmed whatever the carrier did (the order read stays confirmed and a refused, down, slow or strange carrier mails
nothing more), 10 of 10 runs across the four outcomes. Of the timeout scripts, `stock-timeout` is placed and cancelled (2 of 2, with
Inventory stopped, which Notifications does not need), `payment-timeout` placed, cancelled and payment-declined (2 of 2, as a
declined payment is), `despatch-timeout` placed and confirmed (2 of 2; the review flag mails nothing) and `release-timeout`
placed and cancelled (2 of 2; cancelled before the held payment answered, so no confirmation). Each, that receipt aside, was read by order id
from a live Mailpit after the run and again after later runs, and no set changed. Against FakePlatform the fake sink holds, beside its four recorded
messages, one for each event a Scenario order (placed under a correlation id beginning `scenario-`) has
raised (`FakeOrders.Mail`), carrying the order's id as the real ones do and never doubled; the Playwright spec doubles one in flight to see
the step fail.

**The pack step (#1266).** Shipping creates a shipment only for a packed order (blueprint-backend ADR-314), so every
script that needs one packs its order once the order read says confirmed: `packOrder` (`scenario-packing.ts`) claims it
and marks it packed, the two calls `run-locally.md` makes. Ordering's packing step is off by default, and an order is then
packed as it is confirmed, so a claim refused with 422 `order.not_claimable` is not a failure: the packing is asked for
all the same, which changes nothing on a packed order and is refused on one that cannot be packed. Any other refused
claim fails the step. Payments captures at the despatch, and a packed order whose money is taken owes a sale receipt,
mailed as `receipt-issued` (ADR-354, ADR-366), so of the scripts with a `mail` step `deliver` alone expects one. That is
read from the backend's source and not from a live sink.

### 5.14 Runbooks and the game day

The backend's `tools/game-day` causes a runbook's alert on the Compose stack, and `run-locally.md`'s "Game day" gives
the lines this section runs: `--list --json`, `RUNBOOK --cause [--phase ALERT]` and `RUNBOOK --restore`. The console
adds nothing to them. Which runbooks have a script, what a cause costs and how long its alert takes are the tool's
(`tools/game-day/README.md`), read from `--list --json` on every request, so a runbook added to the clone appears with no
change here; a runbook the tool lists with no script is still listed, with its reason, because its text can be read
beside the alert. The runbook's Markdown is read from the clone's `docs/runbooks/` and never copied into this tree.

`GameDayService` runs each half as one listed job under `ComposeGate` (§5.3), because a cause stops or pauses a
container, cuts a grant or purges a queue and must not land in the middle of a Down or a lease. The alert's state is
§5.8's alert read, repeated by the screen; the console reads no Prometheus of its own.

**Which causes take the typed confirmation is the tool's decision, not this console's.** Its catalogue gives each
phase a `confirmation`, and the host maps it to what the request must carry (`GameDayService.ConfirmationFor`): `none`
nothing (a cause that plants and removes rows by id), `confirm` the word `cause` (for a cause that stops something the
rest of the stack uses: the screen's Cause button only arms it, and a Confirm button of its own, shown beside it once
armed, sends it, so a double-click or a held key on Cause sends nothing), and `typed` the runbook's name, as the wipe
takes `down -v` typed (§8), for a cause that deletes what the game day did not put there. A word the tool adds later is
taken as the strictest, so a cause is never easier to confirm than its owner meant. The host decides from its own read
of the catalogue, never from what the request says its phase costs. The restore deletes nothing the cause did not make
and is safe twice, so it takes none.

A cause is destructive and stays until the restore, which returns when the stack is back and not when the alert has
cleared; the screen shows the alert's state and the tool's `clears_within_seconds` for that. A restore does not take
back what the tool says it cannot (the orders a cause placed, `contact-refused`'s deleted contacts); that is
`run-locally.md`'s sentence and the screen quotes the cost, not a promise.

**The job's output says which alert to wait for, and the screen counts the window down.** The tool prints, when a cause
starts, `RUNBOOK: causing ALERT; it fires within Ns once caused`, and, per phase when a restore ends, `ALERT is STATE after
the restore`, with `; its window clears it within Ns` where the scenario has a settle time of its own (`game_day.py`,
`cause_only` and `restore_only`; `GameDayDriftTests` holds the words). The Job output reads those two lines
(`GameDayLineReader`) and keeps them behind its "show the lines" toggle, as a pull's lines are (§5.3). Above the log a row
per alert reads *ALERT should fire within 3 min (1:12 left)*, turning to *fired* when §5.8's alert read, which the tile
already polls, shows the alert firing, and to *did not fire within 3 min* once the window passes with it quiet; a restore's
row does the same for *clear*, and is *cleared* at once when the line says `inactive`. The window is the listing's
(`RunbookPhase.FiresWithinSeconds` and `ClearsWithinSeconds`), never the number in the line, and the count starts at the
line's own time, so a pane re-attached after a page change counts from the same moment. A fired or cleared row stays so
if the alert later resolves. A line the reader does not recognise stays in the log, and a restore line with no window
names none, so the row only waits for the alert to read inactive. Nothing is invented: a countdown the tool did not
promise is not drawn.

FakePlatform (`RunbookRecordings`) replays the entries of the catalogue it records as the backend printed
them, and the runbook texts it holds. A scripted cause puts its alert in `FakeStack`, which `FakeGrafana.Rules` answers
firing until the restore. Its `--cause` and `--restore` print the lines above as the tool
words them, with the windows the recorded catalogue gives and the settle clause only for the runbooks whose scenario has
one, read from the tool's source on 2026-10-28; the real stack was not up for it.

### 5.15 The platform map

`GET /api/platform/map` joins what the console already reads: `StackServices.All` (§5.1, the platform's services then a loaded manifest's) for the services, `StackServices.Routes`
(`GatewayRoutes.Routes`, then a loaded manifest's) for the routes that reach each one by its prefix, `StackServices.Queues`
(`PlatformQueues.Table`, then a loaded manifest's) for the queues it consumes (a platform queue belongs to the service whose
backend namespace its constant lives under, a manifest's to the service it names), and `BrokerService`'s queue and binding listings for depth and the
exchanges bound to each queue. It runs `rabbitmqctl` through `BrokerService` and nothing else: the management API stays unused
(§5.5). The map keeps no list of its own and is built at request time, so it is the backend's fitness report seen from the
running side.

Where the two halves differ the view says so and resolves nothing: a queue the table names that the broker does not list, a
queue on the broker that no service's table names (parked twins resolve to their endpoint's queue), and a gateway route no
service record names. A broker that does not answer is a state, as in §5.5: the services and routes are still returned and
`brokerReachable` is false. The rate is the SPA's, read off two successive reads of the same queue; a queue seen once shows none.
FakePlatform answers the broker half from the fakes §5.5 already has, so the map works with no stack, and its tables and the
fake broker agree.

## 6. The SPA

Angular 22 standalone components, signals, the router, no Ionic. The layout
mirrors the reference client's so a reader of one repo can read the other:
`src/app/core/` (config, the host client, the SSE client, identity state),
`src/app/features/` one directory per built-in page, holding its widgets and
the data services they read, `src/app/workspace/` for the pages, the grid and
the widget registry, `src/app/shared/` for the output pane, status pill and
JSON viewer. The screen components of phases 0 to 5 are gone: each screen
was rebuilt from widgets and the last of them retired in widget-workspace
phase 6.

The shell's screens are one list, `BUILT_IN_PAGES` in
`src/app/workspace/built-in-pages.ts` (named `SCREENS` in `src/app/screens.ts`),
read by the routes and the default workspace; the side navigation and the command
palette list the operator's pages (widget-workspace spec §7.2). `Ctrl+K`
(`Cmd+K`) opens the palette from any page: go to a page, run the Scenario, or
open what was typed as a
correlation id on the Trace page. The palette does not judge the id; the
trace endpoint refuses one `CorrelationId.IsAdoptable` would not adopt, so the
palette is no way round the LogQL boundary of §5.9. A Scenario run is asked
for through `ScenarioLauncher`, never the URL, so a link or a reload never
publishes and orders; a request the Scenario widget did not act on is dropped
when it goes. The palette is a keyboard tool: a modal dialog whose input keeps focus
and names the active option through `aria-activedescendant`.

With the assistant on (AI assistant note §9), the top bar has its toggle, the
palette an "Ask the assistant" entry, and the shell a panel at its end: one
conversation per browser tab, its id in `sessionStorage`, so a reload redraws
it. What it explains each screen from is that page's `help` in `BUILT_IN_PAGES`;
it navigates through the client tool `open_screen`, and answers what the
platform is doing now from the console's own reads, the server tools
`AdminReadTools` lists (AI assistant note §6.2), each redacted before the
provider sees it. Off, none of the three exists.

The table is the widget catalogue by built-in page: what each page shows and
does as it ships. A page is the widgets its `layout` in `BUILT_IN_PAGES` in
`src/app/workspace/built-in-pages.ts` places, and the types are the registry
`WIDGETS` in `src/app/workspace/widgets.ts`; which widget is on which page is
widget-workspace spec §5.2's. A widget shows and does its share of a row
wherever an operator puts it.

| Built-in page | Shows | Does |
|---|---|---|
| **Stack** | the workstation doctor's rows above the buttons, read when the page opens; one row per Compose service with state, health and port; the frontend job; a reachability strip; the load run's state beside the golden signals, and the stress run's with the step k6 holds and its knee, and the services on the stress override above the buttons whenever any is (§5.3); quick links to the client, Grafana, Keycloak | Check the workstation again; Up, Down, Down and wipe, Reset (both behind one typed confirmation), each disabled while a Compose job runs, the one pressed counting the job up (`Up… 0:42`) and the outcome left beside the buttons (`Up finished: exit 0 in 1:05`); Start and Stop frontend; Run load and Stop load; Run stress, Stop stress, and Back to the normal profile once the run has ended; opens the job's output pane directly under the actions, where a Compose job's stderr is marked only on a line that says it failed, with the pane's container table and, for a job of several steps, its step strip (§5.3); the tile itself keeps a settled count read from the `Container <name>  <Verb>` lines |
| **Logs** | a follow stream with service filter, text search and correlation-id highlight | start, stop (the host's follow job too; leaving the page does not stop it, `LogFollowService` keeps following until Stop, and the shell's running-work indicator says so), clear |
| **Broker** | queues with depth, `_error` and `_skipped` queues marked with the runbook of one that holds a message, a BFF projection panel (what the rebuild tool cannot restore, the depth of every queue that tool sends to), exchanges, bindings, permissions; a drained indicator for `ordering-catalog-events`; an opened parked queue's messages, each with its fault, type, body and correlation id as a link into Trace | refresh, and an auto-refresh each of the four listing widgets has of its own (off until switched on in the widget's settings, saved with it; widget-workspace spec §4.3); Repair, and Rebuild behind a typed confirmation, each opening the job's output pane and reading the queues again when it starts and when it ends; Open on a parked queue that holds a message; per message a dry-run Replay or Discard, then, once a dry run of that message and verb is started, that one for real behind a typed confirmation, each opening the job's output pane |
| **Map** | each service of `StackServices.All` with the gateway routes that reach it and the queues it consumes (parked twins included), each queue's depth, its change per second between two reads and the exchanges bound to it; the places where the broker and the console's tables disagree | Refresh, and an auto-refresh of the widget's own every 5 s (off until switched on in its settings, saved with it; widget-workspace spec §4.3) |
| **Erasure** | one row per holder of an erasure request (the backend's `Privacy__Responders__n`), each answered, waiting or overdue as the request reads, with its `*-privacy` queue's depth and `privacy-completions`' beside them; the request's status, dates and reissue count; an answer from outside the request's set marked not counted; the overdue runbook's link | Raise a request for a subject id, as the `privacy` login; read one by id, or every 3 s until it closes; Reissue an overdue one. Nothing here grants the role: the realm's owner does (§13) |
| **Mail** | §5.12's list, newest first: when, to whom, the subject, and the correlation id as a link into Trace, or `none`; how many the sink holds when that is more than listed; a line saying so when no message carries a correlation id; an opened message's addresses, date and body | Refresh; filter by correlation id (also `?correlationId=`), leaving one order's messages; Open a message; follow its Trace link; open the sink's own UI, where clearing is done |
| **API** | operation tree on the left, each source with what its document changed since the kept baseline; request editor (path params, headers, body pre-filled from the schema example, `commandId` generated per send) and identity picker with its token clock (§5.6); response pane with status, timing, headers, body; a history list | Send; accept a changed document as the new baseline; "Trace this call" opens the Trace page with the response's correlation id |
| **Trace** | the §5.9 timeline for a correlation id, grouped by service, with Grafana deep links, and on a refetch what arrived or left since the last one | enter an id or arrive from the API page; reload |
| **Scenario** | `run-locally.md`'s calls as one script of a library (`SCRIPTS` in `scenario-run.ts` owns the list; `docs/superpowers/specs/2026-10-15-scenario-scripts.md` the causes and the fakes' rules) — publish, wait for the drain, set the product's stock (a product published a moment ago has none, and the order would end out of stock), quote, order, then either watch the order to confirmed, pack it, watch it to despatched and delivered and count the mail it sent (§5.13), cancel it and watch it to cancelled, or apply a cause `run-locally.md` names (a price ending `.01`, stock set to 0) and watch the saga refuse the order, or order to the delivery postal code `SIM-TRANSIT` and watch it stay despatched, and ask to cancel it and see the platform refuse with 422 `order.already_shipped`, or order to one of the delivery postal codes whose carrier outcome the order read cannot tell apart (`SIM-REFUSED`, `SIM-DOWN`, `SIM-SLOW`, `SIM-STRANGE`) and read the carrier simulator's own request log, filtered by the simulator, for what the carrier saw, with the order read held at confirmed, or hold a lease on the stack (§5.3) so the saga's stock or payment wait lapses in seconds and read the order end `out_of_stock` or `declined`, or, with the despatch wait shortened too, order to `SIM-STRANGE` and read the review flag it raises (§5.9) while the order stays confirmed, or order a `.09` total, wait for its stock to reserve, stop Inventory, cancel the order and read the review flag its unanswered release raises while the order read says cancelled, with the stack restored whatever happens and a Cancel that ends the wait — each step with its status, body and own correlation id, each watch saying what it waits for and what it last read; beside the steps the saga strip of §5.13, and a finished run exports as one scrubbed Markdown document | Pick the script; run as a realm user; each step that sent links to its trace; the first step that does not succeed ends the run. The run is the console's (`ScenarioRunner`, widget-workspace spec §4.4), not the page's: leaving the page leaves it going, and besides a step that fails only Cancel, a host that stops answering or a page reload ends it, while the shell's running-work indicator says which step runs and links back (widget-workspace spec §4.3, §7.2) |
| **Runbooks** | the backend's runbooks as the tool lists them, one with no script marked and its reason given; for the one opened, each alert's state from §5.8's read (`inactive`, `pending`, `firing`, `not loaded` for a rule Prometheus does not list, `unknown` where Grafana did not answer), what causing it costs and the tool's deadlines for it to fire and to clear, and the runbook's text beside, rendered from the clone as elements and never as HTML | Pick a runbook; Cause its alert (the second alert of a runbook with two, named); Undo; the confirmation §5.14 maps, pressed twice or typed; Refresh |
| **Transcript** | §5.11's entries in order: each process with its directory and exit code, each request as its `curl` with the identity and status, polled | Copy as shell script, which copies the host's rendered script rather than one built in the page, so the scrubber has the last word |

The API page keeps one behaviour from `run-locally.md` explicit: after a
successful publish it shows the drained indicator and says why an order for
that product should wait.

## 7. Data flow

```
browser (SPA, origin 5300)
   │  JSON over /api, SSE over /api/jobs/{id}/stream
   ▼
Admin.Host (127.0.0.1:5300)
   ├─ ProcessRunner ──▶ docker compose … (cwd backend)  ──▶ Docker Desktop
   │                ──▶ npm start          (cwd frontend) ──▶ ng serve :5173
   ├─ HttpClient ────▶ gateway :5000 ─▶ catalog, ordering, bff
   │             ────▶ keycloak :8080
   │             ────▶ grafana :3000 ─▶ tempo, loki, prometheus
   │             ────▶ mailpit :8025 (GET only)
   └─ ComposeService.Exec ─▶ rabbitmqctl inside the rabbitmq container
```

The SPA never calls the platform directly; §3 says why.

## 8. Security posture

The console holds realm passwords and can wipe volumes, so it is a loopback
tool and nothing else. The host binds `127.0.0.1` only, refuses to start on
any other address, and sets no CORS headers, so a page on another origin
cannot drive it. `/api` also refuses a request whose `Sec-Fetch-Site` is
anything but `same-origin`, so a page on another localhost port
(`same-site`) cannot either, nor can a link opened from outside a browser page
(`none`), which could otherwise start whatever a read runs; the cost is that an
`/api` address typed into the address bar is refused too. From a browser that
sends no `Sec-Fetch-Site`, it refuses an `Origin` whose scheme, host or port is
not the request's own. A plain link from such a browser carries neither header
and is admitted, so a handler that changes the platform is a POST or a PUT, never
a GET, but for the sink's read mark below. Every response the application produces also
forbids framing (`frame-ancestors 'none'`,
`X-Frame-Options: DENY`), because a page that frames the console makes no
cross-site request: the clicks inside the frame are the console's own. The
same Content-Security-Policy admits scripts from the console's origin only,
and the build's one inline script by the hash the host reads from the built
`index.html`, with no `'unsafe-eval'`; the smoke fails on any violation a
browser reports. There is
no login of its own. `down -v` requires the typed
confirmation, as do a projection rebuild and a dead letter's real replay or
discard. The one service change the console makes beyond Up, Down and the BFF
rebuild is a Scenario's lease (§5.3): two named changes, journaled before they
are made, always undone, and refused while anything else is taking the stack
apart.

Beside the realm passwords it knows the local stack's development defaults
(`SqlPassword`, `BffBrokerConnection`) and one broker credential it never
stores: the dead-letter operator's password, minted for one run, set before it
and cleared after it, and again at each start in case a host died mid-run
(§5.5), so the account has none between runs, as it ships.
That credential reaches the Management API only through the backend's tool;
the console never calls that API itself. The proxy accepts only URLs on the configured surfaces, so it
cannot be used as an open relay from a tab the developer left open. A loaded
adopter's manifest (§2) adds loopback origins to those surfaces and nothing
else, and none the host already reaches off the proxy, the mail sink among
them (the manifest note §5.2, §5.3).

**The phone's address.** The operator may read the console on their phone, and
only read it. The bind does not move: `tailscale serve` on the workstation ends
TLS and hands the request to the loopback listener, so only devices of the
operator's tailnet reach it. No listener, CORS header or credential is added.
Never `tailscale funnel`, which opens the same address to the internet: a
request that carries its header is refused. Never its `--tcp` forms either,
which add no header the host could tell the request by.

- The one host name beside loopback comes from the environment variable
  `PhoneAccess.Variable` names, exact and with its port, and a value that is
  not one full DNS name stops the start. No configuration source sets it, since
  the launch directory's `appsettings.json` is one. Unset, no other name is
  answered.
- By that name the host answers the `GET` routes in `PhoneAccess.Reads` and
  refuses every other route under `/api`. The list holds what a view of the
  stack needs. The stack, the queues and the map each run a read of Compose or
  the broker, as they do for the console's own page. Left out are the doctor
  and the device reads, which start programs of the workstation, the assistant,
  the workspace and its export, the mail, the realm's users and the
  transcript, which is every command the operator ran. A test walks the mapped
  routes, so a new one is refused until somebody adds it.
- A request is the phone's when it names that host **or carries a header a
  proxy adds**. `tailscale serve` picks its handler by the TLS name and passes
  the client's `Host` on as sent, so a tailnet device can say `localhost`;
  judged by its name alone it would have the whole console. This half holds
  with no name set, so any proxy put before the console is refused.
- The page's origin is admitted over `https` for those reads and nothing else.
- What a listed read answers passes the host's redactor first, a job's stream
  event by event, because a job's output and a trace's log lines are other
  programs' text and may hold a secret.

The page served there is not the workspace but a root of its own, `PhoneApp`,
which `main.ts` picks by the address it was opened at. It shows the desktop's
read-only widgets in one set order, in one column or, on a foldable opened,
two. It says once that it is a view, shows no control the host would refuse,
and neither reads nor writes the workspace. Its polls and its one job stream
stop while it is hidden. The choice of root protects nothing: the refusals
above are the host's.

That page can be installed as an app: `index.html` links a web app manifest and
its icons, which the content policy already admits as the console's own files.
There is no service worker. Chrome and Safari install without one, and one that
kept answers would show an old state of the stack as the present one, which is
worse than none. So an app opened with no connection shows the browser's error
page or, from the browser's own cache of the page's files, the notice below
with nothing read.

A page already open when the connection goes says so, with the time of the last
answer (`PhoneConnection`). A read that meets no host counts, one that the
proxy answers for a stopped host, and a jobs read left unanswered for
`JOBS_ANSWER_MS`, since a workstation asleep refuses nothing. The reads still
waiting are ended then, so every poll asks again by itself, and the trace on
screen is asked for again once there is an answer. A refusal by the host is an
answer.

Whoever holds an unlocked phone of the tailnet reads all of that, for the
console still has no login; that is why it is a view and holds no control.

The AI assistant (`2026-10-22-ai-assistant-design.md`) is the console's one
outbound surface beyond the platform. It is off unless
`Admin:Assistant:Provider` names a provider, or is left unset under
FakePlatform, which then uses the fake provider. Only the host reaches that
provider, and the operator's text and every tool result pass the host's
redactor before they go (that note's §10). The browser
still reaches the host alone. The console stores no credential for it: the
SDK resolves the operator's own (that note's §8.2).

The mail sink is one origin more that the host reaches, and it is kept off the
proxy's surfaces on purpose. Its API clears the sink and stages a failing
relay (`PUT /api/v1/chaos`), so as a surface it would put a write the platform's
tests rely on within reach of any request the proxy forwards. `MailSinkClient`
(§5.12) instead sends `GET` alone, to `Admin:MailSinkUrl` alone, on three paths
it builds itself, with the one caller-supplied part, a message id, refused
unless it is letters and digits. Linking the sink's UI instead would have cost
the correlation join, which is the screen's whole value. What the host can do
there is what its UI does when a message is opened: mark it read.

## 9. Error handling

- A platform that is down is a state, not a failure: `ServiceStatus` shows
  `Unreachable`, the operation tree shows a service as unavailable, and the
  screens keep working for what is up.
- A command that fails surfaces its exit code and the last lines of its
  output on the job, where the Stack screen shows them.
- Running work outlives the page that started it: a Scenario run, and the
  Compose job the Stack controls started, go on while another page is open,
  and the shell lists them. A host that stops answering fails the Scenario
  step in flight, which ends the run as any failed step does, the `restore`
  step still asked for; a reload of the console ends a run outright, and the
  lease's own deadline (§5.3) restores the stack it left changed.
- A failed password grant returns Keycloak's body and status.
- The proxy returns upstream status, headers and body untouched, and adds its
  own error only when the request never reached the upstream (connection
  refused, timeout), with a distinct shape the SPA renders differently:
  `outcome` is `responded`, `unreached` (no answer, including Keycloak down)
  or `tokenRejected` (Keycloak refused the identity; nothing was sent).
- The host's own errors are RFC 9457 problem details, matching the backend's
  `Common.Web.ResultExtensions` convention.

## 10. Testing

**Host** (`tests/Admin.Host.Tests`, xunit):
- `FakeProcessRunner` replays recorded `docker compose ps --format json` and
  `rabbitmqctl --formatter json` output from fixture files, and `npm start`
  output from an in-code recording in `src/Admin.Host/Fakes/FakePlatformScripts.cs`;
  `ComposeService`, `BrokerService` and `FrontendSupervisor` are tested
  against it, including the failure shapes (`docker` absent, daemon down,
  `node_modules` absent).
- Fake `HttpMessageHandler`s for Keycloak, the OpenAPI documents, Grafana
  and the gateway; `TokenService`, `ApiCatalog`, `RequestProxy`,
  `GrafanaClient` and `EventTraceService` are tested against them, including
  status passthrough and the correlation-id rules.
- Endpoint tests with `WebApplicationFactory` and the fakes, including SSE
  resume with `Last-Event-ID` and the `down -v` confirmation.
- One integration class, skipped unless Docker answers, that runs `ps`
  against the real CLI. No test starts the platform.

**SPA** (Vitest, Playwright):
- Vitest for the host client, the SSE client, the identity state and each
  widget against a mocked host client.
- Playwright smoke against the host started with `FakePlatform=true`, which
  swaps in the fakes above: every built-in page renders, Up produces a job with
  output, a proxied call shows a response, a trace renders a timeline. CI
  runs this without Docker.

**FakePlatform** is a first-class mode, not a test hook: it is how the SPA is
developed without the platform running, and how a reader of this repo sees
the console in a minute.

**The fixtures are recordings where a recording can be made.** Under
`Admin:Record=true` against a loopback stack, the host itself writes
`Fakes/fixtures` from what the live platform answered. Only a successful
answer is recorded. `FixtureRecordings` owns the list: the upstream answer
each recorded file comes from, and each file written by hand with the
reason a recording run cannot produce it. The answers kept in code
(`WorkstationRecordings`, `FakeGateway`, `FakeBff`, `FakeKeycloak` and
`FakePlatformScripts`) are outside the switch. A re-recording is reviewed as
its diff.

Every recorded byte passes through `FixtureScrubber`, which owns what is
taken out, before it is written. The gate
(`FixtureGateTests`) reads every file under `Fakes/` from the directory,
rather than from a list, and fails on anything the scrubber would still
change, on a fixture with no source named, and on a fixture the host does not
embed. Recording adds no listener and stores no credential (§8): what it
writes is the platform's answer with its credentials taken out.

## 11. CI and conventions

`ci.yml` on push and pull request: `dotnet build` and `dotnet test`; `npm ci`,
`ng lint`, `vitest run`, `ng build`, then the Playwright smoke against the
FakePlatform host. Matrix on `ubuntu-latest` and `windows-latest`, because
process-tree handling is the one platform-specific piece and Windows is the
workstation.

Conventions copied from the siblings, not re-decided: the SDK pin and analyser
policy (IDE0055 as a build error, no column alignment), `.gitattributes` with
CRLF for `.cs` and LF elsewhere, the prose style of `docs/style-guide.md`,
`CLAUDE.md` as a primer that cites owners rather than restating facts.
Harness commands, hooks, review loops and the change-locality contract are
not adopted at the start; they come when there is a PR flow to govern.

## 12. Phases

| Phase | Delivers |
|---|---|
| 0 Bootstrap | repo, solution, host skeleton with Config and loopback binding, Angular app with routing and the shell, CI, README, CLAUDE.md, `.gitattributes` |
| 1 Stack and Logs | ProcessRunner, Jobs, SSE, ComposeService, Stack and Logs screens, FakePlatform with the process fakes |
| 2 Frontend | FrontendSupervisor and its controls on the Stack screen |
| 3 API | TokenService, ApiCatalog, RequestProxy, the API screen with identity picker and history |
| 4 Broker | BrokerService and screen; the drained indicator on the API screen |
| 5 Trace | GrafanaClient, EventTraceService, the Trace screen and "Trace this call" |
| 6 Scenario | the Scenario screen: publish → wait for drain → quote → order, then watch the order to delivered, or cancel it and watch it to cancelled, with a trace per HTTP step (below) |

**Phase 6 adds no host endpoint.** Every step is a call the API screen can
already make — `POST /proxy` with the catalog's own operation and its
`run-locally.md` example body, and `GET /broker/queues` for the drain. The
BFF order reads the watches send are curated operations (§2.3), and
FakePlatform answers them with `FakeOrders` (below). Each step carries the id the previous one produced (the
product into the quote and the order, the order into the cancel and the
watches), and each HTTP step its own correlation id, so each
links to its own trace unless nothing left the console (a token Keycloak
refused, a call that never went out); the drain asks the broker and has
none. The drain is the API screen's watch, with its interval and cap, and a
projection that is not drained ends the run rather than ordering against a
price that may not be there. Drained is `run-locally.md`'s wait and no
more: the outbox publishes after the request, so an empty queue can precede
the event, and no surface says one product has been projected (§5.9 is the
same hop). A per-product readiness signal, such as a read of Ordering's price
for one product, is a `blueprint-backend` change.

A watch reads the BFF's buyer order read, the one `run-locally.md` makes by
hand, with the drain's interval and cap, until its timeline shows the step
waited for. The BFF learns from the broker, so a 404 before its first answer
is waited out; any other status ends the step, and so does an order that
ended in a cancellation the watch was not waiting for. A step's verdict rests
on the buyer's view, not the saga's (the strip also reads the saga's own state
beside it, §5.13): confirmed, despatched and delivered are what the BFF
projected, and the reservation and payment between them are on the
Trace screen. FakePlatform's `FakeOrders` moves each order it placed a step a
second, so the watches have something to watch; it is written by hand, since a
recording holds one instant of an order.

Each phase is one or more PRs; each ends with the CI green on both runners
and the Playwright smoke covering the new screen.

## 13. Non-goals

- Deployment, containers, multi-user, any listener that is not loopback. The
  phone's address (§8) is none: it reaches the loopback listener.
- Keycloak realm administration (users, clients, roles). The Keycloak console
  is linked for that. The console's changes to the realm are the two runs'
  (§5.3), each made by the backend's own block or script because that run
  needs it and Keycloak keeps no volume, so every `down` takes it away: the
  load run makes the `slo-run` client when it is missing and grants it its two
  roles, by `run-locally.md`'s own block, and the stress run's `setup()` makes
  the `stress-run` client and its users. The console edits nothing else in the
  realm, and offers no way to.
- Replacing Grafana. The Trace screen joins; Explore is one click away for
  anything deeper.
- Editing the sibling repositories. If a backend fact needed for §5.8 or §5.9
  is not observable, the change is raised there, not worked around here.
- Operating the platform from a phone. The phone's address (§8) reads a closed
  list and changes nothing.
- A native mobile app, Ionic, Capacitor. This is a desktop tool. The one thing it does for the
  mobile client is what it does for the web one, operate it: it runs the client's
  own `emulator:android` npm script and reads what a first device run fails on
  (§5.4), because `run-locally.md` step 4 has both. It starts no emulator,
  installs and launches no app, signs in on no device and holds no mobile
  code; the rest of step 4 stays by hand.
- An assistant that operates the platform, until the operator decides
  otherwise. The assistant explains, navigates and reads. It has no tool that
  changes the platform (AI assistant note §6.3, which sets the conditions for
  adding one).
