#!/usr/bin/env python3
"""What the merge-time guard decides on real merge refs, and its workflow held to the ci.yml it answers for.

    py -3.14 -m unittest discover -s .github/main-red-guard
"""

from __future__ import annotations

import contextlib
import io
import json
import os
import re
import subprocess
import tempfile
import unittest
from pathlib import Path

import guard

WORKFLOWS = guard.ROOT / ".github" / "workflows"
CAUSE = {"issue": 7, "paths": ["src/Admin.Host/Mail/"], "os": "windows-latest", "run": "python check.py"}
HOOK = ".claude/hooks/guard.py"

# Every condition ci.yml puts on a job or a step, with what carries it, but for `main-red`, which tests nothing and only
# reports a push run. One that skips on a pull request what `main`'s push runs belongs in the guard's difference before
# it belongs here; README.md says why these do not, the harness legs' own aside.
CONDITIONS = [
    ("host", "python3 .github/pin-gate/pin_gate.py", "runner.os == 'Linux'"),
    ("host", "actions/upload-artifact", "always()"),
    ("smoke-shard", "actions/upload-artifact", "failure()"),
    ("smoke", "", "always()"),
    ("harness", "Decide whether this leg tests", "runner.os != 'Linux'"),
    ("harness", "Look for main's proof of this leg", "steps.reach.outputs.key != ''"),
    ("harness", "Skip a leg main has proved", "runner.os != 'Linux'"),
    ("harness", "choco install jq --no-progress -y", "runner.os == 'Windows'"),
    ("harness", "brew install jq", "runner.os == 'macOS'"),
    ("harness", "The payload's suite", "runner.os == 'Linux' || steps.leg.outputs.test != 'false'"),
    ("harness", "This repository's own suites", "matrix.os != 'windows-latest' || matrix.slice == 1"),
    ("harness", "Every issue-form choice is its owner's word and a label here", "runner.os == 'Linux'"),
    (
        "harness",
        "Record that main passed this leg",
        "github.event_name == 'push' && github.ref == 'refs/heads/main' && steps.reach.outputs.key != '' && "
        "steps.leg.outputs.test != 'false'"),
    ("harness", "Keep the record", "steps.record.outcome == 'success'"),
    ("harness-windows", "", "always()"),
    ("workflow-lint", "", "${{ !cancelled() && needs.workflow-lint-reach.outputs.lint != 'false' }}"),
]


