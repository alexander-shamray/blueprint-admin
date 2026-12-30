# Testing

What a checkout needs that `BlueprintAdmin.slnx` and `ci.yml` cannot say.

## Host

`dotnet test` (via `bash .claude/scripts/host-checks.sh`) needs the SDK in
`global.json`, and `GITHUB_PACKAGES_TOKEN` for the restore of the
assistant's packages (README, *Prerequisites*). It does **not** need
Docker: FakePlatform is in-process.
Container-spawning tests in the Host use `node` for long-running children
(`ProcessRunnerTests`); CI installs Node for that reason.

## Drift

`tests/Admin.Host.Tests/Drift/` reads every fact this console copies from
`blueprint-backend` against the clone beside the main checkout, resolved
the way the host resolves `Admin:BackendDir` and overridden by the same
`BLUEPRINT_Admin__BackendDir`. With no clone those tests skip; with
`ADMIN_DRIFT_REQUIRED=true` they fail instead, which is how CI's `drift`
job runs them against the backend commit `.github/drift/backend.sha` pins.
The pin keeps a backend merge from turning this repository's `main` red:
`drift-pin.yml` reads the backend's `main` daily and on every change to the
pin, runs the same tests against it, and writes the pin, the tip, the verdict
and since when on one standing issue, `Drift pin tracker`, which it never
closes. It opens a work issue only when a bump is owed: the tests are red at
the tip, or green with the pin behind for more than seven days, counted from
the oldest backend commit the pin lacks. A pin less far behind with green
tests is a line on the standing issue and nothing else, and a work issue
still open closes once no bump is owed. A pull request that bumps the pin is
its fix, and that pull request's `drift` check is where a real drift
turns red. Actions opens none: this repository does not let it, and a pull
request its token opened would run no checks. The local run reads the
sibling clone as it stands, not the pin, because that clone is what the
console runs against. The `run-locally.md` checks
skip in CI regardless: that file is at the workspace root, in no
repository. `DriftCoverageTests` needs no clone and always runs. A source
file that names `blueprint-backend` without a drift check or a listed
reason fails it. A service unit or a grant the console does not have yet is
a named exception in its test, citing the issue that removes it.

## SPA

Commands run in `src/Admin.Web`. `bash .claude/scripts/npm-checks.sh` `cd`s
there. `npm ci` from the lockfile, never `npm install`; it needs
`GITHUB_PACKAGES_TOKEN` for the assistant's browser client (README,
*Prerequisites*). A fresh worktree has no `node_modules`; the first check
fails on a missing `ng`.

`npm run lint` also runs `npm run i18n:check`: `ng extract-i18n` into
`.i18n-check/`, then `scripts/check-translations.mjs`, which fails when
`src/locale/messages.en-US.json` is not what the templates say or a shipped
translation lacks a message. After changing a string, `npm run i18n:extract`
and translate what it adds, in the terms `src/locale/GLOSSARY.md` keeps. The
`@angular-eslint/template/i18n` rule runs on the templates `eslint.config.js`
lists as translated.

It then runs `npm run overrides:check`: `scripts/overrides.test.mjs`, then
`scripts/check-overrides.mjs`, which fails when an `overrides` entry in
`package.json` is one every dependant's range in the lockfile already accepts.
Dependabot never drops an override, so the entry would go on pinning that
version past every later fix. Drop the entry it names and re-derive the
lockfile in the same commit.

`npm run lint:files` follows it: `scripts/lint-file-set.test.mjs`, then
`scripts/lint-file-set.mjs`, which fails when the files ESLint lints for
`lintFilePatterns` in `angular.json` differ from the files on disk those
patterns name. A Dependabot bump can move the `minimatch` eslint resolves; a
matcher reading a pattern differently would narrow or widen what `ng lint`
reads with every other check green. A new `lintFilePatterns`
shape the script does not read is refused, and extended there.

CI's `web` job also runs `npm audit --audit-level=high` after `npm ci`, dev
dependencies included, so a new high or critical advisory turns the build red.
`npm-checks.sh` leaves it out because it asks the registry; run it by hand in
`src/Admin.Web` to see what CI will say. A red build here is meant to block:
Dependabot's security update is the usual way out, and for an advisory with no
patch yet the way out is an issue naming it and a change that raises the level
for as long as the issue is open, not a silent skip.

`npm-checks.sh` has no `e2e` mode. Playwright talks to the Host under
`--Admin:FakePlatform=true`. Locally: build the SPA, run the Host with that
flag, then `npm run e2e` in `src/Admin.Web`. CI runs the same path in the
`smoke-shard` matrix of `ci.yml`, one Playwright shard per job, each with its
own hosts, inside the Playwright image that job pins; the `smoke` job passes
only when every shard did, and `.github/playwright-image-gate/README.md` says
how the image moves with `@playwright/test`. A green unit suite is not a green
smoke. `playwright.config.ts` starts
a second fake host, with the assistant off, on the port `e2e/hosts.ts` names;
only `assistant-off.spec.ts` reads it. A third, which loads
`e2e/adopter-manifest.json` on the port `e2e/hosts.ts` names, is read only
by `manifest.spec.ts`. A fourth answers the invented phone's name
`e2e/hosts.ts` gives it (spec §8) and is read only by `phone.spec.ts`, whose
browser is told that name is this machine. Every spec takes `test` and `expect`
from `e2e/fixtures.ts`, whose `test` fails one in which a page logged a
Content-Security-Policy violation: the smoke is the browser run that holds
the host's policy to what each screen needs.

