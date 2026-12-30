# Harness-local: blueprint-admin

What the payload's commands name by role, filled in for this repository.
The four headings are fixed by the payload's `docs/harness-boundaries.md`,
*Managed files*; this file is the repository's own and no sync writes it.

## Documents

| Role | Path |
|---|---|
| Change contract | `docs/change-locality.md` |
| Style guide | `docs/style-guide.md` |
| Testing document | `docs/testing.md` |
| Product specification | `docs/superpowers/specs/2026-09-14-blueprint-admin-design.md` |
| Roadmap | none |
| Closed records | `docs/superpowers/plans/` |
| Measurements | `docs/token-usage.md`, `docs/token-quality-sets.md` |

The change contract's class map is `.github/locality-gate/classes.yml`, which
its §3 cites. The plans are the frozen delivery record of phases 0–5; a branch,
commit or pull request for a task from one takes its `## Task n:` heading.

A branch's type falls out of what it touched: `docs/**` alone is `docs/`;
`.editorconfig`, `CLAUDE.md`, `AGENTS.md`, `.claude/**`, `.harness/**`,
`tools/**`, CI, `.mcp.json`, `.codeindexignore`, `src/Admin.Web/package.json`,
`src/Admin.Web/eslint.config.js` and `src/Admin.Web/.prettierrc` are `chore/`;
`src/Admin.Host/**`, `src/Admin.Mcp/**`, `src/Admin.Web/**` and `tests/**` are
`feat(<scope>)/`, `fix/` or `refactor/`, as the diff decides. A `/deps`
repair is the exception: the night forks it as `fix/deps-<cause>-<issue>`
whatever it touched (`docs/commands/deps.md`).

## Ship checks

Selected by what the diff touched:

- **`bash .claude/scripts/host-checks.sh all`** whenever the change reaches
  `src/Admin.Host/**`, `src/Admin.Mcp/**`, `tests/**`, `*.csproj`,
  `Directory.*.props`, `Directory.*.targets` or `BlueprintAdmin.slnx`.
- **`bash .claude/scripts/npm-checks.sh all`** whenever it reaches
  `src/Admin.Web/**` or that project's lockfile, eslint or prettier config.
  **A new worktree has no `node_modules`**: run
  `bash .claude/scripts/spa-ci.sh` once first, which is `npm ci`, and again when
  `package.json` or the lockfile is dirty.
- **`bash .claude/scripts/harness-checks.sh`** whenever it reaches `.claude/**`,
  `.harness/**`, `.github/locality-gate/**`, `.github/commit-gate/**`,
  `.github/pin-gate/**`, `.github/issue-form-gate/**` or
  `tools/token-usage/**`. It runs what the change reaches of the payload's
  suite, through `shard-harness-suite.py --selective`, then those roots; CI
  runs it whole. `tools/game-day/`'s suite is `game-day.yml`'s, not this
  script's.
- A docs-only change runs `fast` or nothing and says which.
- **The Playwright suite is CI's `smoke` job and is not run here**: it needs the
  host under FakePlatform and a browser, and a suite that passed because nothing
  was listening would be worse than none. The PR body says plainly it was not
  run.

A gate that reports a pass over nothing is ranked critical by `/bug-sweep`. Here
that means the locality gate, the pin gate, the `harness` and `gate-suites`
jobs, `dotnet test`, `npm test` and `smoke`.

The checks `/ship` step 6's wait requires: `closure-gate`, `commit-gate`,
`commits`, `drift`, `harness (macos-latest)`, `harness (ubuntu-latest)`,
`harness (windows-latest)`, `harness-drift`, `host (ubuntu-latest)`,
`host (windows-latest)`, `locality-gate`, `pin-gate (ubuntu-latest)`,
`pin-gate (windows-latest)`, `smoke` and `web`.
`rulesets/main.json` in `blueprint-harness` owns what the `main` ruleset
requires. A check is added here first, so the wait is not short of the ruleset;
no gate compares the two.

## Residuals

What the managed files do not state because only this repository's tree or
toolchain makes it true. The harness's `IMPORT.md`, *Admin audit, pinned at
38815924*, names each one's source line in this repository's copy before the
first sync.