class MergeRef(unittest.TestCase):
    def setUp(self) -> None:
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        config = self.root / "gitconfig"
        config.write_bytes(b"")
        self.env = os.environ | {
            "GIT_CONFIG_GLOBAL": str(config),
            "GIT_CONFIG_NOSYSTEM": "1",
            "GIT_AUTHOR_NAME": "t",
            "GIT_AUTHOR_EMAIL": "t@t",
            "GIT_COMMITTER_NAME": "t",
            "GIT_COMMITTER_EMAIL": "t@t"}
        self.git("init", "-q", "-b", "main")
        self.write("README.md", "base\n")
        self.write("src/Admin.Host/Mail/Sink.cs", "base\n")
        # What harness-legs.py reads its reach from; without them every leg tests.
        self.write(".harness/manifest.json", json.dumps({"files": {}}))
        self.write(".harness/config.json", json.dumps({"local": []}))
        self.causes([CAUSE])
        self.commit("base")

    def git(self, *args: str) -> str:
        return subprocess.run(
            ["git", *args],
            cwd=self.root,
            check=True,
            capture_output=True,
            encoding="utf-8",
            env=self.env).stdout.strip()

    def write(self, rel: str, text: str) -> None:
        path = self.root / rel
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8", newline="\n")

    def causes(self, causes: object) -> None:
        self.write(guard.CAUSES, json.dumps({"causes": causes}))

    def commit(self, subject: str) -> str:
        self.git("add", "-A")
        self.git("commit", "-q", "-m", subject)
        return self.git("rev-parse", "HEAD")

    def merge(self, *changes, main_moves: bool = True) -> list[str]:
        """HEAD becomes the merge ref of a branch committing each change in turn; returns each commit."""
        self.git("switch", "-q", "-c", "work")
        heads = []
        for change in changes:
            change()
            heads.append(self.commit("work"))
        self.git("switch", "-q", "main")
        if main_moves:
            self.write("base-moved.md", "other\n")
            self.commit("base moved")
        self.git("merge", "-q", "--no-ff", "-m", "merge", "work")
        return heads

    def docs(self) -> None:
        self.write("README.md", "docs\n")

    def mail(self) -> None:
        self.write("src/Admin.Host/Mail/Sink.cs", "changed\n")

    def test_a_pull_request_whose_own_run_skipped_the_legs_runs_them(self) -> None:
        self.merge(self.docs)
        self.assertEqual({"legs": True, "causes": []}, guard.decide(self.root))

    def test_a_pull_request_whose_own_run_tested_every_leg_runs_nothing(self) -> None:
        self.merge(lambda: self.write(HOOK, "new\n"))
        self.assertEqual({"legs": False, "causes": []}, guard.decide(self.root))

    def test_a_pull_request_that_edits_the_rule_its_run_skipped_by_runs_the_legs(self) -> None:
        # `main`'s copy reads it as tested, and the edited one may have skipped every leg.
        self.merge(lambda: self.write(".claude/scripts/harness-legs.py", "skip\n"))
        self.assertTrue(guard.decide(self.root)["legs"])

    def test_a_reach_main_widened_after_the_fork_runs_the_legs(self) -> None:
        # Today's reach names the touched path, and the one the pull request's own run read did not.
        self.git("switch", "-q", "-c", "work")
        self.mail()
        self.commit("work")
        self.git("switch", "-q", "main")
        self.write(".harness/config.json", json.dumps({"local": ["src/Admin.Host/Mail/Sink.cs"]}))
        self.commit("reach widened")
        self.git("merge", "-q", "--no-ff", "-m", "merge", "work")
        self.assertTrue(guard.legs.should_test("pull_request", self.root))
        self.assertTrue(guard.decide(self.root)["legs"])

    def test_a_rule_or_cause_main_changed_after_the_merge_was_built_asks_for_a_rebase(self) -> None:
        self.merge(self.mail)
        for n, (path, stale) in enumerate((
            ("other.md", False),
            (".claude/scripts/harness-legs.py", True),
            (guard.legs.MANIFEST, True),
            (guard.legs.CONFIG, True),
            (guard.CAUSES, True))):
            with self.subTest(path=path):
                self.git("switch", "-q", "-c", f"newer{n}", "main^1")
                self.write(path, "later\n")
                newest = self.commit("main moved on")
                self.git("switch", "-q", "main")
                if stale:
                    with self.assertRaisesRegex(guard.GuardError, "rebase the branch onto main"):
                        guard.decide(self.root, newest=newest)
                else:
                    self.assertTrue(guard.decide(self.root, newest=newest)["legs"])

    def test_the_rule_is_all_harness_legs_can_load_and_the_workflow(self) -> None:
        scripts = guard.ROOT / ".claude" / "scripts"
        loaded, queue = set(), ["harness-legs"]
        while queue:
            name = queue.pop()
            if name in loaded or not (scripts / f"{name}.py").is_file():
                continue
            loaded.add(name)
            text = (scripts / f"{name}.py").read_text(encoding="utf-8")
            queue += re.findall(r"^\s*(?:from|import) (\w+)", text, re.MULTILINE)
        self.assertLessEqual({"harness-legs", "sync_pr", "dispatch_board"}, loaded)
        for path in [
            *(f".claude/scripts/{name}.py" for name in loaded),
            ".claude/scripts/json.py",
            ".claude/scripts/json/__init__.py",
            ".claude/Scripts/json.py",
            ".github/workflows/ci.yml"
        ]:
            with self.subTest(path=path):
                self.assertTrue(guard.edits_the_rule(path))
        for path in (".claude/scripts/test_sync_pr.py", ".claude/hooks/guard.py", ".claude/scripts/gh-pr-body.sh"):
            with self.subTest(path=path):
                self.assertFalse(guard.edits_the_rule(path))

    def test_a_cause_runs_only_where_the_pull_request_touches_its_paths(self) -> None:
        self.merge(self.mail)
        self.assertEqual([CAUSE], guard.decide(self.root)["causes"])

    def test_since_runs_only_what_changed_after_it(self) -> None:
        first, second = self.merge(self.mail, self.docs, main_moves=False)
        self.assertEqual({"legs": True, "causes": []}, guard.decide(self.root, first))
        self.assertEqual({"legs": False, "causes": []}, guard.decide(self.root, second))

    def test_a_cause_added_after_since_runs_on_the_whole_pull_request(self) -> None:
        later = {**CAUSE, "issue": 8, "paths": ["src/Admin.Host/"]}
        first, _ = self.merge(self.mail, lambda: self.causes([CAUSE, later]), main_moves=False)
        self.assertEqual([CAUSE, later], guard.decide(self.root, first)["causes"])

    def test_a_since_that_cannot_narrow_runs_the_whole_pull_request(self) -> None:
        # `main` moved after the guarded head, or a rebase left that head out of this clone.
        (head,) = self.merge(self.mail)
        for since in (head, "1" * 40):
            with self.subTest(since=since):
                self.assertEqual({"legs": True, "causes": [CAUSE]}, guard.decide(self.root, since))

    def test_a_head_that_is_not_a_merge_is_refused(self) -> None:
        with self.assertRaisesRegex(guard.GuardError, "not a merge commit"):
            guard.decide(self.root)

    def test_an_entry_the_matrix_could_not_run_is_refused(self) -> None:
        for bad in (
            {**CAUSE, "os": "self-hosted"},
            {**CAUSE, "paths": []},
            {**CAUSE, "paths": [""]},
            {**CAUSE, "issue": "7"},
            {**CAUSE, "run": " "},
            {**CAUSE, "extra": 1},
            {k: v for k, v in CAUSE.items() if k != "run"}
        ):
            with self.subTest(bad=bad):
                self.causes([bad])
                with self.assertRaises(guard.GuardError):
                    guard.load_causes(self.root)

    def test_the_command_prints_one_line_per_output_and_fails_on_a_commit_it_cannot_use(self) -> None:
        self.merge(self.mail)
        merge = self.git("rev-parse", "HEAD")
        # As the workflow calls it: `main` is checked out, and no ref of the clone holds the merge.
        self.git("reset", "-q", "--hard", "HEAD^1")
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertEqual(0, guard.main(["--merge", merge, "--since", ""], self.root))
        first, second = out.getvalue().splitlines()
        self.assertEqual("legs=true", first)
        self.assertEqual([CAUSE], json.loads(second.removeprefix("causes=")))
        for bad in ("HEAD", "1" * 40):
            with self.subTest(bad=bad), contextlib.redirect_stderr(io.StringIO()) as err:
                self.assertEqual(1, guard.main(["--merge", bad], self.root))
                self.assertIn("::error::", err.getvalue())
        # `main` moves on after the merge was built, which only the command's own reading of HEAD can see.
        self.causes([])
        self.commit("main moved on")
        with contextlib.redirect_stderr(io.StringIO()) as err:
            self.assertEqual(1, guard.main(["--merge", merge], self.root))
        self.assertIn("rebase the branch onto main", err.getvalue())

    def test_the_layout_holds_the_data_files_alone(self) -> None:
        self.merge(lambda: self.write(HOOK, "new\n"))
        with tempfile.TemporaryDirectory() as scratch:
            into = Path(scratch) / "merge"
            guard.lay_out(self.root, self.git("rev-parse", "HEAD"), into)
            held = {p.relative_to(into).as_posix() for p in into.rglob("*")
                    if p.is_file() and ".git" not in p.relative_to(into).parts}
            self.assertEqual({guard.CAUSES, guard.legs.MANIFEST, guard.legs.CONFIG}, held)
            self.assertEqual(guard.decide(self.root), guard.decide(into))


