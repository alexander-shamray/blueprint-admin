#!/usr/bin/env python3
"""The red-main filers of ci.yml and main-red.yml, run against a stubbed `gh`, and `close.sh`, which they close with.

    py -3.14 -m unittest discover -s .github/main-red
"""

from __future__ import annotations

import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import textwrap
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
WORKFLOWS = ROOT / ".github" / "workflows"
FILERS = {"ci.yml": "main-red", "main-red.yml": "alert"}
TIP, RED, OTHER = "a" * 40, "b" * 40, "c" * 40
URL = "https://github.com/o/r/issues/77"

# Each call is written down; a read answers from a fixture, through the caller's own `--jq` where it passes one. A
# Windows jq ends its lines in CRLF, which a runner's does not.
STUB = r"""
jq() { command jq "$@" | tr -d '\r'; }
gh() {
  printf '%s\n' "$*" >> "$STUB/calls"
  local file filter='' prev=''
  for a; do [ "$prev" != --jq ] || filter=$a; prev=$a; done
  case "$1 $2" in
    "api repos/o/r/commits/main") echo "$TIP"; return ;;
    "api repos/o/r/compare/"*) file=compare ;;
    "api repos/o/r/commits/"*) file=commit ;;
    "api repos/o/r/actions/runs/9/attempts/1/jobs?per_page=100") file=jobs ;;
    "api repos/o/r/check-runs/"*"/annotations?per_page=100") file=${2#*check-runs/}; file=notes-${file%%/*} ;;
    "issue list") file=issues ;;
    "issue view") file=issue ;;
    "issue create") echo "$NEW"; return ;;
    "issue close" | "issue comment") return ;;
    "run rerun") return 1 ;;
    "run view") file=jobs ;;
    *) echo "unexpected gh $*" >&2; return 9 ;;
  esac
  [ -f "$STUB/$file.json" ] || return 1
  if [ -n "$filter" ]; then jq -r "$filter" "$STUB/$file.json"; else cat "$STUB/$file.json"; fi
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
        raise RuntimeError("bash and jq are required: the steps under test are bash")


def job(workflow: str) -> str:
    """The filing job of one workflow, less its comment lines."""
    text = (WORKFLOWS / workflow).read_text(encoding="utf-8")
    found = re.search(rf"^  {FILERS[workflow]}:\n(.*?)(?=^  [a-z-]+:\n|\Z)", text, re.MULTILINE | re.DOTALL)
    assert found, f"{workflow} has no {FILERS[workflow]} job"
    return "\n".join(line for line in found.group(1).splitlines() if not line.startswith("      #"))


def steps(workflow: str) -> list[str]:
    return re.split(r"^      - ", job(workflow), flags=re.MULTILINE)[1:]


def step(workflow: str, text: str) -> str:
    [found] = [s for s in steps(workflow) if text in s]
    return found


class Stubbed(unittest.TestCase):
    def setUp(self) -> None:
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.dir = Path(tmp.name)
        (self.dir / "stub.sh").write_bytes(STUB.encode())

    def fixture(self, name: str, value: object) -> None:
        (self.dir / f"{name}.json").write_text(json.dumps(value), encoding="utf-8")

    def bash(self, *args: str, **env: str) -> subprocess.CompletedProcess:
        base = {
            "BASH_ENV": (self.dir / "stub.sh").as_posix(),
            "STUB": self.dir.as_posix(),
            "TIP": TIP,
            "NEW": URL,
            "GH_REPO": "o/r",
            "OWNER": "o",
            "HEAD_SHA": TIP,
            "RUN_URL": "https://run/9"}
        return subprocess.run(
            [BASH, "-e", *args],
            env=os.environ | base | env,
            capture_output=True,
            encoding="utf-8",
            check=False)

    def calls(self) -> str:
        path = self.dir / "calls"
        return path.read_text(encoding="utf-8") if path.exists() else ""


class Reported(Stubbed):
    def report(self, workflow: str, red: bool, issues: list[dict], conclusion: str = "") -> dict[str, str]:
        """The outputs the filer's first step sets for a red or green run on main's tip, or one that ended otherwise."""
        self.fixture("issues", issues)
        if not conclusion:
            self.fixture("jobs", {"jobs": [{"name": "web", "conclusion": "failure", "steps": []}]})
        script = self.dir / "step.sh"
        script.write_bytes(textwrap.dedent(step(workflow, "id: report").split("        run: |\n", 1)[1]).encode())
        output = self.dir / "output"
        output.write_bytes(b"")
        result = "failure" if red else "success"
        done = self.bash(
            script.as_posix(),
            GITHUB_OUTPUT=output.as_posix(),
            TITLE="main is red",
            GITHUB_SHA=TIP,
            GITHUB_RUN_ATTEMPT="2",
            RUN_ID="9",
            CONCLUSION=conclusion or result,
            NEEDS=json.dumps({"web": {"result": result}, "host": {"result": "success"}}))
        self.assertEqual(0, done.returncode, done.stdout + done.stderr)
        return dict(line.split("=", 1) for line in output.read_text(encoding="utf-8").splitlines())

    @staticmethod
    def issue(number: int, login: str = "o") -> dict:
        return {"number": number, "title": "main is red", "author": {"login": login, "is_bot": False}}


class TheFilers(Reported):
    def test_a_red_main_with_no_issue_open_is_filed_and_handed_to_the_recorder(self) -> None:
        for workflow in FILERS:
            with self.subTest(workflow=workflow):
                self.assertEqual({"filed": "77"}, self.report(workflow, True, []))
                self.assertIn("- `web` (failure)", self.calls())

    def test_a_red_main_already_open_is_commented_on_and_not_recorded(self) -> None:
        for workflow in FILERS:
            with self.subTest(workflow=workflow):
                self.assertEqual({}, self.report(workflow, True, [self.issue(5)]))
                self.assertIn("issue comment 5 ", self.calls())
                self.assertNotIn("issue create", self.calls())

    def test_a_green_main_hands_every_open_one_to_the_closer_and_closes_none_itself(self) -> None:
        for workflow in FILERS:
            with self.subTest(workflow=workflow):
                self.assertEqual(
                    {"green": "5 6"},
                    self.report(workflow, False, [self.issue(6, "stranger"), self.issue(5)]))
                self.assertEqual({"green": ""}, self.report(workflow, False, []))
                self.assertNotIn("issue close", self.calls())


class ACancelledFirstRun(Reported):
    """main-red.yml's reading of a `cancelled` run, by the failure annotations of each job that did not pass."""

    # The platform's own words, each read from a run.
    LIMIT = "The job has exceeded the maximum execution time of 20m0s"
    REPLACED = "Canceling since a higher priority waiting request for ci-refs/heads/main exists"
    BESIDE_BOTH = "The operation was canceled."

    def cancelled(self, jobs: dict[int, str] | None, notes: dict[int, list[str]]) -> dict[str, str]:
        for old in self.dir.glob("*.json"):
            old.unlink()
        (self.dir / "calls").unlink(missing_ok=True)
        if jobs is not None:
            self.fixture(
                "jobs",
                {"jobs": [{"id": n, "name": f"job-{n}", "conclusion": how, "steps": []}
                          for n, how in jobs.items()]})
        for number, messages in notes.items():
            self.fixture(f"notes-{number}", [{"annotation_level": "failure", "message": m} for m in messages])
        return self.report("main-red.yml", True, [], "cancelled")

    def test_a_run_its_time_limit_cut_is_rerun_and_filed_with_the_reason(self) -> None:
        for messages in ([self.LIMIT, self.BESIDE_BOTH], [self.REPLACED, self.LIMIT]):
            with self.subTest(messages=messages):
                self.assertEqual({"filed": "77"}, self.cancelled({1: "success", 2: "cancelled"}, {2: messages}))
                self.assertIn("run rerun 9 --failed", self.calls())
                self.assertIn("A job hit its time limit.\n\n- `job-2` (cancelled)", self.calls())
                self.assertNotIn("check-runs/1/", self.calls())

    def test_a_run_a_newer_one_replaced_is_neither_rerun_nor_filed(self) -> None:
        jobs = {1: "success", 2: "cancelled"}
        self.assertEqual({}, self.cancelled(jobs, {2: [self.REPLACED, self.BESIDE_BOTH]}))
        self.assertNotIn("run rerun", self.calls())
        self.assertNotIn("issue c", self.calls())

    def test_a_cancel_nothing_explains_is_red_rather_than_silent(self) -> None:
        for jobs in ({2: "cancelled"}, {}):
            with self.subTest(jobs=jobs):
                self.assertEqual({"filed": "77"}, self.cancelled(jobs, {2: [self.BESIDE_BOTH]}))
                self.assertIn("Nothing says a newer run replaced it.", self.calls())

    def test_a_run_that_could_not_be_read_is_red_rather_than_silent(self) -> None:
        unread = [(None, {}), ({2: "cancelled", 3: "cancelled"}, {3: [self.REPLACED]})]
        for jobs, notes in unread:
            with self.subTest(jobs=jobs):
                self.assertEqual({"filed": "77"}, self.cancelled(jobs, notes))
                self.assertIn("Why it was cancelled could not be read.", self.calls())


