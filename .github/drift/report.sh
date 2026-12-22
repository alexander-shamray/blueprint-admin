#!/usr/bin/env bash
# Writes what drift-pin.yml found on the standing `Drift pin tracker` issue, and keeps one work issue open only while
# bumping the pin is owed: the drift tests are red at the backend's tip, or green with the pin behind for over a week.
# Usage: report.sh, with GH_REPO, PIN, TIP, DRIFT (the drift step's outcome, unread at the tip) and RUN_URL set, and
# NOW, in epoch seconds, where a test fixes the clock.
set -euo pipefail

[ $# -eq 0 ] || { echo "usage: report.sh" >&2; exit 2; }
BACKEND=alexander-shamray/blueprint-backend
STANDING='Drift pin tracker'
# gh-issue-owned.sh admits this title to /dispatch, so the two move together.
WORK="drift pin is behind blueprint-backend's main"
WEEK=$((7 * 24 * 60 * 60))
now=${NOW:-$(date +%s)}
today=$(jq -rn --argjson now "$now" '$now | todateiso8601')

# The oldest open issue of a label and an exact title. A list as long as its limit may be cut short of it, which would
# read as none and file a second.
open_issue() {
  local list
  list=$(gh issue list --state open --label "$1" --limit 1000 --json number,title) || return 1
  [ "$(jq length <<<"$list")" -lt 1000 ] ||
    { echo "::error::the $1 issue list reached its limit and may be cut" >&2; return 1; }
  jq -r --arg t "$2" 'map(select(.title == $t) | .number) | min // empty' <<<"$list"
}

compare="https://github.com/$BACKEND/compare/$PIN...$TIP"
owed='' behind='' since=''
if [ "$PIN" = "$TIP" ]; then
  state=level
else
  case "$DRIFT" in
    success) state=green severity=low other=medium verdict='green: bumping the pin is the whole change' ;;
    failure) state=red severity=medium other=low
      verdict='red: the bump carries the fix that brings the copied facts back in line' ;;
    *) echo "::error::unexpected drift outcome '$DRIFT'" >&2; exit 1 ;;
  esac
  # A rebase landing dates each commit it puts on `main`, so the oldest commit the pin lacks says when the pin fell
  # behind. The pinned commit's own date would make the first merge after a quiet week overdue at once.
  behind=$(gh api "repos/$BACKEND/compare/$PIN...$TIP?per_page=1&page=1" \
    --jq '.commits[0].commit.committer.date // empty')
  age=$(jq -rn --arg at "$behind" --argjson now "$now" '$now - ($at | fromdateiso8601)') ||
    { echo "::error::no date for the first commit past the pin: '$behind'" >&2; exit 1; }
  if [ "$state" = red ] || [ "$age" -gt "$WEEK" ]; then owed=1; fi
fi

# Both are read before anything is written, so a failed read leaves the issues as they were.
standing=$(open_issue tracking "$STANDING")
work=$(open_issue enhancement "$WORK")
if [ -n "$standing" ]; then
  since=$(gh issue view "$standing" --json body --jq .body | tr -d '\r' |
    sed -nE "s/^- State: $state since ([0-9TZ:-]+)\$/\1/p" | head -n 1)
fi
since=${since:-$today}

if [ -n "$owed" ]; then
  line="The drift tests against blueprint-backend's main at $TIP are $verdict; severity $severity. The pin has been behind since $behind. Compare: $compare. Run: $RUN_URL"
  if [ -n "$work" ]; then
    # The last verdict alone, since one that returns at the same tip is news again.
    said=$(gh issue view "$work" --json body,comments \
      --jq '[[.body, .comments[].body] | join("\n") | scan("[0-9a-f]{40} are (?:green|red):")] | last // empty')
    if [ "$said" = "$TIP are $state:" ]; then
      echo "#$work already says $TIP is $state"
    else
      gh issue comment "$work" --body "$line"
      body=$(gh issue view "$work" --json body --jq .body)
      gh issue edit "$work" --add-label "$severity" --remove-label "$other" \
        --body "${body/"**Severity:** $other"/"**Severity:** $severity"}"
    fi
  else
    url=$(gh issue create --title "$WORK" --label enhancement --label "$severity" --label code --body "**Kind:** enhancement. **Severity:** $severity: \`ci\`'s \`drift\` job reads blueprint-backend at the commit \`.github/drift/backend.sha\` pins, $PIN, and the backend's main has moved past it.

$line

Bump \`.github/drift/backend.sha\` to the newest tip in a pull request; its \`drift\` check says whether the copied facts still hold. A later run closes this issue once the bump is no longer owed.

Found by \`.github/workflows/drift-pin.yml\`, which reads the backend's main daily and on every change to the pin.")
    work=${url##*/}
    [[ $work =~ ^[0-9]+$ ]] || { echo "::error::the work issue was not filed: $url" >&2; exit 1; }
  fi
elif [ -n "$work" ]; then
  if [ "$state" = level ]; then
    why="The pin is at blueprint-backend's main, $TIP"
  else
    why="The drift tests are green at blueprint-backend's main, $TIP, and the pin has been behind only since $behind, so no bump is owed yet"
  fi
  gh issue close "$work" --comment "$why: $RUN_URL"
  work=''
fi

case "$state" in
  level) tests="not run by this workflow, as the pin is the tip: \`ci\`'s \`drift\` check runs them there" ;;
  green) tests='they pass' ;;
  red) tests='they fail' ;;
esac
report="Where \`.github/drift/backend.sha\` stands against blueprint-backend's main. No pull request implements this issue, and it stays open.

- Pin: $PIN
- Backend's main: $TIP
- Drift tests at that tip: $tests
- State: $state since $since
- Behind since: ${behind:-not behind}
- Work issue: ${work:+#}${work:-none owed}
- Compare: $compare
- Last run: $RUN_URL

\`level\` is a pin at the tip; \`green\` and \`red\` are the drift tests' verdict at the tip while the pin is behind it. A work issue is opened when they are red, or green with the pin behind for more than seven days.

Written by \`.github/drift/report.sh\`, which \`.github/workflows/drift-pin.yml\` runs daily and on every change to the pin; an edit by hand is overwritten."
if [ -n "$standing" ]; then
  gh issue edit "$standing" --body "$report"
else
  gh issue create --title "$STANDING" --label tracking --label agent-skip --body "$report"
fi
