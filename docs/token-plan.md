# Token usage — the plan

**Goal.** A Claude Code session here spends its tokens on the change, not on
re-reading text the change does not need. Every turn re-sends the whole
context, so a prompt that stays resident costs far more than its size.
This file records where the tokens go, sequences the work that cuts them
and names the test each step passes. It follows
`alexander-shamray/blueprint-backend`'s `docs/token-plan.md`, which owns the
method: measure first, one PR per step, an exit test per step.

The figures are not restated here. [`token-usage.md`](token-usage.md) owns
them, one dated section per measurement, and every number below cites it. The
rules the steps landed are not either: `.harness/agent-rules.md`, *Subagents,
review rounds and plans*, owns them and `docs/harness/token-rules.md` their
reasons. What stays is the sequence and each step's exit, a dated record.

## 1. What the baseline says

From the 2026-10-15 baseline in [`token-usage.md`](token-usage.md):

- **Main sessions are the spend.** Subagents are a ninth of the input
  equivalent and `bug-auditor` most of that, so the backend's first target,
  the `general-purpose` agents, is not the one here.
- **A `/ship` main context is large.** Its mean is above 250k tokens a call
  and 45% of all history's input equivalent comes after a wake, when a
  session resumes into a context the cache may have dropped. #253 later
  found that share counts the calls after a wake, not cache lost to one
  (step 2).
- **What is resident is large and mostly unread.** `ship.md` alone is
  a third of the commands' total, and `CLAUDE.md` is in every turn; the
  sizes are in the baseline's table of what every turn carries.

## 2. The sequence

Each step names the issue that carries it. Steps that edit `.claude/**`
lift the edit deny for their own PR, per `harness-boundaries.md`, and land
one at a time.

### Step 1 — measure

- `tools/token-usage/` ported from the backend, with its suite. **Landed.**
- `token-usage.md` records an all-history total, a window and one named
  `/ship` run. **Landed**, with the gap in the window noted there.
