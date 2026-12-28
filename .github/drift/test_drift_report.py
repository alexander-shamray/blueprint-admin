#!/usr/bin/env python3
"""What `report.sh` files, edits and closes for a pin and a verdict, run against a `gh` that keeps its issues.

    py -3.14 -m unittest discover -s .github/drift
"""

from __future__ import annotations

import datetime
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
WORKFLOW = HERE.parent / "workflows" / "drift-pin.yml"
PIN, TIP = "a" * 40, "b" * 40
STANDING, WORK = "Drift pin tracker", "drift pin is behind blueprint-backend's main"
NOW = datetime.datetime(2026, 12, 22, 12, tzinfo=datetime.timezone.utc)

# The issues are a JSON file that each write changes, so a run reads what the run before it left. A Windows jq ends its
# lines in CRLF, which a runner's does not.
STUB = r"""
jq() { command jq "$@" | tr -d '\r'; }
change() { jq "$@" "$STUB/issues.json" > "$STUB/next.json" && mv "$STUB/next.json" "$STUB/issues.json"; }
gh() {
  printf '%s\n' "$1 $2 $3" >> "$STUB/calls"
  local verb="$1 $2" target=$3 filter=. title='' body='' comment='' labels='' add='' remove='' prev=''
  for a; do
    case "$prev" in
      --jq) filter=$a ;; --title) title=$a ;; --body) body=$a ;; --comment) comment=$a ;;
      --label) labels+="$a," ;; --add-label) add=$a ;; --remove-label) remove=$a ;;
    esac
    prev=$a
  done
  case "$verb" in
    "api repos/alexander-shamray/blueprint-backend/compare/$PIN...$TIP?per_page=1&page=1")
      jq -rn --arg at "$BEHIND" '{commits: [{commit: {committer: {date: $at}}} | select($at != "")]}' |
        jq -r "$filter" ;;
    "issue list")
      [ -z "${LIST_FAILS:-}" ] || return 1
      jq --arg l "${labels%,}" 'map(select(.open and (.labels | index($l))))' "$STUB/issues.json" ;;
    "issue view") jq -r --argjson n "$target" ".[] | select(.number == \$n) | $filter" "$STUB/issues.json" ;;
    "issue create")
      change --arg t "$title" --arg b "$body" --arg l "${labels%,}" \
        '. + [{number: (length + 1), title: $t, body: $b, labels: ($l | split(",")), open: true, comments: []}]'
      echo "https://github.com/o/r/issues/$(jq length "$STUB/issues.json")" ;;
    "issue edit")
      change --argjson n "$target" --arg b "$body" --arg add "$add" --arg rm "$remove" 'map(if .number == $n
        then .body = $b | .labels = (.labels - [$rm] + [$add | select(. != "")] | unique) else . end)' ;;
    "issue comment") change --argjson n "$target" --arg b "$body" \
      'map(if .number == $n then .comments += [{body: $b}] else . end)' ;;
    "issue close") change --argjson n "$target" --arg b "$comment" \
      'map(if .number == $n then .open = false | .comments += [{body: $b}] else . end)' ;;
    *) echo "unexpected gh $*" >&2; return 9 ;;
  esac
}
"""


def find_bash() -> str | None:
    # Git for Windows' bash first: a bare `bash` on a Windows PATH can be WSL's.
    if sys.platform == "win32" and shutil.which("git"):
        top = Path(shutil.which("git")).resolve().parent.parent
        for candidate in (top / "bin" / "bash.exe", top.parent / "bin" / "bash.exe"):
            if candidate.is_file():
                return str(candidate)
    return shutil.which("bash")


BASH = find_bash()


def setUpModule() -> None:
    if BASH is None or shutil.which("jq") is None:
        raise RuntimeError("bash and jq are required: the script under test is bash")


def ago(**span: int) -> str:
    return (NOW - datetime.timedelta(**span)).strftime("%Y-%m-%dT%H:%M:%SZ")


