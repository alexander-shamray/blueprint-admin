# The locality gate

**The claim: a pull request's diff sits inside the change class its body
declares and inside the touch set it declares, leaves no path in the tree
that the tree's `.gitignore` excludes, and touches no path the owner holds.**
[`docs/change-locality.md`](../../docs/change-locality.md) §3 is the rule
for the first two; this gate is §3 enforced.

## The two rows

`docs/change-locality.md` asks every PR body to carry two rows, `| Class |`
and `| Touch set |`, and section 3 gives each class a tree set.

Every changed path is judged twice, and a path outside either set fails the
PR and is named in the verdict. The class -> tree-set map in `classes.yml`
beside this file says what a class may reach in this repository, but it cannot
say "one Host area" or "one Web feature": a Host change that also edits the SPA
is inside Class A's map, which is why the declared touch set is the second
check. A `+`-joined class is the union of its members' maps.

Class E's map is a fence as well as a reach (#885). A and B reach the Host and
SPA trees and C reaches `src/**`, which hold the project files and the SPA's
manifest, lockfile and `.npmrc`, so a path E's map names is refused under any
class that does not include E, whatever the other class's map admits. E's
tokens are compared case-folded, for the fence and for E's own reach, as the
toolchains on a Windows checkout read the names.

The duplication gate's `package.json` and `package-lock.json`, `HARNESS_PIN` in
the gate, are outside the fence and class D's. A harness sync writes them, its
body always says D, and once one has, `harness-drift` refuses any other change
to them. Any other manifest under `.github/` still needs E.

The body carries exactly one row of each, or the run is refused with exit 2
rather than judged. Half the metadata makes half the gate impossible, so a
missing row, a repeated one, a class letter outside A-E, a repeated member or
prose where a path list should be is a refusal naming the row, never its
content.

A row in a fenced example is skipped, but a row GitHub may show or hide
otherwise is refused where a line reader can see it: in a fence opened after a
list, block quote or HTML block; after an HTML comment, processing
instruction, declaration or CDATA section left open; after any other HTML
block start, or a tag opened mid-line that may hold the lines after it; after
a link reference definition, whose title may run on; and in any spelling GitHub
could still show as the table, indented, quoted, listed, without its leading
pipe, with a tab beside its label, marked up, in another case or in look-alike
letters. So is a carriage return outside a CRLF ending. `_unfenced` in
`locality_gate.py` says which lines each refusal reads. `pr-locality.sh`, the
helper `/ship` reads locally, refuses each of these with the same words, and
its mirror test pins them. The gate refuses a little more than the helper, the
safe direction. Each of these, among others, reads clean locally and goes red in
CI:

- a label it reads only after decoding a character reference, folding a
  non-ASCII look-alike, dropping a tag with a quoted `>` or ending the cell at
  a pipe a backslash escapes;
- a hiding element the helper's shorter list lacks, or one written with a
  closing slash, `<details/>`, which HTML reads as open;
- a mid-line tag or a `]:` mark inside a code span, which the helper passes over
  and the gate reads as it reads one outside;
- a row in a fence after a line that opens with `<` and starts no HTML block, an
  autolink, a lone `<` or a comment closed on its line, which the gate counts as
  a container;
- a row after a fence opened after a container that holds a line less indented
  than its opener, where GitHub may end that fence and open a new one.

It passes some bodies the helper refuses, among them:

- a label with a tag holding an unbalanced quote, as in `| Cl<x">ass | A |`,
  which the helper drops through its first `>` and the gate keeps, as GitHub
  shows it;
- a row after a hiding element opened mid-line whose end tag follows a square
  bracket, `<details>[x]</details>`, which the helper counts as left open;
- a row after a mid-line void element with a `style` or `hidden` attribute and
  no closing slash, such as an `<img>`, for which the helper looks for an end
  tag;
- a row with a tab after its closing pipe.

## The map

The map is read by a parser that accepts the one shape its header states,
because there is no stdlib YAML parser and a gate that needs a `pip install`
gets skipped. A line outside that shape, a missing class, a repeated class or
a class with no items refuses the whole map: a half-read map is a gate reading
a file other than the one a reader sees.