The assistant's protocol is pinned by golden JSON files its owner,
blueprint-backend's `Common.Assistant` package, keeps under
`src/BuildingBlocks/Common.Assistant/Protocol/golden/`. They are copied to
`src/Admin.Web/src/app/assistant/golden/`, and three tests hold the copy:
`protocol.spec.ts` the browser client package's types to it, the host's
`ProtocolGoldenTests` the pinned package's records to it, and the drift
job's `AssistantProtocolDriftTests` it to the pinned backend commit. So a
field changed on one side alone fails, and a golden file the backend changes
fails the drift job, on the pull request that bumps the pin, before a
package carrying it is pinned. A new body or event is
a new golden file: copied here, the C# test fails one it does not pin, but
`protocol.spec.ts` imports each file by name, so the new one is added there
by hand. The client's own tests are blueprint-frontend's, beside the package.

Most of FakePlatform's fixtures are recordings; `FixtureRecordings` names
which, and why each of the rest is written by hand. To re-record, bring the
stack up, run `dotnet run --project src/Admin.Host -- --Admin:Record=true`,
and open Stack, Broker and API. Then send some traffic and open the Stack strip
and a trace, so that the golden signals and Grafana's datasources are read.
Open Mail and each message on it once an order has run, so the sink's list,
every message and its headers are read; the Mail e2e spec counts that order's
messages, so it moves with the recording. Review
the diff under `src/Admin.Host/Fakes/fixtures`, since a test or a spec that
pinned the old answer moves with it.

## Harness

`bash .claude/scripts/harness-checks.sh` — Python 3.12 or newer, plus Bash, `grep`, Git
and `jq` on PATH. Python plus `jq` alone fails before a case runs. It runs what
the change reaches of the payload's `.claude/scripts` suite, through
`shard-harness-suite.py --selective`, as parallel workers
(`docs/harness-boundaries.md` owns what that may not do and what a selection
falls back to), then `.github/locality-gate`, `.github/commit-gate`,
`.github/pin-gate`, `.github/issue-form-gate` and `tools/token-usage` serially.
A full run took 26 to 63 minutes on a loaded Windows host, which is why the
local run selects and the `harness` job below runs the whole suite; run the
module a change touches while working.

`host-checks.sh`, `npm-checks.sh` and `harness-checks.sh` each end by recording
one line of their wall time, mode and exit with `harness_timings.py record`,
outside every checkout (`docs/harness-boundaries.md`, *The suite's shard
runner*, owns where), and exit as their checks did whatever the record does.
`py -3.14 .claude/scripts/harness_timings.py report` prints p50, p90 and the
maximum per script and mode.

The `harness` job in `ci.yml` is the matrix, in the shape of the harness's own
`payload-suites` job: the shard runner runs the whole suite on Linux and macOS,
and one `--slice` part of it on each Windows leg; then the same five roots on
Linux, macOS and Windows's first slice. Its `harness-windows` job reports the
required `harness (windows-latest)`, green only when every leg passed. On a pull
request `harness-legs.py` decides whether the Windows and macOS legs run the
payload's suite at all, and on a push to `main` a leg that `main` has already
passed over the same files skips it (`docs/harness-boundaries.md`, *The harness
legs decision*); the five roots run either way. The local files under
`.claude/` are `.harness/config.json`'s `local` list; everything else there is
the payload's, changed in `blueprint-harness`.

The `gate-suites` job in `ci.yml` runs every `test_*.py` under a `.github/*/`
directory, from that directory, on Linux and on a push to `main` too, since a
gate's own workflow runs its suite on a pull request alone and a gate that
neither a workflow nor the `harness` job names would run nowhere. It finds the
directories rather than listing them, fails on finding none, and then runs the
plan-size gate itself. Each suite runs locally as `python -m unittest` in its
directory; `harness-checks.sh` runs only the four gate suites its list names.

