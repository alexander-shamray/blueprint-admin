#!/usr/bin/env bash
# `dotnet test` for /review-branch and /ship, with no free parameter anywhere.
#
# A trailing argument would choose which project to build, and an MSBuild
# property chooses a file to import. So the solution and the flags are fixed.
# Admin.Host.Tests do not need Docker; FakePlatform is in-process.
set -euo pipefail

mode="${1:-all}"
root="$(git rev-parse --show-toplevel)"
cd "$root"

# Python is chosen by the payload's one rule (docs/harness-boundaries.md,
# *The guard launcher*).
. "$root/.claude/scripts/pick-python.sh"

# One line of how long this run took and how it ended, outside every checkout
# (docs/harness-boundaries.md, *The suite's shard runner*). The exit stays the
# tests': a record that cannot be made is said and never changes it.
record_run() {
  code=$?
  if pick_python; then
    $python "$root/.claude/scripts/harness_timings.py" record --script host-checks.sh \
      --mode "$mode" --wall "$SECONDS" --exit "$code" || true
  else
    echo "host-checks.sh: no Python 3.12+, so the run's time was not recorded" >&2
  fi
  exit "$code"
}
trap record_run EXIT

case "$mode" in
  all|fast)
    dotnet test BlueprintAdmin.slnx
    ;;
  *)
    trap - EXIT
    echo "usage: host-checks.sh [all|fast]" >&2
    exit 2
    ;;
esac