The glob dialect and the row grammar are `pr-locality.sh`'s. `**` crosses
directories, `*` and `?` do not, `{a,b}` is an alternation, a token also
covers everything beneath the directory it names, and every token is
repository-relative: no leading `/`, no `./`, no `..` segment, brace
alternatives included. The harness helper cannot run Python under its grant,
and CI fetches its own payload, `changedFiles` and the files endpoint included,
rather than the helper's field set, so the grammar has two implementations,
which must accept and refuse the same tokens.

## The policy

`policy.yml` beside the map holds what this repository's gate decides beyond it: whether the three-member class `A+D+E`
is a class, and the paths no class admits (#833). `pr-locality.sh` reads the checkout's copy and CI the base commit's,
so where those copies are the same the two agree on the class, and on a listed path at the root. Below a directory they
differ: the gate refuses a listed path there too, and the helper, which compares the whole path, does not hold it.

A policy outside its grammar refuses the run. Besides comments and blank lines
it holds `admit_ade: true` or `admit_ade: false`, once, and `owner_only:`,
once, with its paths under it, one a line: two spaces, a single-quoted plain
path, a colon, a space and a single-quoted reason, where a quote is doubled.

The gate also refuses a policy that is missing, or that lacks either key or
names no path, which the helper, shared with targets that have no policy,
reads as nothing held. `gates.yml` takes the file with the gate and the map,
and refuses a base whose gate names it and does not carry it.

## The changed paths

The touch-set cell is never printed, because a PR author is not a trusted
party. A changed path is the author's text too, since git permits a newline
inside a name, so each must be a plain path and one that is not refuses the
run: a verdict list with a line withheld reads as complete.

The file list can be short in two ways that its own paths do not show. The
files endpoint returns a bounded number of entries however it is paginated, so
the payload carries GitHub's `changedFiles` count and a shorter list is
refused. A rename arrives as one entry with the source in `previous_filename`,
so both ends of a rename are judged.

## Ignored paths and the owner's paths

Some paths are judged on more than their class. A path the diff leaves in the
tree that this checkout's ignore rules match is refused (#799): a force-added
`.claude/settings.local.json` is tracked, which git's own `check-ignore` passes
over unless it is told not to read the index, and once on `main` it reaches
every clone and every fork with grants and hooks no settings render controls.
The ask is `check-ignore --no-index`, case-folded as a Windows checkout reads
the rules, with no user excludes file, and a git that cannot answer refuses the
run rather than reading as "none ignored". A `removed` entry leaves nothing in
the tree, so it is not judged.

The ignore rules are the checkout's, so a pull request that also un-ignores the path passes that check. So the paths
`owner_only` in `policy.yml` names, `.claude/settings.local.json` and `.mcp.json` (#797), are refused in every class
whatever the ignore rules say, at the root and below any directory, `src/Admin.Web/.mcp.json` as the root's, each for
the reason it carries there; the policy is taken from the base commit, so the same pull request cannot lift that.
`docs/harness-local.md` *Residuals* states what this leaves open.

## Running it

Stdlib only, for the reason *The map* gives. The deciding takes JSON on stdin
and the fetching is two `gh` calls in the workflow. A file entry is a plain
path or the endpoint's own `{filename, previous_filename, status}`. `--root`
names the checkout whose ignore rules judge, the working directory by default.

```json
{"number": 190, "body": "<the PR body>", "changedFiles": 2,
 "files": [{"filename": "<path>", "previous_filename": null,
            "status": "added"}, ...]}
```

```bash
gh api "repos/{owner}/{repo}/pulls/<n>/files" --paginate \
    --jq '.[] | {filename, previous_filename, status}' |
  jq -s --argjson pr "$(gh pr view <n> --json number,body,changedFiles)" \
    '$pr + {files: .}' |
  py -3.12 .github/locality-gate/locality_gate.py
```

Exit 0 passes, 1 names each problem, 2 refuses an input it cannot judge.
`python -m unittest` in this directory is its suite.