def code(workflow: str) -> str:
    """A workflow less its comment lines, so a commented-out key no longer counts."""
    text = (WORKFLOWS / workflow).read_text(encoding="utf-8")
    return "\n".join(line for line in text.splitlines() if not line.lstrip().startswith("#")) + "\n"


def jobs(workflow: str) -> dict[str, str]:
    body = code(workflow).split("\njobs:\n", 1)[1]
    parts = re.split(r"^  ([A-Za-z0-9_-]+):\n", body, flags=re.MULTILINE)
    return dict(zip(parts[1::2], parts[2::2]))


def steps(job: str) -> list[str]:
    return [part.rstrip() for part in re.split(r"^      - ", job, flags=re.MULTILINE)[1:]]


def conditions(of: dict[str, str]) -> list[tuple[str, str, str]]:
    """Each `if:` as (job, step, condition), the step by its name or else its action or command, empty for a job's."""
    found = []
    for name, job in of.items():
        found += [(name, "", text) for text in re.findall(r"^    if: (.+)$", job, re.MULTILINE)]
        for step in steps(job):
            keys = dict(re.findall(r"^(?:        )?(if|name|uses|run): (.+)$", step, re.MULTILINE))
            if "if" in keys:
                label = keys.get("name") or keys.get("uses", "").split("@")[0] or keys["run"]
                found.append((name, label, keys["if"]))
    return found


