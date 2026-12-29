# blueprint-admin

A local admin console for [`blueprint-backend`](https://github.com/alexander-shamray/blueprint-backend):
one page that runs, stops, observes and exercises the platform, doing verbatim
what the workspace's `run-locally.md` says a developer does by hand.

It runs on the developer's workstation, binds loopback only, and holds the
realm passwords, so it is never deployed and never shared. The design is
`docs/superpowers/specs/2026-09-14-blueprint-admin-design.md`.
[`docs/FEATURES.md`](docs/FEATURES.md) lists what it does, each line with its
owner, and [`docs/TECH-STACK.md`](docs/TECH-STACK.md) what it is built with.

## Prerequisites

Docker Desktop, the .NET SDK pinned in `global.json`, the Node version in
`.nvmrc`, and the two sibling clones beside this one:

    ../blueprint-backend    alexander-shamray/blueprint-backend
    ../blueprint-frontend   alexander-shamray/blueprint-frontend

A NuGet restore and the console's `npm ci` also need `GITHUB_PACKAGES_TOKEN`,
a GitHub token with `read:packages`: the assistant's core is
blueprint-backend's package on GitHub Packages and its browser client
blueprint-frontend's, and the registry asks for a token even for a public
package (`nuget.config`, `src/Admin.Web/.npmrc`). A `403` that says the token
"does not match expected scopes" is a token without it. Every build, script
and agent session the shell starts inherits the variable, so make it a classic
personal access token with `read:packages` alone, not the GitHub CLI's
`gh auth token`, which is your login's token with `repo` and often `workflow`
too. The design spec's Prerequisites row is the owner.

Other locations: set `Admin:BackendDir` and `Admin:FrontendDir` (see
`src/Admin.Host/Config/AdminOptions.cs`) on the command line
(`--Admin:BackendDir=D:/work/backend`) or as `BLUEPRINT_Admin__BackendDir`.
The host refuses to start if either is wrong, naming the key.

## Run it

Build the console once — from `src/Admin.Web`:

    npm ci && npm run build

Then, from this directory:

    dotnet run --project src/Admin.Host

Open **http://127.0.0.1:5300**. The console is the built SPA served from
`src/Admin.Host/wwwroot`; without a build the host still starts and serves
only `/api`.

To work on the SPA, run the host as above and, in `src/Admin.Web`, `npm start`;
open **http://127.0.0.1:5301**, which proxies `/api` to the host (dev-server
port and proxy target are `src/Admin.Web/angular.json` and
`src/Admin.Web/proxy.conf.json`).

## Read it from your phone

