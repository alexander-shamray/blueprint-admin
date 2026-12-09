# Adopter's service manifest: the services a stack adds, as data

Status: approved direction (#1098), 2026-12-09; this note fixes the contract.
Built (#1099, #1100, #1101, #1102): the services, queues, routes and span
labels and their load checks; the Compose files of §4.5 in every Compose
line's `-f` list, with their checks and Compose's own of the model they make
(§5.7);
the readiness probe, health operations, API catalogue, proxy allow-list,
platform map, Stack screen's `ps` row names and assistant's
platform reads taking the services; the Broker screen's consumers, the
platform map's routes, queues and disagreements, the API catalogue's policies
and the Trace screen's crossed queues taking the queues and routes, a
document's operations sent to the service's own `url` when it has no
`gatewayPrefix`; the fakes' `ps` row per service and empty queue row per
queue; the Trace screen's timeline taking the span labels, between the
platform's labelled rows and its generic ones (§6); §7's read and the shell's
notice; §11's readers test for all four tables; and the process table of §4.6,
its checks, the fakes' 404 to each read, and the Scenario screen's process
strip that reads it (§6.1). Builds on the console design
(`2026-09-14-blueprint-admin-design.md`, "the spec" below) and the widget
workspace (`2026-10-21-widget-workspace-design.md`, "the workspace note"). §10
says what it changes in either; the PR that lands this note amends them in the
same change.

## 1. Intent

The console knows the platform through four compiled-in tables, each copied
from `blueprint-backend` and held to it by a drift test:

| Table | Owner here | Held by |
|---|---|---|
| Services | `PlatformServices.All` (`src/Admin.Host/Config/PlatformServices.cs`) | `PlatformServiceDriftTests`, `ComposeDriftTests` |
| Consumer queues | `PlatformQueues.Table` (`src/Admin.Host/Broker/PlatformQueues.cs`) | `QueueDriftTests` |
| Gateway routes | `GatewayRoutes.Routes` (`src/Admin.Host/Api/GatewayRoutes.cs`) | `GatewayDriftTests` |
| Span labels | `SpanRecogniser.Table` (`src/Admin.Host/Trace/SpanRecogniser.cs`) | `LiteralDriftTests` |

A team that adopts the platform runs it with services of its own beside the
platform's: a stack that adds an API, a worker and their queues. To the
console those are strangers. Their Compose rows show in the Stack screen but
have no health, their queues are on the broker but no service names them
(spec §5.15), their spans carry no label (spec §5.9), their routes read
`no gateway route`, and the proxy refuses their URLs (spec §8). The only way to
change that today is to edit this repository's code, which an adopter should
not have to fork to see their own services.

The manifest is a data file the adopter's stack supplies, named in the
console's configuration, whose rows the host merges into those four tables
once, at start. It adds; it never changes or removes a platform row. Absent,
the console is exactly what it is today.

It holds one table more, which has no compiled-in array: the processes (§4.6).
A process here is one that outlives a request and whose service maps its read
with `MapProcessState`, so it answers in the one shape blueprint-backend's
ADR-277 gives (`ProcessState`). The platform's one such process, Ordering's
saga, is read by the saga's column (spec §5.13), which sets it beside the
buyer's status, so it has no row here; Privacy's erasure request, which ADR-277
leaves with its own read, is the Erasure screen's. An adopter's processes are
known to the console only by their manifest rows.

## 2. Goals, non-goals, anti-goals

**Goals**

1. An adopter's service is listed, probed, proxied, catalogued and mapped as a
   platform service is (§6), from a manifest row and no code.
2. An adopter's consumer queue is named on the broker screen and the platform
   map with what it feeds.
3. An adopter's gateway route carries its edge policy on the API screen.
4. An adopter's message consumer gets a label in the Trace screen's timeline.
5. An adopter's long-running process is read on the Scenario screen, beside
   the saga, in the shape ADR-277 gives it.
6. Every row cites its owner in the adopter's stack, so the console restates
   the adopter's facts the way it restates the backend's (spec §1, property 2).

**Non-goals**

- **A command.** The manifest names no npm script, executable or
  `run-locally.md` line, and adds no operation: a process's `read` (§4.6) is
  a path the Scenario screen's strip reads, and adds no entry to the API
  screen's catalogue, which holds the read only where the service's own
  document does. Up, Down, logs and status
  stay the spec §2.1 lines; the Compose files a manifest names are only
  further `-f` files on each of them (§4.5), the one part of a command line
  a manifest changes, and a manifest service is only a further argument to
  the ones that already take a service name (§6).
- **Code.** No expression, template, regular expression or script: a span
  label is matched by one fixed data shape (§4.4), never a predicate.
- Changing a platform row, removing one, or reordering the tables' platform
  rows. An adopter that disagrees with a platform fact raises it with the
  backend, as the spec §13 says of this repository.
- Watching the file. It is read at start; a change takes a restart.
- Drift tests against the adopter's code. The adopter owns those facts and
  this repository has no clone of theirs; the load checks (§5) are what this
  side can hold.
- Everything the spec §13 rules out stays out: deployment, containers,
  multi-user and any listener that is not loopback; and so does what the
  spec §8 rules out, a login and a credential store.

**Anti-goals** — this fails, however well it works otherwise, if:

- a manifest can make the host reach an address off the workstation, or a
  workstation surface the spec keeps off the proxy (§5.3);
- a manifest can carry a secret;
- a bad manifest stops the console or costs a platform screen anything;
- a platform row means something different with a manifest loaded than
  without one;
- an absent manifest changes anything at all.

## 3. Where it comes from

One configuration key, `Admin:ServiceManifest`, empty by default. Empty means
absent. A path resolves against the repository root, as `Admin:BackendDir`
does (spec §5.1), so a manifest in the adopter's clone is named as
`../<their-clone>/<file>`. The host reads it once, before the first request is
served, under FakePlatform as well as against a stack.

A key set to a path with no file there is a refused manifest (§5.5), not an
absent one: the operator asked for it.

## 4. The file

JSON, UTF-8, at most 256 KiB, no comments. An unknown key anywhere is a
refusal, so a misspelt field fails loudly instead of being ignored.

```json
{
  "schemaVersion": 1,
  "owner": "acme/shop-stack deploy/console-manifest.json",
  "composeFiles": ["compose/loyalty.yml"],
  "services": [
    {
      "name": "loyalty",
      "composeService": "loyalty-api",
      "url": "http://localhost:5110",
      "openApi": true,
      "gatewayPrefix": "/api/v1/loyalty/",
      "spanService": "Loyalty.Api",
      "owner": "acme/shop-stack deploy/compose/services/loyalty.yml"
    }
  ],
  "queues": [
    {
      "name": "loyalty-order-events",
      "consumer": "Loyalty's points on paid orders",
      "service": "loyalty",
      "owner": "acme/shop-stack Loyalty.Infrastructure.Messaging.EventsQueue"
    }
  ],
  "routes": [
    {
      "method": null,
      "prefix": "/api/v1/loyalty/",
      "policy": "authenticated",
      "owner": "acme/shop-stack gateway appsettings.json, ReverseProxy:Routes"
    }
  ],
  "spans": [
    {
      "messageUrn": "urn:message:Loyalty.Contracts:AwardPoints",
      "service": "loyalty",
      "label": "Loyalty awards the points",
      "why": "The process span of the consumer of AwardPoints."
    }
  ],
  "processes": [
    {
      "name": "points-award",
      "service": "loyalty",
      "read": "/api/v1/loyalty/orders/{id}/award",
      "key": "order",
      "owner": "acme/shop-stack Loyalty.Application.Awards.PointsAwardProcess.Name"
    }
  ]
}
```

`schemaVersion` is `1`; any other value is refused. Every array may be empty
or missing. The bounds: 8 Compose files, 32 services, 128 queues, 128 routes,
64 spans, 8 processes, and 256 characters for any string.

### 4.1 A service

The fields of `PlatformService`, with two changes. `url` is a literal URL
where the record holds an `AdminOptions` selector, since a manifest row has no
configuration key of its own; it is absent for a worker with no API.
`owner` stands where `BackendNamespace` does: the record uses the namespace to
find its queues' backend constants, and a manifest queue names its service
directly (§4.2). `spanService` is the `service.name` the service's spans carry,
which a span row (§4.4) may require.

### 4.2 A queue

The fields of `PlatformQueue`. `owner` stands where `BackendSymbol` does: the
constant, in the adopter's code, that names the queue. `service` is a manifest
service's `name`.

### 4.3 A route

A row of `GatewayRoutes.Routes`, with its rules: `method` null for any method,
a `prefix` ending in `/` for a catch-all, a braced segment for any one
segment. `policy` is the gateway's edge policy as the adopter's gateway names
it, shown as text; the console enforces nothing by it (spec §8 is unchanged:
401 and 403 pass through as the gateway returned them).

### 4.4 A span label

The one shape the three labelled consume rows of `SpanRecogniser.Table`
share: a `process` span whose `messaging.masstransit.message_types` lists
`messageUrn`, and, when `service` names a manifest service, whose
`service.name` is that service's `spanService`. Its kind is always
`Consume`; `label` is the text the timeline shows and `why` is the row's
reason, as `SpanRule.Why` is. A broker other than MassTransit, or a span the
shape does not describe, gets the generic rows' decision as it does today.

### 4.5 Compose files

The adopter's own Compose files, the ones that define the containers its
services run in. Each is a path relative to the manifest's directory, which
resolves inside that directory, ends `.yml` or `.yaml`, is there at load, and
is named once. Every Compose line the console runs (spec §2.1, the Stack's
up, down, status, log follow, exec, stop, start and recreate, and the
doctor's `config` and `images` reads) adds them to its `-f` list after the
platform's file, in the manifest's order, so Compose's model, and with it
`ps` and `logs -f`, holds their containers. The Scenario's short-timeouts
file stays last on the one line that takes it, so the waits it sets are the
ones Ordering runs with. Nothing else on any line changes. The load and
stress runs' blocks are `run-locally.md`'s, run as written, and take none.

Compose resolves every relative path in a later `-f` file against the first
file's directory, here the backend's `deploy/compose/`, not the adopter's
file's own. An adopter whose file builds from or mounts its own tree writes
those paths absolute. A file that only `include:`s the adopter's own does
not escape this: the `include:` path is a relative path like any other and
is resolved against the same directory, so it is written absolute too (or
interpolated from the environment), and only then does the included file
keep its own project directory. The console reads none of this.

### 4.6 A process

A process of the adopter's that outlives a request, and whose read its
service maps with blueprint-backend's `MapProcessState` (ADR-277). The row
names the read; the strip that sends it is §6's.

- `name` is the process's name as the read answers it, `ProcessState.Process`,
  which its `business.process.overdue` series carries too.
- `service` is a manifest service's `name`; the read goes where that
  service's operations go: through the gateway when the service has a
  `gatewayPrefix`, to its `url` when it has none.
- `read` is the path the console sends a `GET` to, with one whole segment
  `{id}`, which the console fills with the instance's id, a GUID, as
  `MapProcessState`'s `{id:guid}` pattern takes it. It is a gateway path,
  under the service's `gatewayPrefix`, when the service has one, and a path
  on its `url` otherwise.
- `key` says which id the console has for the instance. Its one value is
  `order`: the id of the order a Scenario run placed, which the saga's column
  reads by too (spec §5.13). A process keyed by anything else has no id on
  any screen today, so it cannot be declared; a key comes with the screen
  that holds its id.
- `owner` is the constant, in the adopter's code, that names the process, as
  a queue's `owner` is.

The row names no state, limit or wait. The states and what each is owed are
the read's answer, and a state's limit is the adopter's `IProcessStats`, which
the backend's `StuckProcess` rule reads through the gauge: the console copies
neither, so a manifest cannot make it claim a process is late.

## 5. The checks at load

Every check of §5.1 to §5.5 runs on every load, and every failure is
collected, so one refusal names them all. Any failure refuses the whole
manifest. §5.7's runs only after those pass, since a file they refuse is not
one to hand Compose.

### 5.1 Shape

The schema of §4: required fields present, types right, no unknown key,
every bound kept. `name` and `composeService` match `[a-z][a-z0-9-]*`, since
`composeService` becomes an argument of `docker compose logs -f` (passed as
one argv element, never through a shell, as every command the host runs is),
and the pattern keeps it an identifier. A queue name matches
`[A-Za-z0-9._:-]+`, a route prefix starts with `/`, a URN with `urn:`. A
process `name` matches `[A-Za-z0-9._-]+`, and its `key` is `order`. A process
`read` starts with `/`, has no query, fragment or percent sign, and every
segment but the one `{id}` matches `[A-Za-z0-9_~-]+` with no segment `.` or
`..`, so the path the console sends is the path the row names, and no
segment can climb out of the prefix it sits under.

### 5.2 Loopback

A `url` is absolute, `http` or `https`, with no user information, no query
and no fragment, and a path of `/` or none. Its host is one of `localhost`,
`127.0.0.1` or `[::1]`, compared as written. No other name is accepted and no
name is resolved: a name that resolves to loopback today may not tomorrow,
and resolving at load and connecting later is a check the network can change
in between.

### 5.3 No surface the spec keeps off the proxy

A service `url` whose origin (scheme, host and port) is any surface the host
already knows is refused: every URL `AdminOptions` holds, `Admin:Port`'s own
origin, and every other manifest service's. `localhost`, `127.0.0.1` and
`[::1]` on one port are one origin for this check. This is what stops a manifest from
re-labelling the mail sink, which the spec §8 keeps off the proxy on purpose,
or Keycloak, Grafana, the object store or the console itself as a proxied
service.

### 5.4 Additive

- A service `name`, `composeService` or `spanService` that a platform
  service, or another manifest row, already has is a clash.
- A queue `name` that `StackServices.Platform.QueueOf` already answers for,
  parked twins included, or that another row has, is a clash.
- A route `prefix` that is the prefix of, or falls under, a platform row's
  prefix for any method the two share is a clash, as is the same overlap
  between two manifest rows. Manifest routes are placed after the platform's,
  so with no overlap the first-match order (`GatewayRoutes.PolicyFor`) gives
  every platform path the policy it has today.
- A span `messageUrn` that a labelled platform row (a step row of
  `SpanRecogniser.Table`) matches for any platform service, or that another
  row has, is a clash.
- A process `name` that another manifest row has is a clash. The platform's
  process is not a row of the table (§1), and the console holds its name
  nowhere, so no platform name is checked: a manifest process named as the
  saga is shown under its service in the process strip, never in the saga's
  column.

### 5.5 Consistent

The references `PlatformServiceDriftTests` holds for the platform, held here
for the manifest: a queue's `service`, a span's `service` and a process's
`service` name a manifest service; a service's `gatewayPrefix` is a manifest
route's `prefix`; a span row with a `service` names one that has a
`spanService`. A process's service has a `url`, since a worker with none has
no read to send; and where it has a `gatewayPrefix`, the process's `read`
falls under it and no platform route takes its `GET` first, since §5.4
judges routes per method, so the gateway routes the read to that service
and to no platform one.

### 5.6 A refused manifest degrades to the platform

A manifest that fails any check is not merged at all: the console runs on
the compiled-in tables alone, as it does with none. The host logs the path
and every failure at start, and the status read (§7) carries them. The host
does **not** refuse to start, unlike a wrong `Admin:BackendDir`, because a
wrong clone leaves nothing to operate and a bad manifest leaves the whole
platform.

**Rejected: merging the rows that pass.** A route kept without its service,
or a queue without the service it names, describes half a stack, and the
operator cannot tell which half from the screens. All or nothing keeps a
refused manifest and an absent one the same behaviour, with the reason one
read away.

### 5.7 The Compose model

Against a stack, once §5.1 to §5.5 pass and before the first request,
the host asks Compose for the model twice, with the doctor's
`config --format json` line: from the platform's file alone, and with the
manifest's Compose files after it. The manifest is refused, as by any check,
when Compose cannot read the platform's file (the files went unchecked),
refuses the files, or answers a merged model that holds any entry of the
platform's other than as it is: a service, network or volume the platform's
model has, compared as a JSON value, or a top-level value such as the
project's `name`. The files add containers; one that changes the platform's
would make a platform row mean something different (§2's anti-goals), and
one Compose refuses would fail every Compose line, the platform's included.
The check holds the files as they were at start, as the manifest itself is
read once (§2's non-goals): Compose reads them again on every line, so a file
edited or removed later reaches the next line unchecked, and is checked again
only at the next restart. The fakes have no Compose, so they run the checks
of §5.1 to §5.5 alone (§8).

## 6. The merge

The four compiled-in arrays stay exactly as they are: they are the drift
gate's subject, and the drift tests read them alone, with or without a
manifest. At start the host builds one merged view of each table, the
platform's rows first and the manifest's after, in file order, and every
reader at run time takes the merged view. The span table is the one
exception to that order: it is first-match, and its generic rows decide any
`process` span, so a manifest's span rows sit after the platform's labelled
consume rows and before its generic ones, where the platform's own labels
still match first (§5.4 keeps a manifest URN off every labelled platform
row). Built once, it is never written again. The process table has no
compiled-in array to merge with, so its view is the manifest's rows alone, in
file order, and empty without one.

What a manifest row gets, by the reader that enumerates it today (spec §5.1,
§5.5, §5.9, §5.15), and by the one §6.1 adds (spec §5.13):

| Reader | A manifest service, queue, route, span or process row |
|---|---|
| Stack screen | its `ps` row, already there, now named; `logs -f` on its `composeService` |
| Readiness probe and health operations | `GET /health/ready` on its `url` |
| Proxy allow-list | its `url`'s origin |
| API catalogue (§5.7) | its `/openapi/v1.json`, read with the realm token, when `openApi` is true; its routes' policies |
| Broker screen | its queues' consumer text |
| Platform map (§5.15) | its node, the routes that reach it, the queues it consumes |
| Trace (§5.9) | its spans' labels |
| Scenario screen (§5.13), from §6.1 | its processes' state, in the process strip, by the run's order id |
| The assistant's reads (`AdminReadTools`) and the MCP route | what the endpoints they mirror return, since they mirror them |

What it does not get: a Scenario lease (spec §5.3, whose service changes are
`run-locally.md`'s causes alone), a runbook, a golden signal (`GoldenSignals`
is copied from the backend), a dead-letter replay (the backend's tool and its
drift test name the platform's queues), and a recording (`Record` writes the
fixtures `FixtureRecordings.cs` names, which are the platform's; with Compose
files loaded, Compose's lines match none of its recordings, whose `-f` list is
the platform's file alone, so `Record` writes no Compose answer that holds the
adopter's containers). A manifest
queue's parked twins resolve to its row and carry its consumer text, as a
platform queue's do (`ParkedQueues.EndpointOf`), and link no runbook: the
link a parked queue carries is the backend's runbook, and the manifest names
no base address for the adopter's.

Its `composeService` is a service of the Compose model the console runs:
`Admin:ComposeFile` with the manifest's Compose files after it (§4.5). One
that model does not have is shown as the platform map shows any table row the
running side lacks (spec §5.15): said, not resolved.

### 6.1 The process strip

Built (#1102): the rows reach the SPA in §7's read, each with the URL of its
read, and sit in the Saga strip widget below the saga's column; the Scenario
export carries them (§12). Beside the saga's column on the
Scenario screen, one row per manifest process whose `key` the run holds,
which for `order` is every run that has placed an order. Each poll of a watch
(spec §5.13's order read) reads each process too, whether or not the catalog
holds the saga's read: one `GET` of its `read` with
`{id}` filled, sent as the identity the run sends as and under the step's
correlation id, and belonging to no step, as the saga's read is (spec
§5.13). With no manifest, or one with no processes, the strip is absent and
the screen is what it is today.

A row shows what the read answered, in the shape `ProcessState` gives it:
`state`, `since` and `waitsFor`, the codes as the service wrote them. `since`
is the platform's clock, when the instance entered the state; a null `since`
is said as unknown, never replaced by the console's. A 404 is *no instance
kept*, which `MapProcessState` answers wherever none is, an instance its
service removed on finishing and an id it never saw alike, and the strip
words it so. An answer whose `process` is not the
row's `name`, a body not of that shape, a refusal (401 and 403 pass through
as the service or gateway returned them, spec §5.7) or any other failure is
*unreadable*, never a state and never a failed run. The members a service
adds beside the shared ones are not shown: the console knows no service's
own words.

The strip marks no process late. A state's limit is the adopter's, and the
backend's `StuckProcess` rule, over `business.process.overdue`, is what says
an instance stayed too long; the row names that rule as where to look, as
the saga's strip names its runbook. The saga's own stall mark
(`STALL_AFTER_MS`) is not carried over: it rests on the order statuses the
saga ends in, and a manifest row names no state a process ends in (§4.6).

## 7. Status

`GET /api/manifest` answers `{ "state": "absent" | "loaded" | "refused",
"path", "counts", "errors", "processes" }`: the counts per table for a loaded
manifest, every failure of §5 for a refused one, and a loaded one's processes,
each with the URL its read is sent to, for the strip of §6.1. The shell shows a refused manifest as
one notice naming the path and linking the read; a loaded one is quiet.
Nothing in the manifest is a secret, so the read holds the path and the
failures whole.

## 8. FakePlatform

The fakes load the manifest through the same checks, but §5.7's, which needs
Compose. Every fake Compose answer is keyed on the `-f` list with a loaded
manifest's Compose files in it, as the stack's lines carry them (§4.5). They
answer a loaded manifest's rows generically, with no recording: `ps` a running
row per service, `/health/ready` 200 per `url`, depth 0 and no bindings per
queue, an OpenAPI document with no paths per `openApi` service, and 404, no
instance kept, to each process's read. So every
screen renders a manifest service with no stack, as `CLAUDE.md` asks of every
endpoint; the process strip's states are a Playwright route's, as the saga's
disagreeing pair is (spec §5.13), since a generic answer invents none.

## 9. Security

The spec §8 holds unchanged in substance: loopback binding, no CORS header,
the `Sec-Fetch-Site` rule, the framing denial, no login.

- **It adds only loopback surfaces.** §5.2 bounds every URL the manifest can
  add to the workstation, and §5.3 keeps it off every surface the host
  already reaches. The host's outbound reach beyond the workstation is still
  the assistant's provider alone.
- **It is not a credential store.** No field holds a credential, a URL with
  user information is refused, and an unknown key is refused, so none can be
  added beside the schema.
- **It is not code.** Every row is data in a fixed shape; nothing in it is
  run, evaluated or passed to a shell. The Compose files it names (§4.5) are
  the adopter's Compose, which the console never reads but hands to Compose,
  each path one argv element, on the lines it already runs.
- **Who writes it.** A manifest in an adopter's clone is text the operator
  may not have written, so the checks assume it hostile. What a hostile one
  can do, all checks passed, is point a proxied service at a loopback port
  the host does not already know; a request the operator sends there carries
  the realm token they chose, a 300-second local development token, as a
  request to a platform service does. The API screen shows the URL each
  request goes to. A process's `read` adds no surface: it goes to its
  service's `url` or under its service's `gatewayPrefix` as a `GET` no
  platform route takes (§5.5), its path cannot climb out of either (§5.1), and
  it sends the identity the Scenario run already sends as. A Compose file it
  names starts whatever containers it defines, on the operator's next Up, with what Docker grants any container;
  that is what adopting a stack is, and the console bounds it only as far as
  it can: the files sit inside the manifest's directory (§4.5), changed
  nothing of the platform's model when the host started (§5.7), and are
  added only where the operator set `Admin:ServiceManifest`.
- The assistant's tool results carry manifest rows like any other read, so
  they pass the host's redactor (AI assistant note §10) like any other.

## 10. What this changes elsewhere

- **The spec, §2.** What the console operates: the platform, and, where
  `Admin:ServiceManifest` names one that loads, the services an adopter's
  manifest adds, each listed and mapped, each with a `url` probed and
  proxied, and none started or stopped by a command of its own; the spec's
  §2.1 Compose lines carry its Compose files in their `-f` list (§4.5).
- **The workspace note, §2's anti-goals.** "No new surface the host reaches"
  gains a second exception beside the assistant's provider: the loopback
  services a loaded manifest names. They are the stack's surfaces, not the
  workspace's, and a widget still reads them only through existing `/api`
  reads (that note's §9).
- **Not reopened.** No non-goal of the spec §13 moves, nor what its §8 rules
  out: no deployment, login, listener or credential store, and no edit to a
  sibling.

The spec's §5.1 table and §5.10 endpoint list gained `Admin:ServiceManifest`
and `GET /api/manifest` in the change that built them, and its §5.13 the
process strip (§6.1) in the change that built that.

## 11. Testing

- Host tests: one refusal per check of §5; an absent manifest leaves each
  merged table equal to its compiled-in array; a refused one does too; a
  loaded one puts the platform's rows first and the manifest's after (the
  span table's between its labelled and generic rows, where a manifest label
  is reached), and `GatewayRoutes.PolicyFor` answers every platform path as
  it did; every Compose line carries a loaded manifest's Compose files after
  the platform's file and differs in nothing else, and §5.7's model check
  refuses a changed platform entry and a file Compose refuses.
- A test whose subject is the readers, not what they found: outside the
  merge, the load checks of §5 and the drift tests, no code names the four
  compiled-in arrays, so a new reader cannot skip the manifest silently.
- The Playwright smoke runs the fakes with a fixture manifest and finds its
  service on the Stack screen and the platform map.
- With the process strip: host tests of §4.6's checks, one refusal each; unit
  tests of the strip's reading of a state, a null `since`, a 404, a `process`
  that is not the row's and a refusal; and a Playwright spec that finds a
  fixture process on the Scenario screen, its state answered by a route.

## 12. Left to the builder

The merged view's type and name; the fakes' exact answers within §8; where in
the shell the refused-manifest notice sits; whether the fixture manifest of
§11 lives under `tests/` or beside the fakes; how the process strip (§6.1)
reaches the SPA, whether in an existing read or one of its own, and where on
the Scenario screen it sits beside the saga's column; and whether the
Scenario export carries its rows.
