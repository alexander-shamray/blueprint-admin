#!/usr/bin/env python3
"""What the gate would catch, and the ci.yml wiring that makes `smoke` mean every shard passed.

    py -3.14 -m unittest discover -s .github/playwright-image-gate
"""
from __future__ import annotations

import contextlib
import io
import json
import re
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

import playwright_image_gate as gate

DIGEST = "sha256:" + "a" * 64
WORKFLOW = """name: ci
jobs:
  smoke-shard:
    runs-on: ubuntu-latest
    container:
      image: {image}
      options: --ipc=host
    steps:
      - run: npm run e2e

  smoke:
    needs: [smoke-shard]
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
    # Not a skip: a skip reports a pass for a step nothing has run.
    if BASH is None:
        raise RuntimeError("bash is needed to run smoke's deciding step")


class TheGate(unittest.TestCase):
    def setUp(self) -> None:
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.dir = Path(tmp.name)
        self.workflow = self.dir / "ci.yml"
        self.package = self.dir / "package.json"
        self.lock = self.dir / "package-lock.json"
        self.write(image=f"mcr.microsoft.com/playwright:v1.65.0-noble@{DIGEST}")

    def write(
        self,
        image: str = "",
        workflow: str | None = None,
        pinned: str = "1.65.0",
        locked: dict[str, str] | None = None
    ) -> None:
        if workflow is None:
            workflow = WORKFLOW.format(image=image)
        self.workflow.write_text(workflow, encoding="utf-8")
        self.package.write_text(json.dumps({"devDependencies": {"@playwright/test": pinned}}), encoding="utf-8")
        versions = {name: "1.65.0" for name in gate.LOCKED} | (locked or {})
        packages = {f"node_modules/{name}": {"version": version} for name, version in versions.items()}
        self.lock.write_text(json.dumps({"packages": packages}), encoding="utf-8")

    def problems(self) -> list[str]:
        return gate.check(self.workflow, self.package, self.lock)

    def test_an_image_of_the_locked_version_pinned_by_digest_passes(self) -> None:
        self.assertEqual([], self.problems())

    def test_an_image_of_another_version_than_the_manifest_pins_fails(self) -> None:
        # The Dependabot bump the issue names: the package moves and the tag does not.
        self.write(
            image=f"mcr.microsoft.com/playwright:v1.65.0-noble@{DIGEST}",
            pinned="1.66.0",
            locked={name: "1.66.0" for name in gate.LOCKED})
        problems = self.problems()
        self.assertEqual(4, len(problems), problems)
        self.assertIn("pins @playwright/test 1.66.0", problems[0])

    def test_a_lockfile_that_resolves_another_playwright_core_fails(self) -> None:
        self.write(image=f"mcr.microsoft.com/playwright:v1.65.0-noble@{DIGEST}", locked={"playwright-core": "1.64.0"})
        problems = self.problems()
        self.assertEqual(1, len(problems), problems)
        self.assertIn("playwright-core 1.64.0", problems[0])

    def test_a_package_the_lockfile_lacks_fails(self) -> None:
        self.write(image=f"mcr.microsoft.com/playwright:v1.65.0-noble@{DIGEST}")
        self.lock.write_text(json.dumps({"packages": {}}), encoding="utf-8")
        self.assertEqual(len(gate.LOCKED), len(self.problems()))

    def test_a_range_in_the_manifest_fails(self) -> None:
        self.write(image=f"mcr.microsoft.com/playwright:v1.65.0-noble@{DIGEST}", pinned="^1.65.0")
        self.assertIn("not one exact version", self.problems()[0])

    def test_an_image_not_pinned_by_a_whole_digest_fails(self) -> None:
        for image in (
            "mcr.microsoft.com/playwright:v1.65.0-noble",
            "mcr.microsoft.com/playwright:v1.65.0-noble@sha256:abc",
            "mcr.microsoft.com/playwright@" + DIGEST,
            f"example.com/playwright:v1.65.0-noble@{DIGEST}",
            "${{ matrix.image }}"
        ):
            with self.subTest(image=image):
                self.write(image=image)
                problems = self.problems()
                self.assertEqual(1, len(problems), problems)
                self.assertIn("pinned by a whole sha256 digest", problems[0])

    def test_a_workflow_without_the_job_fails(self) -> None:
        self.write(workflow="name: ci\njobs:\n  smoke:\n    runs-on: ubuntu-latest\n")
        self.assertIn("no smoke-shard job", self.problems()[0])

    def test_a_job_without_a_container_fails(self) -> None:
        self.write(workflow="name: ci\njobs:\n  smoke-shard:\n    runs-on: ubuntu-latest\n    steps: []\n")
        self.assertIn("0 `container:` keys", self.problems()[0])

    def test_a_one_line_container_fails(self) -> None:
        # GitHub accepts `container: <image>`; the gate reads the mapping form only, and says so.
        self.write(workflow=f"name: ci\njobs:\n  smoke-shard:\n    container: mcr.microsoft.com/playwright:v1.65.0-noble"
                            f"@{DIGEST}\n")
        self.assertIn("one-line value", self.problems()[0])

    def test_an_image_key_in_another_job_is_not_read(self) -> None:
        workflow = WORKFLOW.format(image="mcr.microsoft.com/playwright:v1.64.0-noble") + (
            f"    container:\n      image: mcr.microsoft.com/playwright:v1.65.0-noble@{DIGEST}\n")
        self.write(workflow=workflow)
        self.assertIn("pinned by a whole sha256 digest", self.problems()[0])

    def test_the_cli_exits_1_and_names_the_mismatch(self) -> None:
        self.write(image=f"mcr.microsoft.com/playwright:v1.64.0-noble@{DIGEST}")
        argv = ["--workflow", str(self.workflow), "--package", str(self.package), "--lock", str(self.lock)]
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertEqual(1, gate.main(argv))
        self.assertIn("::error::playwright-image-gate: the image is Playwright 1.64.0", out.getvalue())


class TheRepository(unittest.TestCase):
    """The subject the gate looks at, read as it is, so a gate that stopped reading it fails here."""

    def test_this_repository_passes(self) -> None:
        self.assertEqual([], gate.check(gate.DEFAULT_WORKFLOW, gate.DEFAULT_PACKAGE, gate.DEFAULT_LOCK))

    def test_the_gate_reads_the_image_the_shards_run_in(self) -> None:
        block = gate.job_block(gate.DEFAULT_WORKFLOW.read_text(encoding="utf-8"), gate.JOB)
        assert block is not None
        image, problems = gate.image_of(block)
        self.assertEqual([], problems)
        self.assertRegex(image or "", gate.IMAGE)


def ci() -> str:
    return gate.DEFAULT_WORKFLOW.read_text(encoding="utf-8")


def job(name: str) -> str:
    block = gate.job_block(ci(), name)
    assert block is not None, f"ci.yml has no {name} job"
    return block


def step(block: str, name: str) -> str:
    """The step of a job opened by `- name: <name>`, to the next step or the first line indented less than its keys."""
    lines = block[block.index(f"      - name: {name}\n"):].splitlines(keepends=True)
    kept = lines[:1]
    for line in lines[1:]:
        if line.strip() and (line.startswith("      - ") or len(line) - len(line.lstrip(" ")) < 8):
            break
        kept.append(line)
    return "".join(kept)


class TheSmokeJob(unittest.TestCase):
    """`smoke` is the required check, so it must be red unless every shard ran and passed."""

    def test_it_needs_the_shards_and_runs_whatever_they_concluded(self) -> None:
        block = job("smoke")
        self.assertIn("    needs: [smoke-shard]\n", block)
        self.assertIn("    if: always()\n", block)
        self.assertNotIn("continue-on-error", block)

    def test_it_runs_the_gate(self) -> None:
        whole = step(job("smoke"), "The Playwright image is the version the SPA locks")
        self.assertEqual(
            "      - name: The Playwright image is the version the SPA locks\n"
            "        run: python3 .github/playwright-image-gate/playwright_image_gate.py\n",
            whole.rstrip("\n") + "\n")

    def deciding(self) -> str:
        whole = step(job("smoke"), "Every shard passed")
        self.assertIn("        env:\n          SHARDS: ${{ needs.smoke-shard.result }}\n", whole)
        self.assertNotIn("if:", whole)
        script = whole[whole.index("        run: |\n") + len("        run: |\n"):]
        return "".join(line[10:] + "\n" for line in script.splitlines() if line.strip())

    def test_only_a_success_across_every_shard_passes(self) -> None:
        script = self.deciding()
        for result, status in (("success", 0), ("failure", 1), ("cancelled", 1), ("skipped", 1), ("", 1)):
            with self.subTest(result=result):
                ran = subprocess.run(
                    [BASH, "-c", script],
                    env={"SHARDS": result},
                    capture_output=True,
                    text=True,
                    encoding="utf-8")
                self.assertEqual(status, ran.returncode, ran.stdout + ran.stderr)


class TheShardJob(unittest.TestCase):
    def test_every_shard_index_runs_once(self) -> None:
        block = job("smoke-shard")
        listed = re.search(r"^        shard: \[([0-9, ]+)\]$", block, re.MULTILINE)
        total = re.search(r"--shard=\$\{\{ matrix\.shard \}\}/(\d+)$", block, re.MULTILINE)
        assert listed and total, block
        shards = [int(n) for n in listed.group(1).split(",")]
        self.assertEqual(list(range(1, int(total.group(1)) + 1)), shards)
        self.assertIn("      fail-fast: false\n", block)

    def test_each_shard_uploads_its_report_under_its_own_name(self) -> None:
        block = job("smoke-shard")
        self.assertIn("          name: playwright-report-${{ matrix.shard }}\n", block)
        self.assertIn("          path: src/Admin.Web/playwright-report/\n", block)

    def test_nothing_installs_a_browser_or_its_system_packages(self) -> None:
        block = job("smoke-shard")
        for text in ("playwright install", "apt", "sudo"):
            with self.subTest(text=text):
                self.assertNotIn(text, block)


if __name__ == "__main__":
    unittest.main()