class TheWiring(unittest.TestCase):
    def test_the_job_that_reads_why_a_run_was_cancelled_may_read_annotations(self) -> None:
        self.assertIn("      checks: read\n", job("main-red.yml"))

    def test_the_recorder_runs_on_a_filing_alone_with_all_it_reads(self) -> None:
        for workflow in FILERS:
            with self.subTest(workflow=workflow):
                block = step(workflow, "record.sh")
                self.assertIn("        if: steps.report.outputs.filed != ''\n", block)
                self.assertIn('        run: bash .github/main-red/record.sh "$ISSUE"', block)
                names = set(re.findall(r"^          ([A-Z_]+):", block, re.MULTILINE))
                self.assertLessEqual(
                    {
                        "GH_TOKEN",
                        "GH_REPO",
                        "RUN_ID",
                        "RUN_URL",
                        "HEAD_SHA",
                        "WORKFLOW",
                        "EVENT",
                        "ISSUE",
                        "CODE_JOBS",
                        "CODE_TESTS"},
                    names)

    def test_the_closer_runs_on_a_green_run_alone(self) -> None:
        for workflow in FILERS:
            with self.subTest(workflow=workflow):
                block = step(workflow, "close.sh")
                self.assertIn("        if: steps.report.outputs.green != ''\n", block)
                self.assertNotIn("gh issue close", job(workflow))

    def test_the_scripts_are_checked_out_before_either_runs(self) -> None:
        for workflow in FILERS:
            with self.subTest(workflow=workflow):
                order = [next(n for n, s in enumerate(steps(workflow)) if text in s)
                         for text in ("id: report", "actions/checkout@", "record.sh", "close.sh")]
                self.assertEqual(sorted(order), order)
                self.assertIn("sparse-checkout: .github/main-red\n", step(workflow, "actions/checkout@"))

    def test_the_job_grants_what_the_recorder_reads(self) -> None:
        for workflow in FILERS:
            with self.subTest(workflow=workflow):
                grants = dict(re.findall(r"^      ([a-z-]+): (read|write)$", job(workflow), re.MULTILINE))
                self.assertIn(grants.get("actions"), ("read", "write"))
                self.assertEqual(
                    ("read", "write", "read"),
                    (grants.get("contents"), grants.get("issues"), grants.get("pull-requests")))