- The quality sets are recorded in [`token-quality-sets.md`](token-quality-sets.md):
  a review set of deferred findings, and a sweep set, empty on 2026-10-15 and
  filled by the 2026-10-18 sweeps (that file's 2026-10-20 section). **Landed.**
  Steps 4–6 hold recall against them.
- The baseline run of `branch-reviewer` over the review set is recorded in
  the same file: 4 of 12 rows found. **Landed.** A step that shortens a
  prompt or changes a reviewer claims its exit by finding no fewer.
- The same run with `bug-auditor`, the reviewer's findings that matched no row
  verified, and a run against each PR's head, not `main`. **Landed** with #168:
  [`token-quality-sets.md`](token-quality-sets.md), its three 2026-10-15 and
  2026-10-20 sections that cite #168.

**Exit.** Attribution holds on a known session. **Passed** on the `/ship`
run `token-usage.md` names: its 88 calls are counted under `/ship` and its
three `bug-auditor` rounds under the same command.

### Step 2 — what fills a main session

Measure which tool results fill a `/ship` context (`--tools`) and cut the
largest: `Bash` output read whole where a count would do. Add one short
delegation rule and a rule to compact before a wait, since a wake into a
long context re-sends all of it. (It does, as every call does, and from a
warm cache: #253, below.)

**Exit.** A `/ship` main session's mean context under 200k a call, and
every first call after a wake writing under 5% of its context to the cache.

The exit's second half read "less than 35% of its input equivalent after a
wake" until #253 measured what that share counts: every call from a run's
first wake to its next prompt, which moves with where the first wait falls
rather than with what waking costs. The cost a wake can add is the cache
rewrite on the call after it, so that is what the exit now holds.

**Built** (#122): the rules, in `CLAUDE.md` then; `.harness/agent-rules.md`
owns them now, but for the compact-before-a-wait rule, retired below.
**Built** (#225): the `--tools` measurement, recorded in
[`token-usage.md`](token-usage.md), and the cut it names: step 6's `gh pr checks
--watch` takes `--interval 60`; its effect is read in the 2026-10-18 section
there. The owner's user-level copy of the #122 rules was retired outside this
repository. **Measured** (#252, #253): the shell reads by path and step and
the wakes by wait, in the second 2026-10-18 section there. The largest
`Bash` results are the reads between the branch and the first commit, about
half of them of the application and its tests, the work itself, and are not
cut. The compact-before-a-wait rule is **retired** from `CLAUDE.md`: no
session followed it in 81 wakes, none has a tool to, and the cost it was
written against is under 1%. **Exit met:** the 2026-10-18 Sonnet `/ship`
row is under 200k a call, and over the UTC day 2026-10-17, every model's
`/ship`, no first call after a wake wrote more than 1.2% of its context to
the cache.

### Step 3 — what every session loads

- `CLAUDE.md` cut to a locator and its hard rules, which
  `docs/harness/token-rules.md`, *What every session loads*, argues.
- `docs/harness-boundaries.md` gains an index, so a session reads the one
  residual it needs.

**Exit.** `CLAUDE.md` at least 40% under its 2026-10-15 size, and the lower
per-turn resident size shown by the step 1 report. **Landed** with this
file. The first measurement, under 2026-10-15, *since #139*, could not
split the day #139 merged. The second, under 2026-10-16, *since the day
after #139*, shows the lower per-turn size of a `/ship` and does not
attribute it to this cut. **Exit met** (#123).

### Step 4 — local review

Replace the external review loops, switched off and still resident in
`ship.md`, with one local review. **Exit** on the review quality set.

**Built** (#124): the review loop `docs/harness/token-rules.md`, *Reviewers*,
argues; the external reviewers' commands, agents, helpers, hooks, suites and
sandbox are at the tag `archive/external-reviewers`. The exit is not measured:
it holds the reviewer to the baseline recall recorded in step 1.

### Step 5 — the sweeps

`bug-sweep.md` and `security-sweep.md` read in slices from an explicit file
list, follow leads in round two onwards, and keep the commit of the last
clean sweep. **Exit** on the sweep quality set.

**Built** (#125): the slices and the mark, whose argument is
[`commands/bug-sweep.md`](commands/bug-sweep.md), *The round: fan out* and
*Where it stops*, and verification on Sonnet (`docs/harness/token-rules.md`,
*Which model a subagent runs on*). The exit is not measured yet, but it now
has a baseline: the 2026-10-20 section of
[`token-quality-sets.md`](token-quality-sets.md)
records a round-1 auditor run over the sweep set (#168). A change to the
sweeps claims its exit by finding no fewer rows on the same slices.

### Step 6 — the commands

Each command splits into a runbook and its argument, the argument read only
when the command is disputed. `ship.md` is the target; its size
is in the baseline. **Exit.** A `/ship` run reaches the same end state with a
smaller resident prompt, measured by the step 1 report.

**Built** (#126): the runbooks in `.claude/commands/` and their argument in
[`commands/`](commands/), which `test_command_runbooks.py` holds. The exit is
not measured: it waits on sessions run since (#123).

### Step 7 — the context a session carries

The backend's step 7 (its #840, the wait route of #1668 and #1670): what a
session accumulates and re-sends on a wake, rather than what it is handed.
#616 carries it here. Each part, as it stands:

- The report's `mean_context` column, so an exit reads the context a call
  re-sends from the report. **Landed** with the report itself (#139); its
  column is in [`tools/token-usage/README.md`](../tools/token-usage/README.md).
- A wait runs as one background task whose exit is the only wake. The rule
  is `.harness/agent-rules.md`'s *A wait wakes once*, its reason
  `docs/harness/token-rules.md`'s *Waits*, and `/ship` step 6 applies it.
  **Landed** with the first harness sync (#655).
- `/validate-blueprint`'s main session dispatching its passes. **No
  subject**: this repository has no such command.
- A check on the planning rule's size limit, over every plan file added
  after the rule. **Landed** with #655: the plan-size gate
  ([`.github/plan-size-gate/`](../.github/plan-size-gate/README.md)).
- A plan-writing agent handed the spec and the symbols it cites, writing in
  one pass. **Landed** with #655, in `.harness/agent-rules.md`'s *Plans*.

**Exit.** Measured over a span since #655: a `/ship` main session's mean
context, read from `mean_context`, holds step 2's exit; and every plan
added since the gate is within the limit. **Exit met** over 2026-11-10 to
2026-12-02 ([`token-usage.md`](token-usage.md), 2026-12-04): a `/ship`
main session averaged under step 2's 200k a call on either model, and no
plan was added, so the gate had none to hold.

### Step 7d — which model a subagent runs on

The backend's step 7d (its #896, and the Opus pin of #1294), carried here
by #616, as step 7 is. Which task takes which model is
`docs/harness/token-rules.md`'s *Which model a subagent runs on*, and the
rule `.harness/agent-rules.md`'s *Choose the model by who catches its
error*; neither is restated here.

- The report's `--models` view, splitting each row by the model that
  answered. **Landed** with #139; [`token-usage.md`](token-usage.md) reads
  it from 2026-10-15.
- The rule, and `model: opus` in the frontmatter of the read-only agents
  whose error is a silent miss. **Landed** with #655.
- **Owed:** the rows that table moves to Sonnet only once recall holds —
  a review recheck and a plan task's implementer — wait on a run of each
  on Sonnet over this repository's quality sets finding no fewer rows. The
  backend closed its #857 as done on 2026-12-01 with the same two rows
  still owed in its own step 7d, so there is no settled backend row to
  follow; this repository's quality sets decide its own.

**Exit.** Measured with `--models` over a span after #655: the rows the
table moves run on the named model, and the input equivalent priced per
model falls, with nothing kept on the parent's model losing recall on
[`token-quality-sets.md`](token-quality-sets.md). **Partly measured**
([`token-usage.md`](token-usage.md), 2026-12-04): the rows the table moves
ran on the named model, the reviewer always on Opus and the sweeps'
re-verification on Sonnet, but for one `Explore` spawn whose brief named
no model. Whether the priced input equivalent fell is not read, since the
report prices no model and the transcripts before #655 cover three days;
recall is not read, since no quality-set run used Sonnet.

## 3. What each step may not do

A cut that loses a finding is not a saving. Steps 4–6 each hold recall
against the step 1 quality sets. Steps 4 and 6 do not claim their exit by
finding fewer rows than the `branch-reviewer` baseline recorded there; step 5
does not claim it by finding fewer than the round-1 auditor baseline over the
sweep set, recorded in the same file on 2026-10-20.
Steps 2 and 3 move no behaviour and need no set.