The console can answer your phone over [Tailscale](https://tailscale.com), to
read and nothing else: the stack, the jobs and their output, the queues, the
map, the telemetry strips and a trace. Every other call is refused there, and
the host still binds loopback only. The design's §8 says why, and
`PhoneAccess.Reads` in `src/Admin.Host/Security/PhoneAccess.cs` is the list.
The page served there is its own: one column in a set order, two on a foldable
opened, with no control that changes the platform and nothing of your
workspace. Its polls and its job stream stop while it is hidden.

The phone and the workstation must be in one tailnet, with MagicDNS and HTTPS
certificates on; a certificate puts the machine's name in a public log. Both
steps are yours to run, since the second changes the workstation's settings:

1. Set the workstation's full tailnet name as an environment variable of your
   user, `BLUEPRINT_Admin__PhoneHost=console.example.ts.net` with your own name,
   and start the host from a new shell. A port other than 443 goes after the
   name. The setting works from nowhere else, `appsettings.json` and the
   command line included. Never commit the real name: this repository is public.
2. `tailscale serve --bg --https=443 http://127.0.0.1:5300`

Then open `https://console.example.ts.net` on the phone. Never use
`tailscale funnel` for this, which is the public internet, nor `serve --tcp`,
which hides from the host that a request came from outside.

The page can be installed there as an app, which opens without the browser's
bar:

- **Android**, in Chrome: the three dots, *Install and create shortcut*, then
  *Install*. An older Chrome calls it *Install app* or *Add to Home screen*.
- **iPhone or iPad**, in Safari: *Share*, *Add to Home Screen*, with
  *Open as Web App* on where it is offered, then *Add*.

With the workstation asleep, the host stopped or the tailnet down, the open
page says that there is no connection and since when what it shows stands, and
reads again by itself. An app opened with no connection shows the browser's own
error page, or that notice over an empty page where the browser still has the
page in its cache.

To take the access away, uninstall the app, run
`tailscale serve --https=443 off`, then remove the variable and restart the
host.

## No platform? Fake it

    dotnet run --project src/Admin.Host -- --Admin:FakePlatform=true

Every process and every HTTP surface is replayed from recordings in
`src/Admin.Host/Fakes/`. This is how the SPA is developed and how CI runs the
Playwright smoke; it needs no Docker and no clones.

The fixture files are what the live platform answered, scrubbed of tokens and
passwords before they were written. To re-record them against a running stack:

    dotnet run --project src/Admin.Host -- --Admin:Record=true

then open the pages that read them and review the diff;
[`docs/testing.md`](docs/testing.md) has the walk.

## What it does today

The console is pages of widgets. It ships the built-in pages that
`SCREENS` in `src/Admin.Web/src/app/screens.ts` names, each built from the
widgets its screen became; the side navigation lists them in the operator's
order, beside any page the operator made with **New page**. **Edit layout**
unlocks a page's grid: move and resize a widget, **Add widget** from the
registry, remove one, and set what it shows from its header. Any widget can go
on any page, and two can show the same source. A built-in page can be renamed,
hidden or put back with **Reset page**, but not deleted. The layout is saved on
the host as `workspace.json` under `Admin:DataDir` (a temp directory against
FakePlatform), and exported or imported as one document. Work a page starts —
a Scenario run, a log follow, a job — goes on when the page is left, and the
top bar says what is running. Besides each screen's own widgets there are a
live Platform diagram, a Request sequence drawn from a trace, and a Note that
holds Markdown or a Mermaid diagram. A layout saved, or exported, while a
screen still sat whole in a page as a single Screen widget gets that screen's
widgets in its place the first time this console reads or imports it: inside
the rectangle it occupied, or under the rest of the page where a widget needs
more width than the rectangle had and would then reach a widget beside it. The operator is told once which pages
changed.

Phases 0 to 6 of the spec: the Stack page (a workstation doctor read before
Up: Docker, the published ports and what holds them, the gateway's CORS
origins, Node against the client's `.nvmrc`, `py -3.12` for the dead-letter
workbench, k6 for the load run, both clones against their last
fetch, image age, and whether the image store was provisioned (`object-store`
and `image-edge` healthy, `object-store-init` exited 0); then Compose services, reachability,
up, down, down with a typed `down -v` confirmation, Reset behind the same
confirmation, which runs `down -v`, up and the readiness wait as one job, live
output, the wait a checklist of the surfaces with a countdown to the host's cap;
the reference
client's `npm start` with start, stop and its output; a table of each
service's golden signals from Prometheus, one column per per-service panel of the
backend golden-signals dashboard: request rate, error share, p99 latency, the
422 and 401 refusals, and §13.7's command and query p95, with the dashboard's
held-price panels in a view of their own; under the reference
client, each service's outbox from the backend outbox dashboard, a row per
lane with its oldest unprocessed row's age and its pending and abandoned rows,
and the service's delivery-lag p95 beside them, for every `service_name` the
queries answer, so a service the console's tables do not list shows too;
beside the golden signals, the alert rules Prometheus
loaded, firing first, and the backend's `awaiting-signal.yaml` rules listed apart
as waiting, each with the metric it lacks; and the load run, the backend's
§13.7 SLO run as one job, block by block as `run-locally.md`'s "Load run
(k6)" runs it, with Stop, so the strip is read under load, and k6's per-second
lines drawn as a bar of elapsed time and users; and the stress
run, the backend's stepped k6 run under the stress override, block by block
as "Stress run (k6)" runs it, with the level and the stop rule chosen from two lists, the step k6 holds drawn as a staircase of
ramps and holds in that bar, the knee, why it ended and the service that gave up first once named, and
the override said on the screen until Up takes it away), the Logs page
(follow, service filter, text filter, correlation-id highlight) and the API
page (Catalog's, Ordering's, Inventory's, Payments' and Privacy's OpenAPI operations
through the gateway, the BFF quote, its product-image upload and saved address,
a stored image read back through the image edge, every host's readiness and the payment
and carrier simulators' request logs; send as anonymous, a realm user, with
the held token's time left and grants beside the picker, or a custom username
and password, with a correlation id; status, timing, headers
and body as the platform returned them; a history of this visit's calls).
The Broker page lists queues (`_error` and `_skipped` queues marked, each named
with what consumes it, and a non-empty one linking the backend runbook that owns
it), exchanges, bindings (what each exchange feeds, a queue or another
exchange, with its routing key) and permissions through `rabbitmqctl` in the
`rabbitmq` container; below the queues
a BFF projection panel says what `tools/bff-replay` cannot restore and runs it
as a repair, or as a rebuild behind a typed confirmation that stops the BFF,
deletes its order projection, replays the outbox window and starts it again
(the commands are `run-locally.md`'s); and the API
page shows whether `ordering-catalog-events` has drained after a publish.
The Broker page's dead-letter workbench opens on a parked queue that holds a
message and lists each message with its fault, type, body and a link on its
correlation id. Replay or Discard runs dry first, its output in the job pane
below the messages, and the real run is offered only for the message and verb
that dry run was started for, behind the typed `--execute`. Each run mints a
password for the broker's dead-letter account, uses it and clears it, so the
account has none between runs; the record and audit files land under
`Admin:DataDir`'s `dead-letters/` (the temp directory against FakePlatform).
The tool is the backend's; spec §5.5 and `run-locally.md`'s "Replay or discard
a dead letter" say how it is run.
The Erasure page raises an erasure request for a subject id as the realm's
`privacy` login (the one that holds `privacy:erase`; `demo` does not, and a stack
whose realm was imported before that login needs `docker compose down -v`), then
shows one row per holder Privacy asked, answered, waiting or overdue, with the
depth of its `*-privacy` queue and of `privacy-completions` beside it; an overdue
request is reissued from the page and links the backend's `erasure-overdue`
runbook. Against FakePlatform the subject ending `dead` is the one that goes
overdue, so the reissue has something to do.
The Map page shows each service of the platform with the gateway routes that reach it and the queues it consumes,
each queue's depth, its change per second between two reads (Refresh, or every 5 s once the Platform map widget's auto-refresh is switched on in its settings) and the exchanges bound to it. It
is built from the host's own tables and the broker's `rabbitmqctl` reads at view time; where they differ it lists the
disagreement and resolves nothing.
The Runbooks page lists the backend's `docs/runbooks/` as its `tools/game-day`
lists them (`py -3.12 tools/game-day/game_day.py --list --json`, read on every
request, so a new runbook appears without a console change). For one with a
script it shows each alert's state beside the runbook's text, read from the
clone and never copied, with what a cause costs and the tool's deadlines for the
alert to fire and clear. Cause runs `RUNBOOK --cause`, and Undo runs `RUNBOOK
--restore`; both are `run-locally.md`'s "Game day" lines, as jobs under the same
gate as Up and Down. Cause arms a cause the tool lists as `confirm`, and the
Confirm button then shown beside it sends it; one it lists as `typed` takes the
runbook's name typed, as the
wipe takes `down -v`. The job's output names the alert a cause or restore
awaits, from the tool's own lines, and counts down the listing's window for it.
Against FakePlatform the runbooks `RunbookRecordings` replays are listed and a
cause fires its alert in the alert read until Undo. Spec §5.14 has the rest.
The Mail page lists what Notifications sent, newest first, as the mail sink
(Mailpit) holds it: when, to whom, the subject, and the message's
`X-Correlation-Id` as a link into its Trace timeline; a correlation id typed
into its filter leaves one order's messages alone. Opening a message shows
its body: the HTML part in a frame sandboxed with no scripts, or the plain
text. It only reads: clearing the sink is done in the sink's own UI, which it
links, and the sink's chaos API is never called.
The Trace page joins a correlation id's Loki lines and Tempo spans into one
timeline that follows the request across the broker into each consume, naming
the fulfilment saga's steps, Inventory's reservation, Payments' authorisation
and Shipping's despatch; each row links into Grafana Explore, closing with a
snapshot of the projection queue and every other queue the spans crossed; the
API page's "Trace this call" opens it on the
response's own correlation id. The Scenario page runs `run-locally.md`'s
calls end to end as a realm user, in one of a library of scripts: publish, wait for
the projection to drain, set its stock on hand, quote, order, and then either read the order back
through the BFF until it is confirmed, despatched and delivered and then count the mail it sent
(one message for each event it raised, read from the mail sink by the order's id; a second message
for one event fails the step; the cancel, declined, out-of-stock, carrier and timeout scripts count theirs too), cancel it
and read it back until it is cancelled, or apply a cause `run-locally.md` names
(a price ending `.01`, stock set to 0) and read it back until the saga has declined
it or found it out of stock, or order to the delivery postal code `SIM-TRANSIT`, which the carrier
simulator collects and never delivers, read the order back despatched, and see a cancel
of it refused with 422 `order.already_shipped`. The `stock-timeout` and `payment-timeout` scripts hold a
lease on the stack (stop Inventory, shorten the saga's waits), read the order end `out_of_stock` or
`declined`, and restore the stack whatever happens, including on Cancel. The `despatch-timeout` script shortens
the saga's waits, orders to `SIM-STRANGE`, and reads from Loki the line Ordering logs when it flags the order for review
(`not_despatched`) while the order read stays confirmed. The `release-timeout` script orders a `.09` total, waits for its
stock to reserve, stops Inventory on the lease it already holds, cancels the order, and reads the `stock_not_released`
line the unanswered release raises while the order read says cancelled. The `carrier-refused`, `carrier-down`,
`carrier-slow` and `carrier-strange` scripts order to the postal code that scripts the carrier simulator, read the
simulator's own request log for what the carrier saw, and hold the order read at confirmed. Each watch says what it is waiting
for and what it last read; the run stops at the first step that does not
succeed, and each sent step links to its own trace. A step for which the host
mints a new token, because the one it held was due to renew, says so. The
`image` script walks `run-locally.md`'s "Attach a product image by hand": the BFF
signs an upload, the host PUTs a sample PNG to the object store, the product is
published with the key it returned, and the thumbnail is fetched from the image
edge and must be an image served with `nosniff`. Beside the steps a saga strip shows the order's
state as the BFF last reported it beside the saga's own (Ordering's `/saga` read, which `demo` may make),
when each was read, how long each transition took, and whether the pair agrees, has the buyer running ahead
of the saga, or is a disagreement; it says it is the
last state read and marks a stall long before the backend's `StuckProcess`
alert would. Where a loaded adopter's manifest names processes, the strip reads
each by the run's order beside the saga's, and shows its state, since when and
what it waits for as its service answered, or that no instance is kept, marking
none late. Its scenarios are listed after the platform's scripts, marked with
the manifest's name, a refused one with its failures; a chosen one names each
game-day cause it will make and asks its confirmation before Run, and runs
through the same steps, strip and export; **Export Markdown** writes a finished
run, with its transcript,
steps, correlation ids, trace timelines and queue depths, as one document
scrubbed by the host, to paste into an issue.

The Transcript page shows what the operator did this session as a person
would type it: each command the host ran, with its directory and exit code, and
each request the proxy sent, as the `curl` that sends it with the identity it
went as and the status that came back. The `ps` and `exec` reads the widgets
poll are left out. "Copy as shell script" copies it as one bash script. Tokens,
passwords and Authorization values pass through the scrubber the fixtures are
held to and read `<scrubbed>`.

The API page also says what each service's OpenAPI document changed since
the console last kept it: operations, response codes and schema fields added
or removed, and since when. The first document seen for a service is kept as
its baseline under `Admin:DataDir`, and "Accept as baseline" keeps the current
one. It reads only the documents the API request widget already fetches. The Trace page
keeps the last few timelines per correlation id for the browser session, and a
reload says what arrived or left since the previous fetch, or that nothing
changed between the two.

Ctrl+K (Cmd+K) opens a command palette from any page: go to a page, run
the Scenario, or paste a correlation id to land on its Trace timeline. The
reference client's error banner prints the id of a failed call (`Correlation
id: …`), so a failure in the client is one paste from its timeline. Job output
is a log a screen reader can read on demand; only a job's start and its exit
are announced.

The top bar's language picker switches the console between English and
Russian, and reloads the page to do it; it waits while a layout change is
not yet saved, including one a failed save or a conflict left behind. The
first visit follows the browser's language when the
console has it. The shell, the palette, the shared components, the assistant
and the widgets, including the words they build in code and the widget
catalogue (the titles, field labels and presets of the add-widget picker and the
configure editor), are translated. Still English: page titles, which are stored
with the layout, the scenario export, which is a report to paste into an issue,
and the host's own messages, which the console shows as the host sent them.
Platform responses, logs, command output, typed confirmations and service and
queue names stay as written.

An assistant answers questions about the console in a panel the top bar's
toggle opens (or "Ask the assistant" in the palette): what a page is for,
and where to find something, which it opens. The panel's pin keeps it open
with every load in that browser until it is unpinned or closed. A reply's
Markdown is drawn as elements, never as HTML: a link to one of the console's
pages is a link the console routes to, any other link's target is shown as
text, and a mermaid fence is shown as its source. It reads each built-in page's `help` in
`BUILT_IN_PAGES` (`src/Admin.Web/src/app/workspace/built-in-pages.ts`) and
never changes the platform. It answers
what the platform is doing now from the console's own reads, which
`AdminReadTools` in `src/Admin.Host/Assistant/` lists. Each read is redacted
before the provider sees it, and it never starts or stops a log follow. It is off
unless `Admin:Assistant:Provider` names a provider; under FakePlatform, left
unset, it plays scripted answers, so "where are the logs?" or "где логи?"
opens Logs and "is the stack running?" reads the stack, with no network.
`--Admin:Assistant:Provider=off` turns it off
there too, and with it off the console shows no trace of it. Set
`Admin:Assistant:Provider=anthropic` to answer through the Anthropic API;
`Model` and `Effort` sit beside it under `Admin:Assistant`; `AssistantOptions`
in `src/Admin.Host/Assistant/AssistantOptions.cs` binds the keys, and
`AnthropicSettings` in blueprint-backend's `Common.Assistant.Anthropic`
package owns their defaults.
The credential is the SDK's own: `ANTHROPIC_API_KEY`, or the profile that
`ant auth login` stores. The console reads neither and keeps neither.

An external agent (Claude Code, Claude Desktop) can ask the same read-only
tools over the Model Context Protocol, with the assistant on. Build the SPA
(`npm run build` in `src/Admin.Web`) so the catalogue resource exists, start
the host, and register the stdio process with the host's address. In Claude Code,
from the repository root (the project path is relative to the agent's own
working directory; give an absolute path otherwise):
`claude mcp add blueprint-admin -- dotnet run --project src/Admin.Mcp -- --host http://127.0.0.1:<Admin:Port>`.
Another agent, Claude Desktop among them, takes the same command and arguments in
its own configuration.
`--host` must be a loopback `http` URL: the process opens no listener and talks
to nothing else. The agent lists the server tools, including the platform's
own reads, and reads `blueprint-admin://catalogue`; it is offered no client
tool and no way to change the platform. `McpServer` in `src/Admin.Mcp/` owns
what it speaks.

## Known limits

- A game-day cause stays until Undo is pressed, and a host that is stopped while
  one is in force does not undo it: the stack stays as the cause left it, and the
  backend's own `--restore` (run-locally.md, "Game day") puts it back. The alert
  column needs the backend's alert rules loaded by Grafana and reads `not loaded`
  for a rule Prometheus does not list. A restore does not take back the orders a
  cause placed or `contact-refused`'s deleted contacts.

- The host keeps at most one `logs -f` job, so a Follow in a second browser
  tab ends the first tab's. A follow whose answer never reached the page,
  or whose stop failed, runs until the next Follow. Leaving the Logs page
  does not stop a follow: only Stop does, and a page reload forgets the job,
  which the next Follow then ends.
- The console runs `npm start` but never `npm ci`: with no `node_modules` in
  the frontend clone, or one whose installed versions differ from its
  `package-lock.json`, Start is refused and the Stack page says which (the doctor's
  "Frontend install" row reads the same). A lock file it cannot read does not
  block Start.
- The device lane builds the client for the emulator (`npm run emulator:android`)
  and reads whether an emulator is attached, whether the gateway admits
  `https://localhost` and what the running realm's `mobile-app` redirects to.
  It does not start the AVD, install or start the app, or sign in on the
  device, and a mismatch it reports is raised in the backend, not fixed here.
  Its build and reads answer from recordings under FakePlatform, written
  from `run-locally.md` without an emulator to record.
- A Scenario lease is the console's one change to a service beyond Up, Down and the BFF
  rebuild: stopping `inventory-api`, or recreating `ordering-api` with the backend's
  short-timeouts override. It is journaled under `Admin:DataDir` before it is made and
  undone by Restore, at its deadline (10 minutes at most), and at the next host start. The Stack
  page shows a lease in force and refuses Up, Down and the reset while it is held. A host
  killed outright cannot undo it: the service stays as the run left it until the next
  start, or until Restore is pressed on a host that is running.
- The release and despatch scripts read the line Ordering logs when it flags an order for review. The review line is a
  trace and not the queue: it repeats on a redelivery and ages out with Loki's retention, so a flag proves the row was
  raised and its absence proves nothing. The confirmation timeout is not reachable by hand.
- The carrier-log scripts assert what the carrier saw and not the shipment's own state (`Unfulfillable`,
  `Pending`, `Booked`), which is in a table the console does not query. The log carries no order id
  (blueprint-backend#1074), so the step reads it from when the order was placed and groups retries by the
  booking's `shipmentId`; an order to the same code at the same time by another run is not told apart.
- The console does not track a client started by hand: Start still runs a
  second `npm start`, which competes for port 5173, and its output shows
  what `ng serve` did.
- A client the console started may be in use by the client's own Playwright
  run, which reuses a dev server it finds outside CI; Stop ends it under that
  run. Nothing detects the run, because the host cannot observe one.
- Stop gives up waiting after 10 s and says so in the output; the process
  may still be running.
- The proxy sends only to the `Admin:*Url` surfaces that
  `RequestProxy.Surfaces()` lists, and refuses a correlation id the platform
  would replace (anything but 1 to 128 ASCII letters, digits, `-` and `_`).
- Operation examples are the bodies `run-locally.md` sends where there is one,
  otherwise the document's own `example`; only a body the document declares
  without one falls back to placeholders built from the schema.
- API history is kept for the browser tab: it survives leaving the page, and a reload
  forgets it.
- The workspace is one document for every tab on this host. A tab that saves after
  another tab's save is refused until it loads the saved layout or keeps its own over
  it. A widget type this console does not know, written by a newer one, shows as
  unknown and is saved back as it was.
- OpenAPI baselines live under `Admin:DataDir`, which defaults to a directory
  inside `/artifacts/`; deleting it starts every service's baseline again.
- Trace history lasts as long as the browser tab, and a refetch over a
  different window is not compared.
- The workstation doctor makes no network call, so a clone is judged against
  its last fetch, and it reads listeners, the client's `.nvmrc` and k6
  through PowerShell, so off Windows the Ports, Node and k6 rows cannot tell. It judges the web client's origin against the
  gateway's CORS list; which native origins a device build needs is #82's.
- The token clock reads only what the host holds: a custom identity's clock
  shows once that identity has been used, and a token never minted has none.
- Shipping has no API. What it did is read from the carrier simulator's request
  log, and an order's despatch and delivery from the BFF's buyer order read.
  That read is the buyer's view: the Scenario watches the steps the BFF
  projected. The saga's own state is read beside it for the strip, but the
  backend stores no time of entering a state (blueprint-backend#1093), so
  the strip's "last changed" for the saga is when the console first saw it
  so. Every read a watch makes is a request the Transcript keeps.
- The identity picker offers demo/demo and browser/browser; configuring any user
  replaces both: `--Admin:Users:0:Username=ops --Admin:Users:0:Password=…`.
- The transcript lives in the host's memory and ends with it, keeping the
  newest `OperatorTranscript.Capacity` entries. It holds what the host ran and
  the proxy sent, so a Keycloak token grant is not in it: its curl lines carry
  `<scrubbed>` where a token goes, to be minted as `run-locally.md` does.
- The golden-signal strip sums the 422 panel's routes into one rate per
  service; Grafana's panel shows the split. Its command and query p95 are
  quantiles over the backend's `request.duration` histogram, so they are only
  as fine as that histogram's bucket boundaries.
- The outbox strip's fake answers are written by hand, not recorded: no live
  outbox recording has been made (`OutboxAnswers`). Its
  delivery lag is where a message is consumed, so it does not cover a
  broker-fed read model, as the backend's own panel says.
- The load run's Stop ends the step going by killing its process tree, not by
  k6's own Ctrl+C: a Stop before k6 drives no load, and a Stop during k6 skips
  its `teardown()`, so that run has no verdict. A run leaves its
  orders, the `slo-run` client and the restocked count as they are, and a
  local run proves nothing about the SLO (§13.7).
- The stress run's Stop also kills the step going: a Stop during k6 writes no
  summary, so that run names no knee. One after k6 has printed its exit waits
  for the sampler and the summary first, for `StressRunService.SummaryGrace`
  at most. The step shown is read off k6's once-a-second progress lines, a
  count held for `StressStaircase.HoldTicks` of them being a hold, so a
  staircase set from the environment with ramps slower than a user in that
  many seconds would read a ramp as a step. FakePlatform's stress output, each level and both stop rules, is
  written by hand to the scripts' shapes, not recorded from a live run.
- The Mail page lists the sink's newest `MailSinkClient.Limit` messages and
  says how many it holds in all. Opening a message marks it read in the sink,
  as opening it in the sink's own UI does. A message with no
  `X-Correlation-Id`, or one the backend would not adopt, has no Trace link.
- The mail count reads only the newest `MailSinkClient.Limit` messages, so a run's mail is counted
  only while it is among them. The deliver, cancel, declined, out-of-stock, carrier and timeout scripts
  count mail; the in-transit, already-shipped and image scripts do not (§5.13).

## Tests

    dotnet test                                # host, xunit
    (cd src/Admin.Web && npm test)             # SPA, Vitest
    (cd src/Admin.Web && npx playwright install chromium)   # once per workstation
    dotnet build && (cd src/Admin.Web && npm run build && npm run e2e)   # Playwright against the fake host

`.github/workflows/ci.yml` runs the same three on every push and pull request.
