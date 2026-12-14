#!/usr/bin/env bash
# Closes each `main is red` issue named once `main` is green, its comment carrying the `Cause:` line
# docs/harness/working-rules.md, *CI*, asks of whoever closes one. Usage: close.sh <issue-number>..., with GH_REPO,
# OWNER, HEAD_SHA and RUN_URL, the green run's, set. The owner's own `Cause:` comment is repeated; with none, the line
# says what is known: the failed jobs, the red head, and whether a revert since took that head or its pull request back.
set -euo pipefail

[ $# -ge 1 ] || { echo "usage: close.sh <issue-number>..." >&2; exit 2; }
for issue; do
  [[ $issue =~ ^[0-9]+$ ]] || { echo "usage: close.sh <issue-number>..." >&2; exit 2; }
done

cause_of() {
  local read=$1 stated red jobs pr reverted
  stated=$(jq -r 'last(.comments[] | select(.author.login == env.OWNER) | .body | split("\n")[]
    | select(test("^Cause: *[^ \r]"))) // empty' <<<"$read" | tr -d '\r')
  [ -z "$stated" ] || { printf '%s' "$stated"; return; }
  # Only a commit id and the filers' own `- \`job\` (conclusion)` lines are taken from the body.
  red=$(jq -r '.body | capture("\\bat (?<sha>[0-9a-f]{40})\\b").sha // empty' <<<"$read" | tr -d '\r')
  jobs=$(jq -r '[.body | split("\n")[] | capture("^- `(?<job>[A-Za-z0-9 (),_-]+)` \\([a-z_]+\\)").job]
    | unique | map("`" + . + "`") | join(", ")' <<<"$read" | tr -d '\r')
  [ -n "$jobs" ] || jobs='a job its issue does not name'
  if [ -z "$red" ]; then
    printf 'Cause: not stated, and its issue names no red commit; %s failed' "$jobs"
    return
  fi
  if [ "$red" = "$HEAD_SHA" ]; then
    printf 'Cause: a flake in %s, at %s, the red run'"'"'s head, which passed when run again' "$jobs" "$red"
    return
  fi
  # git-revert-pr.sh's `Reverts: #<n>` against the red head's own `PR: #<n>`: any other revert since answers something
  # else, and naming it would count a cause that never was.
  pr=$(gh api "repos/$GH_REPO/commits/$red" --jq '.commit.message' 2>/dev/null |
    sed -nE 's/^PR: #([0-9]+)[[:space:]]*$/\1/p' | tail -n 1) || pr=''
  reverted=$(gh api "repos/$GH_REPO/compare/$red...$HEAD_SHA" --jq '.commits[].commit.message' 2>/dev/null |
    tr -d '\r' | awk -v red="$red" -v pr="$pr" '
      index($0, "This reverts commit " red) == 1 || (pr != "" && $0 == "Reverts: #" pr) { n++ } END { print n + 0 }') ||
    reverted=0
  if [ "$reverted" -gt 0 ]; then
    printf 'Cause: %s failed, at %s, which was reverted before `main` went green' "$jobs" "$red"
  else
    printf 'Cause: not stated before `main` went green; %s failed, at %s, the red run'"'"'s head' "$jobs" "$red"
  fi
}

for issue; do
  read=$(gh issue view "$issue" --json body,comments)
  cause=$(cause_of "$read")
  gh issue close "$issue" --comment "\`ci\` is green on \`main\` again at $HEAD_SHA: $RUN_URL

$cause"
done