class TheCodeAreas(unittest.TestCase):
    """CODE_JOBS and CODE_TESTS, matched by bash as record.sh matches them."""

    def patterns(self, workflow: str) -> tuple[str, str]:
        block = step(workflow, "record.sh")
        jobs = re.search(r"CODE_JOBS: '(.+)'", block)
        tests = re.search(r"CODE_TESTS: >-\n +(\S+)\n", block)
        return jobs.group(1), tests.group(1)

    def matching(self, pattern: str, names: list[str]) -> list[str]:
        script = 'p=$1; shift; for n; do if [[ $n == $p ]]; then printf "%s\\n" "$n"; fi; done'
        done = subprocess.run(
            [BASH, "-c", script, "_", pattern, *names],
            capture_output=True,
            encoding="utf-8",
            check=True)
        return done.stdout.splitlines()

    def test_both_filers_name_the_same_ones(self) -> None:
        self.assertEqual(self.patterns("ci.yml"), self.patterns("main-red.yml"))

    def test_the_product_s_jobs_are_code_and_the_harness_s_are_not(self) -> None:
        code = ["host (windows-latest)", "drift", "web", "smoke-shard (2)", "smoke", "commits"]
        other = ["harness (macos-latest)", "harness (windows-latest, slice 1 of 3)", "gate-suites", "workflow-lint"]
        self.assertEqual(code, self.matching(self.patterns("ci.yml")[0], code + other))

    def test_every_suite_this_repository_owns_is_code_and_every_managed_one_is_not(self) -> None:
        managed = set(json.loads((ROOT / ".harness" / "manifest.json").read_text(encoding="utf-8"))["files"])
        found = [p for p in (ROOT / ".github").glob("*/test_*.py")] + [*(ROOT / "tools/token-usage").glob("test_*.py")]
        own = sorted(f"{p.stem}.C.test" for p in found if p.relative_to(ROOT).as_posix() not in managed)
        theirs = sorted(f"{p.stem}.C.test" for p in found if p.relative_to(ROOT).as_posix() in managed)
        self.assertTrue(own and theirs)
        own.append("Admin.Host.Tests.Drift.LiteralDriftTests.A_test")
        self.assertEqual(own, self.matching(self.patterns("ci.yml")[1], own + theirs + ["test_main_red_guard.C.test"]))


