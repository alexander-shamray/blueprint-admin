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
strip that reads it (§6.1); and the scenario table of §4.7, its checks
(§5.8), its part of §7's read and the shell's notice, and the Scenario library
that runs it (§6.2) (#1113). Builds on the console design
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

And it holds the adopter's scenarios (§4.7), which no table of the console
holds: the Scenario screen's library is code (`SCRIPTS` in `scenario-run.ts`),
and walks the platform's order alone. A stack that adds services has flows of
its own, across its services and the platform's. Writing them into `SCRIPTS`
would put an adopter's flows into this repository, and running an adopter's
script in the host would make the manifest code. So a scenario is data: an
ordered list of steps, each one of the few things the screen already does for
the platform, which the screen's own runner takes.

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
7. An adopter's flow is walked on the Scenario screen, listed beside the
   platform's scripts and run by the same runner, so its transcript, strips
   and export are a platform script's (§4.7, §6.2), from manifest rows and no
   code.

**Non-goals**

- **A command.** The manifest names no npm script, executable or
  `run-locally.md` line, and adds no operation: a process's `read` (§4.6) is
  a path the Scenario screen's strip reads, and adds no entry to the API
  screen's catalogue, which holds the read only where the service's own
  document does. Up, Down, logs and status
  stay the spec §2.1 lines; the Compose files a manifest names are only
  further `-f` files on each of them (§4.5), the one part of a command line
  a manifest changes, and a manifest service is only a further argument to
  the ones that already take a service name (§6). A scenario's `cause` step
  (§4.7) names a runbook the backend's game-day tool lists, and runs the
  spec §5.14 lines for it, the Runbooks screen's; it adds no line, and its
  `call` steps send only operations the API catalogue already holds.
- **Code.** No expression, template, regular expression or script: a span
  label is matched by one fixed data shape (§4.4), never a predicate, and a
  scenario step is one of four fixed kinds whose every value is a literal or
  a named answer of an earlier step (§4.7), never text filled in by
  substitution.
- Changing a platform row, removing one, or reordering the tables' platform
  rows. An adopter that disagrees with a platform fact raises it with the
  backend, as the spec §13 says of this repository.
- **An adopter's runbooks and dashboards.** The manifest names neither, so
  the console links none of them: a manifest queue's parked twins carry no
  runbook link (§6), and a manifest service no dashboard link on any
  screen. The adopter keeps its alert rules, runbooks and dashboards beside
  the platform's, and its operator reaches them outside the console. A field for
  them is a new `schemaVersion` (§4), not a key an adopter adds ahead of it,
  since §5.1 refuses a key §4 does not name (#1152).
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
refusal, so a misspelt field fails loudly instead of being ignored: of the
whole manifest, but for one inside a scenario, which refuses that scenario
(§5.8).

```json
{
  "schemaVersion": 2,
  "name": "acme-shop",
  "owner": "acme/shop-stack deploy/console-manifest.json",
  "composeFiles": ["compose/loyalty.yml"],
  "services": [
    {
      "name": "loyalty",
      "composeService": "loyalty-api",
      "url": "http://localhost:5120",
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
  ],
  "scenarios": [
    {
      "name": "points-under-lag",
      "title": "Points awarded while the outbox lags",
      "intro": "Cause outbox growth, publish a product, order two of it, wait for Loyalty's award process to finish and its points to read 20, then restore.",
      "owner": "acme/shop-stack docs/flows/points-award.md",
      "steps": [
        { "id": "lag", "kind": "cause", "runbook": "outbox-growth", "within": 300 },
        { "id": "publish", "kind": "call", "operation": "catalog:PublishProduct", "as": "demo", "save": { "product": "" } },
        {
          "id": "place",
          "kind": "call",
          "operation": "ordering:PlaceOrder",
          "as": "demo",
          "set": [
            { "field": "items.0.productId", "from": "product" },
            { "field": "items.0.quantity", "value": 2 }
          ],
          "save": { "order": "" }
        },
        { "id": "awarded", "kind": "wait", "process": "points-award", "state": "Awarded", "within": 120 },
        {
          "id": "points",
          "kind": "wait",
          "operation": "loyalty:GetAward",
          "as": "demo",
          "path": { "id": { "from": "order" } },
          "expect": 200,
          "field": "points",
          "equals": 20,
          "within": 60
        },
        { "id": "unlag", "kind": "restore", "runbook": "outbox-growth", "within": 300 }
      ]
    }
  ]
}
```

`schemaVersion` is `1` or `2`; any other value is refused. `2` adds `name`
and `scenarios` (§4.7), which a `1` may not hold, so a manifest says which
step kinds it was written for: a step kind added later comes with a later
version, never under an existing one, and a console that does not know a
version refuses it by its number rather than by an unknown key. `name` is
the manifest's own, required at `2`, and marks its scenarios in the library
(§6.2). Every array may be empty or missing. The bounds: 8 Compose files, 32
services, 128 queues, 128 routes, 64 spans, 8 processes, 16 scenarios of at
most 32 steps each, and 256 characters for any string but a scenario's
`intro`, which may take 1024.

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

The files add containers and change none of the platform's (§5.7), with one
exception, which blueprint-backend's ADR-288 prescribes: a service on the
platform's Redis declares its Redis user in a `.conf` file of its own, which
its file mounts read-only into both of the platform's Redis services, in the
directory their `users.conf` includes
(`deploy/compose/rabbitmq/README.md` there, *Give it a Redis user*). That
mount, on those two services, is the one change of a platform service a
manifest's file may make; `ComposeModelCheck.RedisUserServices` and
`RedisUserDirectory` name them.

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

### 4.7 A scenario

A walk of the Scenario screen over the adopter's services and the platform's,
taken by the runner that takes `SCRIPTS` (§6.2). It names no script, command
line or template: each step is one of four kinds, and each kind is a thing
the screen already does for the platform.

- `name` matches `[a-z][a-z0-9-]*` and is the scenario's id within the
  manifest. The library holds it as `<manifest name>/<name>`, so it never
  shares an id with a platform script, whose `ScriptKey` holds no `/`.
- `title` and `intro` are the library's line and the page's sentence, as a
  `Script`'s are, and are shown as text, never as markup.
- `owner` is where in the adopter's stack the flow is written down.
- `steps` is the list, in order, at least one. Each step has an `id`,
  matching `[a-z][a-z0-9-]*` in at most 32 characters and named once per
  scenario, which names the step in the transcript and the export and makes
  its correlation id `scenario-{run}-{id}`, the shape `stepCorrelationId`
  gives a platform step's; and a `kind`, one of the four below.

**`call`** sends one operation the API catalogue holds, named by its catalogue
id in `operation` (`<source>:<operationId>`, as `SCENARIO_OPERATIONS` names
the platform's): a platform service's or a manifest service's alike.

- `as` is a realm user `GET /identity/users` lists (spec §5.6), the identity
  the step sends as; absent, it is the run's own user, the one the page's
  picker chose, which every read beside a step sends as (§6.1, spec §5.13).
- The body is the operation's `exampleBody` (the platform's from
  `RunLocallyExamples`, a manifest service's from its own document), with
  each `set` entry applied in order: `field`, a path into the body (below),
  set to `value`, a JSON string, number, boolean or null, or to `from`, the
  name of a value an earlier step saved. Where the operation carries a
  `commandId` (`hasCommandId`), a fresh one is put in the body on every send
  before `set` applies, as `withFreshCommandId` does for a platform step,
  since the platform keys a command's idempotency on it and a second run
  would otherwise replay the first. An operation with no example takes no
  `set`, and sends no body.
- `path` and `query` fill the operation's path and query parameters by name,
  each with a `value` or a `from`, as `set` does; a required path parameter
  left unfilled is the step's failure, never the placeholder sent as text.
- `expect` is the status the answer must carry, 100 to 599; absent, any 2xx.
  A 401 or 403 is the gateway's or the service's answer, passed through
  (spec §5.7), and fails the step unless `expect` names it.
- `save` maps a name to a path into the answer's body, the empty path being
  the whole body, as a publish's or a place-order's bare GUID is
  (`idFrom`). A saved value is a JSON string or number; an answer with none
  at the path fails the step.

**`wait`** reads until a value is reached, at the drain's interval
(`DRAIN_POLL_MS`), for `within` seconds, 1 to 600, and fails naming the last
thing it read when they run out. It reads one of two things:

- a process: `process` names a manifest process (§4.6), and `state` is the
  code its answer's `state` must reach, read as the process strip reads it
  (§6.1) with the id its `key` names. *No instance kept* and *unreadable*
  are read again, never a reached state;
- an operation: `operation`, `as`, `path`, `query` and `expect` as a
  `call`'s, sent with no body, whose answer's `field`, a path, must equal
  `equals`, a JSON string, number, boolean or null, compared as JSON. A 404
  before the first answer that is `expect` is read again, as the order read
  waits out a BFF that has not yet learned of the order (`ScenarioWaits`);
  any other answer that is not `expect` ends the step as it was answered,
  and is never read again.

**`cause`** is the game day's cause of `runbook`, a runbook the backend's
`tools/game-day` lists (spec §5.14), with `phase` where the step names one of
its phases; it is sent as the Runbooks screen sends it, and ends when the
cause's job does, within `within` seconds. Its confirmation is the
catalogue's: a phase that takes `confirm` or `typed` is confirmed on the
Scenario page before Run, as the Runbooks screen confirms it, and the host
decides from its own read of the catalogue (`GameDayService.ConfirmationFor`),
so a scenario cannot make a cause easier to confirm than the tool made it.

**`restore`** is that runbook's restore, ending when its job does, within
`within`. Every `cause` is followed, later in the list, by a `restore` of its
runbook, and the runner takes each restore whatever happened before it, as
it takes a lease's `restore` step: a failed step or a Cancel skips to the
restores, and a restore that fails fails the run.

**A path** into a JSON body is segments joined by `.`, each a member name
matching `[A-Za-z0-9_-]+` or a decimal array index, at most 8; the empty path
is the whole body. `set` writes an existing member, or adds one to an object
the path reaches, and fails the step where the path reaches no object; it
never creates an array or an element.

**The run's order.** A value saved as `order` is the run's order id, which a
platform script's `order` step sets. The saga's column and the process strip
read by it (spec §5.13, §6.1) from the step that saved it on, and a process
`wait` needs it, since `order` is the one key a process row takes (§4.6). A
scenario that saves no `order` has no strip, and its export says so where a
platform script's carries the strip.

What a scenario does not get:

- **A lease** (spec §5.3). A lease's changes are `run-locally.md`'s causes of
  the saga's branches, in a code-owned table (`ScenarioControl.Table`), and a
  manifest adds none. A stack change an adopter's flow needs is a game-day
  cause, which the backend's tool owns and the Runbooks screen already runs.
  Spec §5.3's *Scenario service control* says a Scenario changes a service
  only by that table, and that a change to its rules is a change to that
  paragraph first, so the change that builds the `cause` step amends it
  before its code (§10).
- **A drain, carrier, review, reservation or mail step.** Each reads a platform
  fact a code-owned table copies here (the projection queue, the carrier
  simulator's log, Ordering's review reasons, Inventory's reservation read,
  the mail templates), so it is the platform's; an adopter's equivalent is a
  `wait` on its own read.
- **A late mark.** A `wait` that runs out fails its step, which is the
  adopter's own claim about its own flow; the process strip still marks no
  process late (§6.1).

## 5. The checks at load

Every check of §5.1 to §5.5 runs on every load, and every failure is
collected, so one refusal names them all. Any failure refuses the whole
manifest. §5.7's runs only after those pass, since a file they refuse is not
one to hand Compose. A scenario's own checks are §5.8's, and refuse that
scenario alone.

### 5.1 Shape

The schema of §4: required fields present, types right, no unknown key,
every bound kept. Of `scenarios`, this is the array and its bound alone; what
each scenario holds is §5.8's. The manifest's `name` and a service's `name`
and `composeService` match `[a-z][a-z0-9-]*`, since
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
  `SpanRecogniser.Table`) matches for any platform service is a clash. So is
  one another row has, unless both rows name a `service` and the two differ:
  each row then takes its own service's spans alone (§4.4).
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
read away. A scenario is the one row this does not bind, since it describes
no part of the stack (§5.8).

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

The one exception is §4.5's Redis user mount. A platform Redis service of
`ComposeModelCheck.RedisUserServices` is held as it is when every key of it
but `volumes` is, every mount of its own is still among the merged
service's, in any order, and each mount the merged service adds is a bind,
read-only, whose target is a file ending `.conf` straight under
`RedisUserDirectory`. Anything else on those services, a writable mount, one
in a subdirectory or one that replaces the platform's own `users.conf`
included, is a change like any other.

The check holds where the mount goes, never what the mounted file says: the
console reads neither an adopter's Compose files nor what they mount (§9).
Redis runs every directive of an included file, not only ADR-288's one
`user` line, so a file that also sets a `dir`, a `port` or a user reaching
every key changes what the platform's Redis does without any change
Compose's model shows; the backend's README bounds the file by telling its
writer to change nothing but the two names and the password, and so does
this note. A `.conf` Redis cannot parse, or one declaring a user a platform
file already declares, stops both instances at the next Up, and the
platform's services on them with them, as that README warns. Each is the
adopter's file, bounded only as §9 bounds any file of theirs.

The check holds the files as they were at start, as the manifest itself is
read once (§2's non-goals): Compose reads them again on every line, so a file
edited or removed later reaches the next line unchecked, and is checked again
only at the next restart. The fakes have no Compose, so they run the checks
of §5.1 to §5.5 alone (§8).

### 5.8 A scenario

Each scenario is checked on its own, once the manifest has passed the checks
above, and each one's failures are collected, so one read names them all. A
scenario that fails cannot be run: the library lists it with its failures
(§6.2), and §7's read and the shell's notice name it; the manifest's tables
and its other scenarios load as they would without it. A refused manifest has no
scenarios, as it has no rows.

- **Shape.** The schema of §4.7: no unknown key, every bound kept, and each
  step holding its kind's fields and no other kind's. A `wait` holds
  `process` and `state`, or `operation`, `field` and `equals`, never parts of
  both. A scenario's `name` and a step's `id` match §4.7's pattern; a saved
  name matches `[A-Za-z][A-Za-z0-9_]*`; `operation` is two halves joined by
  `:`, each matching `[A-Za-z0-9._-]+`; `as` matches `[A-Za-z0-9._@-]+`; a
  `runbook` is a name `GameDayService.IsRunbookName` takes, and a `phase`
  matches `[A-Za-z0-9._-]+`; `within` is
  a whole number of seconds from 1 to 600 and `expect` a status from 100 to
  599; every path is §4.7's.
- **Additive.** A scenario `name` another scenario of the manifest has is a
  clash. None can clash with a platform script, whose key holds no `/`
  (§4.7), so the host holds no copy of `ScriptKey`.
- **Consistent.** A `from` names a value a step before it saves; a process
  `wait` names a manifest process, after a step that saves its `key`'s value,
  `order`; every `cause` has a `restore` of its runbook after it, every
  `restore` a `cause` before it, and no runbook is caused twice in one
  scenario.

What the load cannot know is checked when the scenario is chosen on the
page, against the reads the page makes anyway: whether the catalogue holds
each `operation` and has it available, whether `GET /identity/users` lists
each `as`, whether the game-day catalogue lists each `runbook` and `phase`,
and whether each `set` reaches into its operation's example. Those reads
change without a restart (a document reloads, a runbook is added to the
clone), so a scenario that fails one is said not to be able to start, with
the reasons, as `resolveOperations` says it of a platform script; the rest
of the library still runs.

**Rejected: refusing the whole manifest for one bad scenario.** §5.6 refuses
the whole because a table merged in part describes half a stack. A scenario
describes no part of the stack; it walks the tables. Leaving one out changes
no screen's view of a service, queue, route, span or process, and refusing
the manifest for it would take the adopter's services off every screen for a
mistake in one flow.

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
file order, and empty without one. Nor has the scenario table: the platform's
scripts are code in the SPA, not a table the host merges, so the host's view
is the manifest's scenarios in file order, each with what §5.8 found in it,
and the page lists them after the platform's and runs only those §5.8
passed (§6.2).

What a manifest row gets, by the reader that enumerates it today (spec §5.1,
§5.5, §5.9, §5.15), and by the ones §6.1 and §6.2 add (spec §5.13):

| Reader | A manifest service, queue, route, span, process or scenario row |
|---|---|
| Stack screen | its `ps` row, already there, now named; `logs -f` on its `composeService` |
| Readiness probe and health operations | `GET /health/ready` on its `url` |
| Proxy allow-list | its `url`'s origin |
| API catalogue (§5.7) | its `/openapi/v1.json`, read with the realm token, when `openApi` is true; its routes' policies |
| Broker screen | its queues' consumer text |
| Platform map (§5.15) | its node, the routes that reach it, the queues it consumes |
| Trace (§5.9) | its spans' labels |
| Scenario screen (§5.13), from §6.1 | its processes' state, in the process strip, by the run's order id |
| Scenario screen's library, from §6.2 | its scenarios, listed after the platform's scripts and taken by their runner |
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
no base address for the adopter's (§2, *Non-goals*).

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

### 6.2 The library

Built (#1113). The scenarios reach the SPA in §7's read, as the
processes do, each as §4.7 writes it. The Scenario screen's picker lists the
platform's scripts first, in `SCRIPT_KEYS`'s order, then the manifest's
scenarios, each `title` marked with the manifest's `name`, so a reader never
takes an adopter's flow for the platform's. A scenario §5.8 refused is listed
there too, with its failures, and cannot be chosen to run.

A chosen scenario is resolved against the page's reads (§5.8); before Run the
page names what it will cause, with each cause's confirmation, as it names a
lease's changes (spec §5.3). Run takes it through the runner that takes a
platform script, so what a platform run gets, it gets:

- a row per step in the step list, titled by its kind and `id`, with the
  status, request, detail and body a platform step's row has;
- each `call` and operation `wait` sent through the host's proxy as a
  platform step's sends are, under `scenario-{run}-{id}`, with the token
  clock read before each (spec §5.6), so the transcript holds them (spec
  §5.11) and the Trace screen finds them by their id;
- the strip, once a step has saved `order`: at each poll of a `wait`, the
  BFF's order read, the saga's read and each process's read, sent as a
  platform watch's poll sends them and belonging to no step (spec §5.13,
  §6.1). A platform watch's poll is the BFF read itself; a scenario's `wait`
  reads something else, so here the BFF read is a request of its own, and a
  process `wait` takes its value from its process's read in the same poll
  rather than sending that read twice;
- Cancel, which ends the polls and sends nothing more but the restores;
- the export (spec §5.13), the platform script's document: the scenario's
  title marked with the manifest's `name`, its steps, the strip where the run
  saved an order, each step's trace by its correlation id, and the mail
  section's line for a script with no `mail` step, which a scenario never has
  (§4.7).

A scenario is not a platform script and claims nothing of one: the page
says, beside a chosen scenario, that its steps are the adopter's, from the
manifest's `owner` and the scenario's.

## 7. Status

`GET /api/manifest` answers `{ "state": "absent" | "loaded" | "refused",
"path", "counts", "errors", "processes", "name", "owner", "scenarios" }`: the
counts per table for a loaded manifest, every failure of §5 for a refused one,
a loaded one's processes, each with the URL its read is sent to, for the strip
of §6.1, and what the library of §6.2 takes from a loaded one: the manifest's
`name`, its `owner` for the note beside a chosen scenario, and each scenario as
§4.7 writes it with the failures §5.8 found in it, none for one that loads. The shell shows a refused manifest as one notice naming the
path and linking the read, and a loaded one with a refused scenario as one
notice naming each such scenario; a loaded one with none is quiet.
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

A scenario loads through §5.8's checks under the fakes too, and the fakes add
nothing for it: it runs against them as a platform script does, its platform
operations answered as the fakes answer the platform's scripts and its causes
and restores as `RunbookRecordings` answers the Runbooks screen's. A manifest
operation is in no fake document, whose paths are empty, so a scenario that
calls one is said not to be able to start (§5.8), which is what the fakes can
truthfully say of it.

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
  nothing of the platform's model when the host started but by a read-only
  Redis user mount on its two Redis services, whose file the console does
  not read and Redis runs whole (§5.7), and are
  added only where the operator set `Admin:ServiceManifest`.
- **A scenario adds no reach.** Its `call` and `wait` steps send only
  operations the catalogue already holds, through the proxy and its
  allow-list, as the API screen and the platform's scripts send them; its
  `as` names an identity the host already holds, and holds no password; its
  causes are the game day's, confirmed as the Runbooks screen confirms them
  (§4.7), under `ComposeGate` as theirs are (spec §5.14). What a hostile
  scenario can do is send, as a realm user, what the operator could send from
  the API screen, when the operator presses Run on it. A `value` is a body
  field the scenario sends, shown in the transcript and the export and
  passed through `FixtureScrubber` with them, as every body is.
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
process strip (§6.1) in the change that built that. Its §5.13 gains the
library's manifest scenarios (§6.2), and its §5.10 row for `GET /manifest`
their part of the read, in the change that builds them; and its §5.3,
*Scenario service control*, gains, before that change's code, the one
service change a Scenario makes outside `ScenarioControl.Table`: a manifest
scenario's game-day `cause` and `restore` (§4.7), run as §5.14's jobs under
`ComposeGate`, never under a lease.

## 11. Testing

- Host tests: one refusal per check of §5; an absent manifest leaves each
  merged table equal to its compiled-in array; a refused one does too; a
  loaded one puts the platform's rows first and the manifest's after (the
  span table's between its labelled and generic rows, where a manifest label
  is reached), and `GatewayRoutes.PolicyFor` answers every platform path as
  it did; every Compose line carries a loaded manifest's Compose files after
  the platform's file and differs in nothing else, and §5.7's model check
  refuses a changed platform entry and a file Compose refuses, loads §4.5's
  Redis user mount, and refuses every other change of a Redis service; a
  drift test holds `RedisUserServices` and `RedisUserDirectory` to the
  backend's Compose tree and `users.conf`.
- A test whose subject is the readers, not what they found: outside the
  merge, the load checks of §5 and the drift tests, no code names the four
  compiled-in arrays, so a new reader cannot skip the manifest silently.
- The Playwright smoke runs the fakes with a fixture manifest and finds its
  service on the Stack screen and the platform map.
- With the process strip: host tests of §4.6's checks, one refusal each; unit
  tests of the strip's reading of a state, a null `since`, a 404, a `process`
  that is not the row's and a refusal; and a Playwright spec that finds a
  fixture process on the Scenario screen, its state answered by a route.
- With the scenarios: host tests of §5.8, one refused scenario per check
  that leaves the manifest loaded and its other scenarios listed, a version
  `1` holding `scenarios` refused whole, and a clash named; unit tests of a
  path's reach (`set`, `save`, `field`), a `from` filled from an earlier
  answer, an `expect` met and missed, a `wait` reached, timed out and fed
  *no instance kept*, a restore taken after a failed step and after a
  Cancel, and a scenario that cannot start naming each missing read; and a
  Playwright spec that runs a fixture scenario against the fakes, its
  process `wait` answered by a route and a cause and restore of a recorded
  runbook, and finds its transcript lines, its strip and its export.

## 12. Left to the builder

The merged view's type and name; the fakes' exact answers within §8; where in
the shell the refused-manifest notice sits; whether the fixture manifest of
§11 lives under `tests/` or beside the fakes; how the process strip (§6.1)
reaches the SPA, whether in an existing read or one of its own, and where on
the Scenario screen it sits beside the saga's column; and whether the
Scenario export carries its rows. For the scenarios: how the runner holds a
platform script and a scenario side by side, the step rows' exact titles,
how the picker sets the manifest's scenarios apart from the platform's
scripts, and how the page asks a cause's confirmation before Run.