class TheDifference(unittest.TestCase):
    """The guard's one leg job is all ci.yml lets a pull request skip, and runs it as ci.yml does."""

    def test_no_other_condition_in_ci_skips_what_main_runs(self) -> None:
        ci = jobs("ci.yml")
        del ci["main-red"]
        self.assertEqual(CONDITIONS, conditions(ci))
        self.assertEqual(["harness"], [name for name, job in ci.items() if "harness-legs.py" in job])

    def test_the_condition_reading_sees_one_added(self) -> None:
        ci = jobs("ci.yml")
        ci["drift"] = "    if: github.event_name == 'push'\n" + ci["drift"]
        # A condition already listed for one step is another skip on a second.
        listed = "runner.os == 'Linux' || steps.leg.outputs.test != 'false'"
        ci["harness"] += f"\n      - name: More\n        if: {listed}\n        run: true\n"
        self.assertEqual(
            {("drift", "", "github.event_name == 'push'"), ("harness", "More", listed)},
            set(conditions(ci)) - set(conditions(jobs("ci.yml"))))

    def test_the_legs_are_ci_s_but_linux_s(self) -> None:
        def legs(job: str) -> str:
            return job.split("        include:\n", 1)[1].split("    runs-on:", 1)[0]
        self.assertEqual(
            legs(jobs("ci.yml")["harness"]).replace("          - os: ubuntu-latest\n", ""),
            legs(jobs("main-red-guard.yml")["legs"]))

    def test_the_legs_run_the_suite_as_ci_does(self) -> None:
        # A proved leg runs nothing here, where ci.yml's still runs this repository's own suites, which need jq.
        theirs, ours = steps(jobs("ci.yml")["harness"]), steps(jobs("main-red-guard.yml")["legs"])
        proved = "steps.leg.outputs.test != 'false'"
        for text, ci_if, our_if in (
            ("actions/setup-python@", "", ""),
            ("harness-legs.py", "", ""),
            ("actions/cache/restore@", "", ""),
            ("Skip a leg main has proved", "", ""),
            ("choco install jq", "runner.os == 'Windows'", f"runner.os == 'Windows' && {proved}"),
            ("brew install jq", "runner.os == 'macOS'", f"runner.os == 'macOS' && {proved}"),
            ("shard-harness-suite.py", f"runner.os == 'Linux' || {proved}", proved)
        ):
            with self.subTest(step=text):
                [ci_step] = [s for s in theirs if text in s]
                [our_step] = [s for s in ours if text in s]
                self.assertEqual(
                    ci_step.replace(f"if: {ci_if}\n", f"if: {our_if}\n") if ci_if else ci_step,
                    our_step)

    def test_a_leg_is_recorded_last_and_by_ci_alone(self) -> None:
        theirs, ours = steps(jobs("ci.yml")["harness"]), steps(jobs("main-red-guard.yml")["legs"])
        self.assertEqual(
            ["Record that main passed this leg", "Keep the record"],
            [re.match(r"name: (.+)", s).group(1) for s in theirs[-2:]])
        self.assertIn("actions/cache/save@", theirs[-1])
        self.assertEqual([], [s for s in ours if "Record that" in s or "actions/cache/save@" in s])