class TheCloser(Stubbed):
    BODY = f"`ci` is red on `main` at {RED} on attempt 2: https://run/8\n\n- `web` (failure)\n- `smoke` (failure)\n"

    def close(self, body: str = BODY, comments: tuple = (), messages: tuple | None = (), head: str = TIP) -> str:
        """The closing comment's last line, its `Cause:`."""
        self.fixture(
            "issue",
            {"body": body, "comments": [{"author": {"login": who}, "body": text} for who, text in comments]})
        if messages is not None:
            self.fixture("compare", {"commits": [{"commit": {"message": m}} for m in messages]})
        done = self.bash((HERE / "close.sh").as_posix(), "5", HEAD_SHA=head)
        self.assertEqual(0, done.returncode, done.stdout + done.stderr)
        self.assertIn(f"issue close 5 --comment `ci` is green on `main` again at {head}: https://run/9\n", self.calls())
        return self.calls().rstrip("\n").splitlines()[-1]

    def test_the_owner_s_stated_cause_is_repeated(self) -> None:
        self.assertEqual(
            "Cause: Mailpit moved, at 112c802f",
            self.close(comments=(("o", "Seen.\r\nCause: Mailpit moved, at 112c802f\r\nMore."),)))

    def test_another_account_s_cause_is_not(self) -> None:
        self.assertNotIn("nonsense", self.close(comments=(("stranger", "Cause: nonsense"),)))

    def revert(self, sha: str, number: int) -> str:
        return f'Revert "feat: x"\n\nThis reverts commit {sha}.\n\nReverts: #{number}\nPR: #9'

    def test_a_revert_of_the_red_head_or_its_pull_request_is_named(self) -> None:
        self.fixture("commit", {"commit": {"message": "feat: x\n\nPR: #4"}})
        for message in (self.revert(RED, 4), self.revert(OTHER, 4), f"Revert\n\nThis reverts commit {RED}."):
            with self.subTest(message=message):
                self.assertEqual(
                    f"Cause: `smoke`, `web` failed, at {RED}, which was reverted before `main` went green",
                    self.close(messages=("fix: other", message)))

    def test_a_revert_of_anything_else_is_no_cause(self) -> None:
        for red_head in ("feat: x\n\nPR: #4", "chore(deps): no trailer"):
            with self.subTest(red_head=red_head):
                self.fixture("commit", {"commit": {"message": red_head}})
                line = self.close(messages=(self.revert(OTHER, 40), "docs: Reverts: #4 is quoted"))
                self.assertTrue(line.startswith("Cause: not stated"), line)

    def test_the_red_commit_itself_green_is_a_flake(self) -> None:
        line = self.close(head=RED)
        self.assertTrue(line.startswith(f"Cause: a flake in `smoke`, `web`, at {RED}"), line)

    def test_nothing_stated_names_the_jobs_and_the_red_head_and_says_so(self) -> None:
        for messages in (None, ("fix: forward",)):
            with self.subTest(messages=messages):
                line = self.close(messages=messages)
                self.assertTrue(line.startswith("Cause: not stated"), line)
                self.assertIn(f"`smoke`, `web` failed, at {RED}", line)

    def test_a_body_naming_no_commit_still_closes(self) -> None:
        self.assertTrue(self.close(body="it broke").startswith("Cause: not stated"))

    def test_an_argument_that_is_no_issue_number_closes_nothing(self) -> None:
        self.assertEqual(2, self.bash((HERE / "close.sh").as_posix(), "5", "x").returncode)
        self.assertEqual("", self.calls())


if __name__ == "__main__":
    unittest.main()