**A bare `#NN` under `.claude/`, `docs/harness/` or `docs/commands/`, or in
`docs/harness-boundaries.md`, is not an issue here.** The machinery was built
in `alexander-shamray/blueprint-backend` and the harness, and their arguments
are kept verbatim, so chase such a number there. A citation in a file this
repository owns means this repository, `docs/commands/review-branch.md`
among them.

**The code index's search limit is 5 here.** The managed skill and hint say
`--limit 3`, backend's measurement; on this corpus 3 loses 2 of 8, measured at
5, and a managed file has no seam for it. A search here carries `--limit 5`,
which the grant admits.

**`.mcp.json` is tracked here, so a branch carries its own MCP server command**
(#797). It is shared so that Claude in every clone uses the same map, so the
wider residual `docs/harness-boundaries.md` gives a target that tracks it holds
here (*The approval of `.mcp.json`'s servers belongs to a directory, so the
fork carries it*): any branch, once the owner checks it out, runs the
`command`, `args` or `env` it gave a server under the by-name approval. No deny
in `.claude/settings.json` names the file, so a session may edit it as well
(*What bounds a session now* there). What the locality gate refuses of a change
to it: `.mcp.json` in every class, by `owner_only` in
`.github/locality-gate/policy.yml`, so a change reaches `main` only by a pull
request that first changes the policy, and nothing guards a branch checked out
before its pull request is judged.

**The locality gate reads the pull request's own ignore rules** (#799).
`gates.yml` runs it in the pull request's checkout, so a path force-added
beside a `.gitignore` edit that un-ignores it passes the ignored-path check.
What holds is `owner_only` in `.github/locality-gate/policy.yml`, read from the
base commit, which refuses `.claude/settings.local.json` and `.mcp.json` in
every class whatever the ignore rules say; any other ignored path, un-ignored
in the same pull request, is the review's to read.

**Code a session writes runs unjudged through a granted check helper, and only
the trust boundary stands** (#310). `/ship` can write `src/**`, `tests/**` and
`tools/**` beside `host-checks.sh`, `npm-checks.sh` and `harness-checks.sh`,
which run what the tree holds, so a written test, spec or
`tools/token-usage/test_*.py` module executes as host code no hook judges. That
is the job, so the residual is stated and not closed: the unattended chain's
only input is the branch it works on, the review reads the diff before the
merge, and `/ship` step 6 merges only once every check on the pushed head has
passed. `main`'s ruleset (id 23805274) carries the required checks, so a merge
outside `/ship` waits on them too (#530). A required check is a job's name or a
commit status's context, matched by that name, so it holds a red or missing
check and not one a pull request rewrote under the same name: that is the
review's to read.

**A project file stays editable, and the pin gate is what holds it** (#542,
#547). `*.csproj` is MSBuild that `host-checks.sh` runs, the same class of input
as `src/**`, and a supply-chain input that `Directory.Packages.props` does not
close: it can name its own version with `VersionOverride`, opt out of central
management or add a feed. `.github/pin-gate/` refuses each in CI. A session can
edit that gate too, since `.github/**` is not denied here, a deny on it being a
new stop on ordinary CI work, so its enforcing run takes both judges from the
base commit, in `pin-gate.yml`, a `workflow_run`
workflow the pull request cannot alter (#886, #967); the README there says what
that still leaves to the review. `/style-pass` used to deny `*.csproj` in its
frontmatter; a managed command has no per-target line and a settings deny
would also stop `/ship`, so that is lost.

**`pin-gate.yml` posts verdicts from a `workflow_run` workflow** (#886,
#967). `docs/harness-boundaries.md` sets verdicts posted from one aside, under
*Managed files*, as a redesign for the gates; this target took it for the pin
gate alone, once GitHub's default policy left `pull_request_target`, its first
trigger, never starting. Its judging legs hold read grants alone and refuse a
fork's head before any checkout; the two jobs that write commit statuses run
nothing of the head; and it files no issue, so the red-main filers' reading of
`workflow_run` under *Headless dispatched sessions* does not reach it. The
cache this event would expose is closed by `cache-mode: read`, as the pin
gate's README says.

**The files MSBuild and NuGet load without being asked are editable, and the
pin gate and the review hold them** (#311). The solution's
`before.`/`after.`/plain `.slnx.targets`, and a `NuGet.Config` in any casing but
the root's own `nuget.config`, are untracked, so no listing of tracked files
reaches them, yet an `Exec` in such a `.targets` runs under the granted
`host-checks.sh` and the build reports success. `.harness/config.json` denied
an `Edit` of each until its `Edit` denies were dropped
(blueprint-harness#868, the owner's decision of 2026-12-06), so what a session
writes there runs as *Code a session writes* above does, and a tracked one
reaches `main` only past the pin gate, whose README says what it refuses. An
untracked one reaches no pull request and stays on the machine: a
`*.csproj.user`, or a `*.nuget.g.targets` planted in an `obj` tree, which a
restore that finds nothing changed does not rewrite. The root `nuget.config`,
which names the GitHub Packages feed the assistant's core restores from (#435),
is tracked, and a change to its feeds is the review's to read. The root
stoppers, `Directory.Build.targets`, `Directory.Build.rsp`,
`Directory.Solution.props` and `Directory.Solution.targets` (#795), are tracked
so that MSBuild's walk upward for each name ends at the root, as
`Directory.Build.props` already ends it for that name: the three XML ones are
empty projects, and the `.rsp` holds comments alone, the one response file the
pin gate admits. NuGet merges a `NuGet.Config` from every directory above the
root, which no root file stops. Both guards refuse those names there, in any
directory above a checkout the session stands in
(`docs/harness-boundaries.md`, *Above a checkout, both guards refuse the names
a build loads from there*), so what is left above the root is that paragraph's
to state.

**The SPA toolchain is editable, and the granted runners execute it.** This
repository's `/ship` and `/pr` denied `package.json`, `angular.json`, `tsconfig`,
the eslint and prettier configs and `**/*.config.*` in their frontmatter, and
`/style-pass` a narrower set, without the eslint and prettier files it edits. The
payload's commands carry none of it, and `npm-checks.sh` and `spa-ci.sh` are
settings allows that hold every turn. A session can therefore edit a script or a config and run it with no
prompt, as it already can with a spec through `npm test`. No settings deny
replaces them, since 25 edits in three weeks were ordinary Class E and tooling
work; review and CI stand. An `.npmrc`, which moves the registry `spa-ci.sh`
installs from, is editable too (blueprint-harness#868), and its change is class
E and the review's to read; what guards
`package.json`'s `scripts` block, which names what `npm-checks.sh` runs, is
`docs/harness-boundaries.md`'s *Dependency manifests* to say. `/style-pass`
edits `eslint.config.js` and runs the linter it configures, which is the pass's
job.
Only the local `/review-branch` still denies the executed configs, and
`test_the_auto_load_surface_is_denied` holds that list.

**No deny names a dependency manifest.** `.claude/settings.json` denies neither
`Directory.Packages.props` nor `package.json`, so a version change to either is
a session's. Whatever else a guard refuses in them, and where it reads their
names from, is `docs/harness-boundaries.md`'s *Dependency manifests* to say, and
this file restates none of it. `test_no_deny_names_a_dependency_manifest` holds
the absence of a deny and reads only the settings, so it holds whatever that
section rules.

**The auto-mode classifier has refused `/ship`'s merge, and no grant in this
tree answers it** (#613). Under a user-level `"defaultMode": "auto"`,
`gh-pr-merge.sh` was refused as "Merge Without Review" with every step 6 gate
read in the same turn: it refused #611, #612 and #614 and let #609 through. The
owner's `autoMode.environment` already trusted this repository's `origin`
throughout, so trust was not the remedy; the owner added an `autoMode.allow`
entry on 2026-11-01, #615 then landed unrefused and #613 closed. One landing is
not a proof, so a new refusal stays `/ship`'s stop with the owner's line, and
reopens #613.

**The managed `pr-locality.sh`, run on an open pull request, passes a dependency
file under A, B or C, and the gate here refuses it.** The helper reads each
class's map as a reach only; `.github/locality-gate/locality_gate.py` also
refuses a path class E's map names unless the class includes E (#885) or the path is in its `HARNESS_PIN`. A body
that changes a project file, the SPA manifest, lockfile or any other file that
fence covers inside the declared class's own map, without E, gets a clean
verdict from that helper. `gh-pr-create.sh` runs the gate itself before it opens
one, so such a body is refused there; what is left is a file pushed after the
pull request is open, which goes red in CI, and whose answer is a narrower diff
or the change filed.

**A session writes the task list as `.harness/agent-rules.md` says, by no route
of this repository's own.** The file sits outside every checkout;
`.harness/config.json` `task_list` names it, and a `dispatch_board.py tasks`
call with no run finds it from the main checkout's copy, from a worktree as
well (`task_list()`); the forms that take a run read the path passed in
`--tasks`. `docs/harness/task-list.md`, *The events and their calls*, says which
forms are which. *Working in a target* in
`.harness/agent-rules.md` says which writes go through those calls. The main
checkout's root may hold a gitignored `TODO.md` link for the user's editor; the
edit guard refuses a write through it.

**A cheaper reviewer or model answers to this repository's recall.** The managed
`docs/harness/token-rules.md` waits on a target's recall sets; here they are
`docs/token-quality-sets.md`. To claim a reviewer or a prompt change, check out
a row's merge base so the defect is present, run the candidate, count a row
found when a finding names its file and the same fault, and hold the count at no
fewer than the baseline that file records. A cut that loses a finding is not a
saving (`docs/token-plan.md`, §3).

**The lockfiles leave the sweep's helper.** This repository's own
`sweep-slices.sh` counted `src/Admin.Web/package-lock.json` as generated and
read it mechanically. The payload's helper reads no lockfile, so
`.harness/sweep-rows.tsv` gives it, and the duplication gate's, a `samples` row,
which counts a file with no fence unread, and `TheLockfile` in
`.claude/scripts/test_sweep_slices_admin.py` holds every tracked lockfile to the
two promises instead: every `resolved` on the npm registry over https, but for
the owner's scope, which comes from GitHub Packages and nowhere else, and a
sha512 on every entry that is not a link, bundled or the root. A sweep run no
longer refuses on a fault; the `harness` job does.

**A set-up step the change itself breaks is read as the runner's.** `runner_steps`
in `.harness/config.json` names some actions' steps by their opening, and three
of them take an input from the tree: `actions/setup-dotnet` reads `global.json`,
`actions/setup-node` reads `.nvmrc`, and the `drift` job's checkout of the
backend reads `.github/drift/backend.sha`. A pull request that names a version or
a commit that does not exist is red there, and `/ship` reruns it and then hands
back a `runner:` line, not a `checks:` one. It never merges, since the check
stays red. The entries stand because a download that fails is what these steps
are mostly red for, and GitHub's record does not tell the two apart (#1300), so
read a `runner:` line at one of them beside the pull request's own files.

## Review examples

The kinds of finding this repository's surface produces, which
`docs/harness/working-rules.md`, *What counts as a finding*, and the
`branch-reviewer` profile read here. They are the first four of the list the
local `.claude/commands/review-branch.md` keeps in its own *What counts as a
finding*, whose fifth and sixth the working rules state as their first and
second:

1. **Document ↔ code drift**: samples, pins, type names, provider order,
   endpoints, ports, credentials. The design spec and `README.md` make checkable
   claims; `AdminOptions.cs` owns ports and sibling paths.
2. **Cross-document / `CLAUDE.md` contradictions**: two rules that cannot both
   be true, or a planned tree stated as present. A stale restatement is a finding
   only if this branch **introduces or edits** it (`docs/change-locality.md` §2).
3. **Pin drift**: `Directory.Packages.props` vs a `PackageReference`;
   `src/Admin.Web/package.json` vs its lockfile; `global.json` vs the SDK the
   host builds with.
4. **CI drift**: `.github/workflows/ci.yml` against `docs/testing.md`.
