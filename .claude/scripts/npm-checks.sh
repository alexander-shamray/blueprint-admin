#!/usr/bin/env bash
# The local gate for /review-branch and /ship: fixed script names and flags,
# one mode word from a closed set. It closes the executor, not the manifest
# (docs/commands/review-branch.md, *The frontmatter denies, and what stays
# open*); only the trust boundary stands (docs/harness-local.md, *Residuals*),
# and docs/testing.md owns the e2e run.
set -euo pipefail

mode="${1:-all}"
root="$(git rev-parse --show-toplevel)"
cd "$root/src/Admin.Web"

# Python is chosen by the payload's one rule (docs/harness-boundaries.md,
# *The guard launcher*).
. "$root/.claude/scripts/pick-python.sh"

# One line of how long this run took and how it ended, outside every checkout
# (docs/harness-boundaries.md, *The suite's shard runner*). The exit stays the
# checks': a record that cannot be made is said and never changes it.
record_run() {
  code=$?
  if pick_python; then
    $python "$root/.claude/scripts/harness_timings.py" record --script npm-checks.sh \
      --mode "$mode" --wall "$SECONDS" --exit "$code" || true
  else
    echo "npm-checks.sh: no Python 3.12+, so the run's time was not recorded" >&2
  fi
  exit "$code"
}
trap record_run EXIT

case "$mode" in
  all)
    # The web job of .github/workflows/ci.yml, in its order, less `npm ci`,
    # which this script assumes has run (docs/testing.md), and `npm audit`,
    # which asks the registry. Lint first because it is the cheapest and the
    # most often red; build last because it is the slowest and a type error
    # has usually already surfaced in the tests.
    npm run lint
    npm test
    npm run build
    ;;
  fast)
    # Everything but the production build. `ng build` is the long pole, and it
    # re-typechecks what `ng test` has already compiled, so this is the mode for
    # a loop that runs on every edit.
    npm run lint
    npm test
    ;;
  lint)
    npm run lint
    ;;
  test)
    npm test
    ;;
  build)
    npm run build
    ;;
  *)
    trap - EXIT
    echo "usage: npm-checks.sh [all|fast|lint|test|build]" >&2
    exit 2
    ;;
esac
