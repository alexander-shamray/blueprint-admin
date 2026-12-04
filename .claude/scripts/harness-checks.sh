#!/usr/bin/env bash
# The payload's suite, then this repository's own suites, with no free parameter
# anywhere.
set -euo pipefail
root="$(git rev-parse --show-toplevel)"
cd "$root"

# Python is chosen once, by the payload's one rule, which holds the order and
# the floor (docs/harness-boundaries.md, *The guard launcher*).
. "$root/.claude/scripts/pick-python.sh"
pick_python || {
  echo "harness-checks.sh: no Python passes pick-python.sh's rule (docs/harness-boundaries.md, *The guard launcher*)" >&2
  exit 2
}
run_py() {
  # A module run takes -P: it puts the working directory, the root, first on sys.path, where a
  # written unittest.py would shadow the standard library (#794; docs/commands/review-branch.md).
  if [ "$1" = -m ]; then $python -P "$@"; else $python "$@"; fi
}

# One line of how long this run took and how it ended, outside every checkout
# (docs/harness-boundaries.md, *The suite's shard runner*), beside the one the
# runner writes for its part. The exit stays the suites': a record that cannot
# be made is said and never changes it.
record_run() {
  code=$?
  (run_py .claude/scripts/harness_timings.py record --script harness-checks.sh \
    --mode selective --wall "$SECONDS" --exit "$code") || true
  exit "$code"
}
trap record_run EXIT

# `--selective` runs the classes the change reaches against origin/main, and
# the whole suite for a change it cannot place; the `harness` job in ci.yml
# runs it whole. The worker count is the host's, capped: a caller who could
# set it would be a second opinion about what the suite is.
run_py .claude/scripts/shard-harness-suite.py --selective

# The roots the payload's runner does not know, each serial. `unittest discover`
# exits 5 on no tests from 3.12 on, so an empty discovery refuses this check.
# The `harness` job in ci.yml runs the same list, and
# test_harness_helpers_admin.py holds the two together.
run_py -m unittest discover -s .github/locality-gate -p 'test*.py'
run_py -m unittest discover -s .github/commit-gate -p 'test*.py'
run_py -m unittest discover -s .github/pin-gate -p 'test*.py'
run_py -m unittest discover -s .github/issue-form-gate -p 'test*.py'
run_py -m unittest discover -s tools/token-usage -p 'test_*.py'
