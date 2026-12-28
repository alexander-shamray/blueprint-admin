# Change locality — the operating contract

How an agent works this repository so that a fix touches its own slice and
nothing shared, so that code is the source of trust, and so that several
agents can run at once without meeting in the same file.

This file does not replace the design spec. Where the spec and compiled code
with green tests disagree about a **fact**, the code is right. A document is
amended when a **rule** moved, never to restate a fact the code already owns.

The class → tree-set map the locality gate reads is
[`.github/locality-gate/classes.yml`](../.github/locality-gate/classes.yml).
That file is the owner of the paths; this table states the rule in words.

## 1. Source of trust, in order

A lower layer cites a higher one by name. It never copies the value.

1. **Gates and tests.** Green means the claim they cover is true: `dotnet test`
   on `BlueprintAdmin.slnx`, `npm run lint` / `npm test` / `npm run build` in
   `src/Admin.Web`, Playwright against FakePlatform, the `harness` job, the
   locality gate.
2. **Code.** `AdminOptions`, `Program.cs`, the SPA composition roots, OpenAPI
   as the platform returned it.
3. **The design spec**,
   [`docs/superpowers/specs/2026-09-14-blueprint-admin-design.md`](superpowers/specs/2026-09-14-blueprint-admin-design.md)
   — §1 before behaviour, §13 before adding any. Outranked by the code on a
   matter of fact.
4. **Git.** Commit body argues the change; the PR body is the house form.
5. **`CLAUDE.md`** and the files it points at. How to act here.

**`docs/superpowers/plans/` is a delivery record, not a specification.** Do
not edit it to match what the code became.

## 2. The rule

**Every fact has exactly one owner, and every other mention cites the owner.**
If you meet a stale restatement while doing something else, leave it.

Never write, in any document:

- a number of tests, screens or lines;
- a package version outside `Directory.Packages.props` or
  `src/Admin.Web/package.json`;
- a port, timeout or URL as a raw integer in a second place —
  `AdminOptions.cs` owns those;
- "since PR-NN" or the history of how a rule was corrected.

A measurement in a commit or PR body, as of a named date or commit, is not a
restatement.

## 3. Change classes

Name the class and the touch set before editing. A change that needs two
classes names both (`C+E`, `A+D`) and its touch set is the union. None takes
three: the `A+D+E` that `/pr` admits is backend's, for a service's own work,
and this repository has no service, so `admit_ade` in
[`.github/locality-gate/policy.yml`](../.github/locality-gate/policy.yml)
leaves it out, and the gate and `pr-locality.sh` both refuse it.

**CI reads both rows.** The `gates` job in `.github/workflows/gates.yml` judges the change, and the workflow posts the
verdict as `locality-gate`, which fails a PR on a path outside the class map or the declared touch set, on a path class
E's set names under a class that does not include E (a harness sync's npm pin aside, `HARNESS_PIN` in the gate), on a
path it leaves in the tree that its own `.gitignore` matches, force-added or not, and in any class on a path
`owner_only` in `.github/locality-gate/policy.yml` names, at the root or below any directory, with its reason.
`/review-branch` and `/ship` also run `bash .claude/scripts/pr-locality.sh`, which holds an `owner_only` path at the
root alone, so its pass on a nested one is not the gate's.

| Class | Examples | May touch | Never touches |
|---|---|---|---|
| **A — local** | one Host area (Jobs, Broker, Trace), one SPA screen | one tree under `src/Admin.Host/**` or `src/Admin.Web/src/app/features/<name>/**`, and its tests | the other product (Host vs Web) in the same PR unless the touch set names both and the class is not A; `CLAUDE.md`; the harness |
| **B — shared mechanism** | `AdminOptions`, SSE client, identity state, `LoopbackOriginGuard` | one shared Host or `src/Admin.Web/src/app/core/**` / `shared/**` area, and the one screen spec that proves the wiring | two core areas in one PR; the frozen plan |
| **C — a rule moved** | FakePlatform becomes required for a new surface; loopback policy tightens | code and tests; the single spec section the change amends | every historical paragraph; the plan; `CLAUDE.md` |
| **D — docs or harness** | a new `/command`, this contract, a CI job | only the documents, `tools/**`, `.claude/**`, `.github/**`, `.harness/**`, `CLAUDE.md`, and root config the touch-set row names | `src/**` — that absence is load-bearing |
| **E — dependency graph** | add a package, raise a pin | `Directory.Packages.props` with the `.csproj`; or `src/Admin.Web/package.json` with the lockfile; `global.json` / `BlueprintAdmin.slnx` when those pins move; `nuget.config` or an `.npmrc` when a package's source, or whether npm runs install scripts, does | the sections that use the package |

