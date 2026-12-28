#!/usr/bin/env python3
"""Fail the build when the Playwright image the smoke shards run in is not the Playwright the SPA installs.

The subject is ci.yml's `smoke-shard` job and the SPA's manifest and lockfile; the README owns the claim.
"""

from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path

GATE_DIR = Path(__file__).resolve().parent
REPO_ROOT = GATE_DIR.parents[1]

DEFAULT_WORKFLOW = REPO_ROOT / ".github" / "workflows" / "ci.yml"
DEFAULT_PACKAGE = REPO_ROOT / "src" / "Admin.Web" / "package.json"
DEFAULT_LOCK = REPO_ROOT / "src" / "Admin.Web" / "package-lock.json"

JOB = "smoke-shard"
PACKAGE = "@playwright/test"
# What `npm ci` installs from the lockfile: the test runner, and the two packages beneath it whose
# version names the browser builds they drive. The image carries the builds of one version.
LOCKED = ("@playwright/test", "playwright", "playwright-core")

IMAGE = re.compile(r"^mcr\.microsoft\.com/playwright:v(?P<version>\d+\.\d+\.\d+)-[a-z]+@sha256:[0-9a-f]{64}$")
EXACT = re.compile(r"^\d+\.\d+\.\d+$")


def job_block(workflow: str, name: str) -> str | None:
    """One job's block of a workflow, from its key to the next job's, or None when it has none."""
    if "\njobs:\n" not in workflow:
        return None
    jobs = workflow.split("\njobs:\n", 1)[1]
    match = re.search(
        rf"^  {re.escape(name)}:[ \t]*(?:#.*)?\n(.*?)(?=^  [A-Za-z0-9_-]+:[ \t]*(?:#.*)?\n|^\S|\Z)",
        jobs,
        re.MULTILINE | re.DOTALL
    )
    return match.group(1) if match else None


def image_of(block: str) -> tuple[str | None, list[str]]:
    """The job's container image, read from `container:`'s `image:` key, or the reason it has none."""
    containers = re.findall(r"^    container:[ \t]*(.*)$", block, re.MULTILINE)
    if len(containers) != 1:
        return None, [f"the {JOB} job has {len(containers)} `container:` keys, not one"]
    if containers[0].strip() and not containers[0].lstrip().startswith("#"):
        return None, [f"the {JOB} job's `container:` is a one-line value, not a mapping with an `image:` key"]
    images = re.findall(r"^      image:[ \t]*(\S.*?)[ \t]*(?:[ \t]#.*)?$", block, re.MULTILINE)
    if len(images) != 1:
        return None, [f"the {JOB} job's container has {len(images)} `image:` keys, not one"]
    return images[0], []


def check(workflow: Path, package: Path, lock: Path) -> list[str]:
    block = job_block(workflow.read_text(encoding="utf-8"), JOB)
    if block is None:
        return [f"{workflow.name} has no {JOB} job, so no image was read"]
    image, problems = image_of(block)
    if image is None:
        return problems
    match = IMAGE.match(image)
    if match is None:
        return [f"{image}: not mcr.microsoft.com/playwright:v<x.y.z>-<distro> pinned by a whole sha256 digest"]
    version = match.group("version")

    manifest = json.loads(package.read_text(encoding="utf-8"))
    pinned = {**manifest.get("dependencies", {}), **manifest.get("devDependencies", {})}.get(PACKAGE)
    if pinned is None:
        problems.append(f"{package.name} does not name {PACKAGE}")
    elif not EXACT.match(pinned):
        problems.append(f"{package.name} pins {PACKAGE} as {pinned!r}, not one exact version")
    elif pinned != version:
        problems.append(f"the image is Playwright {version}, but {package.name} pins {PACKAGE} {pinned}")

    packages = json.loads(lock.read_text(encoding="utf-8")).get("packages", {})
    for name in LOCKED:
        locked = packages.get(f"node_modules/{name}", {}).get("version")
        if locked is None:
            problems.append(f"{lock.name} locks no {name}")
        elif locked != version:
            problems.append(f"the image is Playwright {version}, but {lock.name} locks {name} {locked}")
    return problems


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--workflow", type=Path, default=DEFAULT_WORKFLOW)
    parser.add_argument("--package", type=Path, default=DEFAULT_PACKAGE)
    parser.add_argument("--lock", type=Path, default=DEFAULT_LOCK)
    args = parser.parse_args(argv)

    problems = check(args.workflow, args.package, args.lock)
    for problem in problems:
        print(f"::error::playwright-image-gate: {problem}")
    if problems:
        return 1
    print(f"playwright-image-gate: the {JOB} image is the Playwright the SPA locks")
    return 0


if __name__ == "__main__":
    sys.exit(main())