`.github/main-red/test_filers.py` runs the step `ci.yml` and `main-red.yml` file
a `main is red` issue with, and `close.sh`, against a stubbed `gh`, and checks
the recorder's step as text; it needs bash and jq.
`.github/drift/test_drift_report.py` runs `report.sh`, which decides what
`drift-pin.yml` writes, files and closes, against a `gh` stubbed the same way;
it too needs bash and jq.
`.github/main-red-guard/test_guard.py` runs the merge-time guard's selection on
real merge refs, and needs git;
[that guard's README](../.github/main-red-guard/README.md) says what it runs.
None of them reaches the network.

`.github/comment-gate/test_comment_gate_admin.py` is this repository's own
suite beside the comment gate's: it holds every tracked C# line to the gate's
width, against the record `width_baseline_admin.txt` keeps of the lines already
over it. Its docstring says why the record is keyed by text.
`py -3.14 .github/comment-gate/test_comment_gate_admin.py --record` drops what
the tree no longer holds, in a change that may reach `.github/**`, and adds
nothing. Nothing but review stops a change that reaches `.github/**` adding a
digest by hand, so review refuses one: a line over the width is wrapped, never
recorded.

The comment gate itself reads a diff of commits, so a branch runs it once its
change is committed. What it judges is
[its README](../.github/comment-gate/README.md)'s:

```bash
git fetch origin main
py -3.14 .github/comment-gate/comment_gate.py --base origin/main --head HEAD
```

The `workflow-lint` job in `ci.yml` runs `actionlint` over the workflows, after
requiring it to fail on `.github/workflow-lint/broken-reference.yml`. What it
reads and claims is [its README](../.github/workflow-lint/README.md)'s. It runs
only when the `workflow-lint-reach` job before it says the change reaches a
workflow; that job's comment says what reaches one, and `TheWorkflowLintReach`
in `.github/pin-gate/test_pin_gate.py` runs its step.

## Commit gate

`python -m unittest` in `.github/commit-gate/` is the gate's own suite, and
the `harness` job runs it too. The `gates` job in `gates.yml` enforces the
**base** copy of the gate on every pull request and posts the verdict as
`commit-gate`, and the separate `gate-suites` job in `gates.yml` runs the
suite after it, for the reason `gates.yml` argues. The gate reads git rather
than `gh`, so a branch can run it once its pull request exists:

```bash
git fetch origin main
py -3.14 .github/commit-gate/commit_gate.py --pr <n> origin/main HEAD
```

The `commits` job in `ci.yml` is its other half: it builds every commit
before the head and runs no tests. A pull request lands by rebase, so `host`,
`web` and `smoke` have only ever seen the head; building each earlier commit
means `git bisect` meets only commits that compile, on the pull request and
again on the push to `main`, where the landing has replayed them onto a
`main` the pull request was never tested against. A red test in one costs a
single step, so tests are not run, and a range of one commit has nothing to
build and passes. The SPA is built only for a commit that touches it, after
one `npm ci` per lockfile. Each commit passes the pin gate first, as that
gate's README says under *How it runs*.

One push builds no commit before the head: a forced one whose old tip is in no
branch any more, as after a rewrite of `main`'s history. Nothing then says
which commits it brought, so the job warns and reads the head against its
parent. Any other base git cannot read stops the job.

## Pin gate

`python -m unittest` in `.github/pin-gate/` is the gate's own suite, and the
`harness` job runs it too. The gate reads the tracked tree, so it runs
anywhere from the repository root; `pin-gate.yml` runs the base commit's
copy before it builds the head, and `ci.yml` runs it before the `host` job's
build and before each commit the `commits` job builds (the README's *How it
runs* says which copy judges where):

```bash
py -3.14 .github/pin-gate/pin_gate.py
```

Its judge of the build runs beside it in all three, after the build
rather than before it: it replays the binary log the build wrote, so build
with `-bl` first. It reads each project's `project.assets.json` from that
project's restore output, so judge the tree that was built, and each log
before the next build restores over that file; it fails on one restored over
since, and where no .NET SDK is on `PATH`:

```bash
dotnet build -bl:artifacts/build.binlog
py -3.14 .github/pin-gate/judge_build.py artifacts/build.binlog
```

Its suite's live cases, which build a repository made for each case, skip
where no .NET SDK runs.

## Output gate

`python -m unittest` in `.github/output-gate/` is the gate's own suite, which
the `gate-suites` job runs. The gate reads what a build left, so `ci.yml` runs
it on both `host` legs after the Release build's judge and before the tests;
run on its own it needs a restore and a build in front of it:

```bash
dotnet build BlueprintAdmin.slnx
py -3.14 .github/output-gate/output_gate.py
```

What it reads and claims is [its README](../.github/output-gate/README.md)'s.

## Issue-form gate

`python -m unittest` in `.github/issue-form-gate/` is the gate's own suite,
and the `harness` job runs it too. The gate needs the repository's labels,
which a `gh` session reads and pipes in; `ci.yml` does the same on the
`harness` job's Linux leg:

```bash
gh label list --limit 1000 --json name | py -3.14 .github/issue-form-gate/issue_form_gate.py
```

What it reads and claims is [its README](../.github/issue-form-gate/README.md)'s.

## Locality

`python -m unittest` in `.github/locality-gate/` is the gate's own suite.
On every pull request CI enforces the **base** copy of the gate against the
PR body and runs the suite after it, for the reason `gates.yml`
argues. Bootstrap: a base with no `locality_gate.py` has no gate to run, so
the `locality-gate` check `gates.yml` always posts passes with nothing judged
for that PR, and only the head's suite runs.
