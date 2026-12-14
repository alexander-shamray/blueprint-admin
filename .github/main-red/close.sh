#!/usr/bin/env bash
# Closes each `main is red` issue named once `main` is green, its comment carrying the `Cause:` line
# docs/harness/working-rules.md, *CI*, asks of whoever closes one. Usage: close.sh <issue-number>..., with GH_REPO,
# OWNER, HEAD_SHA and RUN_URL, the green run's, set. The owner's own `Cause:` comment is repeated; with none, the line
# says what is known: the failed jobs and the red head, or the commit a revert since took back.
set -euo pipefail

[ $# -ge 1 ] || { echo "usage: close.sh <issue-number>..." >&2; exit 2; }
for issue; do
  [[ $issue =~ ^[0-9]+$ ]] || { echo "usage: close.sh <issue-number>..." >&2; exit 2; }
done

cause_of() {
  local read=$1 stated red jobs messages reverted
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
  messages=$(gh api "repos/$GH_REPO/compare/$red...$HEAD_SHA" --jq '.commits[].commit.message' 2>/dev/null) ||
    messages=''
  reverted=$(sed -nE 's/^This reverts commit ([0-9a-f]{40}).*/\1/p' <<<"$messages" | head -n 1)
  if [ -n "$reverted" ]; then
    printf 'Cause: %s failed, at %s, which was reverted before `main` went green' "$jobs" "$reverted"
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