Notes:

- **A touch set widened mid-work carries its reason beside the token**,
  before the pull request opens; once it is open the class is final, the
  `| Touch set |` row grows only as `.claude/commands/pr.md` *The class and
  the touch set* allows, and any other file outside it is narrowed away or
  its fix filed. A
  file added after the first edit joins the `| Touch set |` row backticked,
  with its reason after the closing backtick, as
  `` `docs/x.md` (added: why) ``: the form `/pr` prescribes, which both
  readers of the row, the gate and `pr-locality.sh`, accept and drop unread.
  A reason that fits neither that form nor one line is a sentence below the
  table. A row widened with no reason given is a finding for
  `/review-branch`.
- **`Program.cs` is the host composition root.** A Class A change that has to
  edit it has outgrown its class.
- **A spec beside the file it covers moves with it.**
- **`package.json` and `package-lock.json` move together.** Same for a
  `PackageReference` and `Directory.Packages.props`.
- **Nothing in `../blueprint-backend` or `../blueprint-frontend` is this
  repository's class.** Raise the fact there.

## 4. Parallel work

One worktree and one branch per agent, via `/branch`.

| Agent owns | Notes |
|---|---|
| one Host area under `src/Admin.Host/<area>/**` | never two agents on `Jobs/` or `Config/` at once |
| one SPA feature under `src/Admin.Web/src/app/features/<name>/**` | |
| `src/Admin.Web/src/app/core/**` or `shared/**` | one agent only |
| `.claude/**` | one agent only: `settings.json` is rendered whole, so two changes to it conflict |

Repo-wide mutexes (one agent at a time):

```
Program.cs                      AdminOptions.cs
src/Admin.Web/package.json      src/Admin.Web/package-lock.json
Directory.Packages.props        BlueprintAdmin.slnx
.github/workflows/ci.yml        .claude/settings.json
```

## 5. The procedure

1. Name the class and the touch set before the first edit; copy them into the
   PR body's `| Class |` and `| Touch set |` rows when `/pr` opens it.
2. Search **code** for the symbol, not the value in docs.
3. Write the test first, then the change.
4. Run `bash .claude/scripts/host-checks.sh fast` and
   `bash .claude/scripts/npm-checks.sh fast` for anything under `src/`;
   `all` on both before the PR opens. [`testing.md`](testing.md) has the rest.
5. Commit with `/commit`. Open the PR with `/pr`.
6. Stop. Do not invent platform behaviour the gateway already owns.

## 6. What still applies

The rules every target shares, on keeping `main` green, closing issues and
Dependabot pull requests among them, are `docs/harness/working-rules.md`'s.
What this repository adds:

- FakePlatform is first-class: a new endpoint works against the fakes and the
  Playwright smoke covers its screen.
- Exact pins, both toolchains.
- A Dependabot pull request (`.github/dependabot.yml`) declares no class and
  no touch set and carries no `PR:` trailer, so the `gates` job's
  `locality-gate` and `commit-gate` stand down when `dependabot[bot]` opened
  it **and made every commit in it**: Dependabot's address as author and
  GitHub's (`noreply@github.com`) as committer, as its own commits and
  rebases carry. The other jobs in `ci.yml` run on it as on any pull request.
  A local rebase or amend keeps Dependabot as the author but makes you the
  committer, so it runs both gates. So do a commit anyone else pushes and a
  merge commit from *Update branch*, and the pull request then needs the rows
  and the trailers like any other. `@dependabot recreate` drops such commits.
  A commit that only claims both addresses is a deliberate bypass: branch
  protection and the owner's review bound that, not this check (#400).
- The dialect in [`style-guide.md`](style-guide.md).
- Loopback only; no credential store; at the phone's address, the reads
  `PhoneAccess.Reads` lists and nothing else (spec §8).

## 7. Checklist

```
[ ] Class named (A/B/C/D/E) in the PR body
[ ] Touch set listed there; nothing outside it is edited
[ ] Symbol searched in src/ and tests/, not the value in docs/
[ ] Test written first; host-checks.sh and npm-checks.sh fast green, all before the PR
[ ] Spec amended in the same PR only if a rule moved; plans/ untouched
[ ] No present-tense count, version or raw port written outside its owner
[ ] Mutex surfaces this PR needs are named
```