class TheWorkflow(unittest.TestCase):
    def setUp(self) -> None:
        self.text = code("main-red-guard.yml")
        self.jobs = jobs("main-red-guard.yml")

    def test_the_committed_causes_load(self) -> None:
        guard.load_causes(guard.ROOT)

    def test_the_run_is_found_by_the_nonce_its_name_ends_in(self) -> None:
        self.assertRegex(self.text, r"(?m)^run-name: .* \(\$\{\{ inputs\.nonce \}\}\)$")
        inputs = re.findall(r"^      (\w+):$", self.text.split("\nrun-name:", 1)[0], re.MULTILINE)
        self.assertEqual(["pr", "head", "since", "nonce"], inputs)

    def test_each_job_that_runs_the_pull_request_s_code_checks_out_the_merge_decide_held(self) -> None:
        # By its commit: the ref moves on a push, to a merge nobody held to the reviewed head.
        self.assertIn("      merge: ${{ steps.merge.outputs.sha }}\n", self.jobs["decide"])
        for name in ("legs", "cause"):
            with self.subTest(job=name):
                [checkout] = [s for s in steps(self.jobs[name]) if "actions/checkout@" in s]
                self.assertIn("ref: ${{ needs.decide.outputs.merge }}", checkout)

    def test_main_s_copy_decides_and_the_merge_is_never_checked_out(self) -> None:
        [ours] = [s for s in steps(self.jobs["decide"]) if "actions/checkout@" in s]
        self.assertNotIn("ref:", ours)
        self.assertIsNone(re.search(r"git (checkout|switch|merge|pull|worktree|reset) ", self.jobs["decide"]))
        ran = re.findall(r"python (\S+)", self.jobs["decide"])
        self.assertEqual([".github/main-red-guard/guard.py"], ran)
        self.assertIn('guard.py --merge "$MERGE" --since', self.jobs["decide"])

    def test_no_job_holds_a_write_grant_or_a_secret(self) -> None:
        # The pull request's code runs here beside `main`'s token.
        self.assertIsNone(re.search(r"^ +[a-z-]+: write$", self.text, re.MULTILINE))
        self.assertNotIn("secrets.", self.text)

    def test_the_head_is_held_before_anything_reads_it(self) -> None:
        order = [self.jobs["decide"].index(text) for text in
                 ("The inputs are", ".head.repo.full_name", "git fetch", '"$merge^2"', "guard.py")]
        self.assertEqual(sorted(order), order)

    def test_the_verdict_hears_every_other_job(self) -> None:
        needs = re.search(r"^    needs: \[(.+)\]$", self.jobs["verdict"], re.MULTILINE)
        self.assertEqual(sorted(set(self.jobs) - {"verdict"}), sorted(n.strip() for n in needs.group(1).split(",")))
        self.assertIn("    if: always()\n", self.jobs["verdict"])

    def test_no_expression_is_spliced_into_a_script(self) -> None:
        scripts = [s.split("run: ", 1)[1] for job in self.jobs.values() for s in steps(job) if "run: " in s]
        self.assertGreater(len(scripts), 5)
        self.assertEqual([], [script for script in scripts if "${{" in script])


if __name__ == "__main__":
    unittest.main()