class TheReport(unittest.TestCase):
    def setUp(self) -> None:
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.dir = Path(tmp.name)
        (self.dir / "stub.sh").write_bytes(STUB.encode())
        (self.dir / "issues.json").write_bytes(b"[]")

    def attempt(
        self,
        drift: str,
        behind: str = "",
        tip: str = TIP,
        days: int = 0,
        **env: str
    ) -> subprocess.CompletedProcess:
        base = {
            "BASH_ENV": (self.dir / "stub.sh").as_posix(),
            "STUB": self.dir.as_posix(),
            "GH_REPO": "o/r",
            "PIN": PIN,
            "TIP": tip,
            "DRIFT": drift,
            "BEHIND": behind,
            "RUN_URL": "https://run/9",
            "NOW": str(int((NOW + datetime.timedelta(days=days)).timestamp()))}
        return subprocess.run(
            [BASH, (HERE / "report.sh").as_posix()],
            env=os.environ | base | env,
            capture_output=True,
            encoding="utf-8",
            check=False)

    def report(self, *args: str, **kwargs: object) -> None:
        done = self.attempt(*args, **kwargs)
        self.assertEqual(0, done.returncode, done.stdout + done.stderr)

    def issues(self, title: str, everything: bool = False) -> list[dict]:
        listed = json.loads((self.dir / "issues.json").read_text(encoding="utf-8"))
        return [i for i in listed if i["title"] == title and (everything or i["open"])]

    def standing(self) -> dict:
        [issue] = self.issues(STANDING, everything=True)
        self.assertTrue(issue["open"])
        return issue

    def test_a_green_move_inside_seven_days_is_a_line_on_the_standing_issue_alone(self) -> None:
        for behind in (ago(minutes=1), ago(days=7)):
            with self.subTest(behind=behind):
                self.report("success", behind)
                self.assertEqual([], self.issues(WORK, everything=True))
                body = self.standing()["body"]
                for text in (f"Pin: {PIN}", f"main: {TIP}", "they pass", f"Behind since: {behind}", "none owed"):
                    self.assertIn(text, body)

    def test_a_green_pin_behind_for_over_seven_days_opens_one_low_work_issue(self) -> None:
        behind = ago(days=7, seconds=1)
        self.report("success", behind)
        self.report("success", behind)
        [work] = self.issues(WORK, everything=True)
        self.assertEqual(["enhancement", "low", "code"], work["labels"])
        self.assertEqual([], work["comments"])
        self.assertIn(f"Work issue: #{work['number']}\n", self.standing()["body"])

    def test_a_red_move_opens_exactly_one_medium_work_issue_at_once(self) -> None:
        self.report("failure", ago(minutes=1))
        self.report("failure", ago(minutes=1))
        [work] = self.issues(WORK, everything=True)
        self.assertEqual(["enhancement", "medium", "code"], work["labels"])
        self.assertIn("**Severity:** medium", work["body"])
        self.assertIn("they fail", self.standing()["body"])

    def test_a_red_after_an_overdue_green_raises_the_open_issue(self) -> None:
        self.report("success", ago(days=8))
        self.report("failure", ago(days=8))
        [work] = self.issues(WORK, everything=True)
        self.assertIn("medium", work["labels"])
        self.assertNotIn("low", work["labels"])
        self.assertIn("**Severity:** medium", work["body"])
        self.assertIn(f"{TIP} are red", work["comments"][0]["body"])

    def test_a_verdict_that_returns_at_one_tip_moves_the_severity_back(self) -> None:
        for drift in ("failure", "success", "failure"):
            self.report(drift, ago(days=8))
        [work] = self.issues(WORK, everything=True)
        self.assertIn("medium", work["labels"])
        self.assertNotIn("low", work["labels"])
        self.assertEqual(2, len(work["comments"]))

    def test_a_pin_at_the_tip_closes_the_work_issue_and_never_the_standing_one(self) -> None:
        self.report("failure", ago(days=1))
        self.report("skipped", tip=PIN)
        self.assertEqual([], self.issues(WORK))
        self.assertIn("State: level since", self.standing()["body"])
        self.assertIn("Behind since: not behind", self.standing()["body"])

    def test_a_green_inside_seven_days_closes_the_work_a_red_opened(self) -> None:
        self.report("failure", ago(days=1))
        self.report("success", ago(days=1))
        self.assertEqual([], self.issues(WORK))
        self.assertIn("none owed", self.standing()["body"])

    def test_the_state_keeps_its_date_until_it_changes(self) -> None:
        self.report("success", ago(days=1))
        self.report("success", ago(days=1), days=2)
        self.assertIn("State: green since 2026-12-22T12:00:00Z\n", self.standing()["body"])
        self.report("failure", ago(days=1), days=3)
        self.assertIn("State: red since 2026-12-25T12:00:00Z\n", self.standing()["body"])

    def test_an_outcome_or_a_date_it_cannot_read_writes_nothing(self) -> None:
        for drift, behind in (("cancelled", ago(days=1)), ("", ago(days=1)), ("success", "")):
            with self.subTest(drift=drift, behind=behind):
                self.assertNotEqual(0, self.attempt(drift, behind).returncode)
                self.assertEqual([], self.issues(STANDING))

    def test_a_list_it_cannot_read_files_nothing(self) -> None:
        self.assertNotEqual(0, self.attempt("failure", ago(days=1), LIST_FAILS="1").returncode)
        self.assertNotIn("issue create", (self.dir / "calls").read_text(encoding="utf-8"))
        full = [{"number": n, "title": "x", "labels": ["tracking"], "open": True} for n in range(1000)]
        (self.dir / "issues.json").write_text(json.dumps(full), encoding="utf-8")
        self.assertNotEqual(0, self.attempt("failure", ago(days=1)).returncode)
        self.assertNotIn("issue create", (self.dir / "calls").read_text(encoding="utf-8"))


class TheWiring(unittest.TestCase):
    def test_the_report_job_hands_the_script_all_it_reads_and_runs_no_test(self) -> None:
        check, job = WORKFLOW.read_text(encoding="utf-8").split("\n  report:\n")
        self.assertNotIn("issues: write", check)
        self.assertIn("        run: bash .github/drift/report.sh\n", job + "\n")
        self.assertIn("sparse-checkout: .github/drift\n", job)
        self.assertLess(job.index("actions/checkout@"), job.index("report.sh"))
        self.assertNotIn("dotnet", job)
        names = set(re.findall(r"^          ([A-Z_]+):", job, re.MULTILINE))
        self.assertLessEqual({"GH_TOKEN", "GH_REPO", "PIN", "TIP", "DRIFT", "RUN_URL"}, names)

    def test_only_the_tests_may_fail_without_failing_the_run(self) -> None:
        check, _ = WORKFLOW.read_text(encoding="utf-8").split("\n  report:\n")
        steps = re.split(r"^      - ", check, flags=re.MULTILINE)
        [tests] = [step for step in steps if "continue-on-error" in step]
        self.assertIn("run: dotnet test tests/Admin.Host.Tests --no-build ", tests)
        [build] = [step for step in steps if "run: dotnet build tests/Admin.Host.Tests\n" in step]
        self.assertLess(steps.index(build), steps.index(tests))


if __name__ == "__main__":
    unittest.main()
