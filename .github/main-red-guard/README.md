# The main red guard

**The claim: what `ci` runs on a push to `main` and a pull request's own run
skipped has passed on that pull request's merge ref before `/ship` lands it.**
Its step 6 starts `main-red-guard.yml` once, through
`.claude/scripts/main-red-guard.sh`, and lands only on its green
(`docs/commands/ship.md`, *Step 6: the guard*). It is no required check and
runs on no review round.

## The difference

`main`'s `guard.py` reads it from the merge ref:

- **The macOS and Windows legs of `ci.yml`'s `harness` job.** On a pull request
  `harness-legs.py` lets them skip the payload's suite; a push to `main` runs
  each leg it has not already passed over the same files, runner image and
  Python. Where that rule skipped them, the guard's `legs` job does the same. It
  is a job here rather than a call of `ci.yml`, which would run every other job
  a second time. A change to `ci.yml`, or to a script that rule can
  load, starts that job whatever `main`'s copy says, whether the pull request
  makes it or `main` has since the branch forked, and so does one `main` made to
  the manifest or config the rule reads. The pull request's own run may have
  skipped them by the other version; where it did not, a leg `main` has not
  passed runs a second time.
- **Each cause in `causes.json` whose paths the pull request touches.**

GitHub does not rebuild a merge ref when `main` moves. Where `main` changed that
rule, the reach or `causes.json` after the merge was built, `decide` is red and
asks for a rebase.

A pull request that needs neither passes after the `decide` job. `since`, the
head the guard last passed on, narrows both to what changed after it, unless
`main` moved past that head or a rebase dropped it; a changed list of causes
puts each of them back on the whole pull request.

Nothing else in `ci.yml` is skipped. `workflow-lint` skips by the paths a change
moves, which are the same before and after it lands, and every other condition
there is on a leg or a result, but for the `main-red` job's, which tests nothing
and only reports a push run. `test_guard.py` holds each `if:` of every other job
in `ci.yml`, with the job and step that carries it, to a list, and the `legs`
job to the `harness` job, so a new or moved condition fails the suite until it
is in the guard or argued here. A skip decided inside a `run:` script is the
review's to read.

## Adding a cause

A cause that recurs has an issue of its own (`docs/harness/working-rules.md`,
*CI*), whose work is to remove it. Where a check would catch it before a merge,
the pull request for that issue adds an entry, and the one that removes the
cause takes it out:

```json
{"issue": 1, "paths": ["src/Admin.Host/"], "os": "windows-latest", "run": "python check.py"}
```

`paths` are prefixes, and `run` is one line of bash, run at the root of the
merge ref with Python 3.14 set up. A check that needs the .NET SDK or Node adds
that setup to the `cause` job with it.

## What it does not claim

- Nothing starts it for a pull request landed outside `/ship`: a Dependabot one
  that `/deps` merges, or one merged by hand.
- It does not test two pull requests that land one after the other on a `main`
  neither saw: each is guarded on the merge ref GitHub built for it.
- It does not build the commits a landing replays: the `commits` job builds
  them on the push, onto a `main` the pull request may never have met
  (`docs/testing.md`, *Commit gate*).
- The workflow and `guard.py` are `main`'s, and `causes.json` is the merge
  ref's, so a pull request that cuts a cause is the review's to read.
- The `legs` and `cause` jobs run the pull request's code in `main`'s cache
  scope. They hold read grants alone and no secret, a fork's pull request is
  refused before a checkout, and `cache-mode: read` lets them save no cache
  there, which `.github/pin-gate/test_pin_gate.py` holds.
- The merge ref's own `harness-legs.py` names the record a leg looks for, so a
  pull request that edits what the key hashes is the review's to read.
- A flake the guard meets is red, and stops the landing as any red check does.
