#!/usr/bin/env python3
"""What `main-red-guard.yml` runs at merge time: prints `legs=true|false` and `causes=<json>` for `$GITHUB_OUTPUT`.

README.md beside this file says what the difference is and how a cause is added.
"""

from __future__ import annotations

import argparse
import importlib.util
import json
import re
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SCRIPTS = ROOT / ".claude" / "scripts"
CAUSES = ".github/main-red-guard/causes.json"
RUNNERS = ("ubuntu-latest", "macos-latest", "windows-latest")


def _legs():
    """harness-legs.py, whose hyphen no import statement takes."""
    sys.path.insert(0, str(SCRIPTS))
    spec = importlib.util.spec_from_file_location("harness_legs", SCRIPTS / "harness-legs.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


legs = _legs()


class GuardError(Exception):
    pass


def load_causes(root: Path) -> list[dict]:
    """Each cause as the file writes it, refused whole on any entry the guard's matrix could not run."""
    try:
        data = json.loads((root / CAUSES).read_text(encoding="utf-8"))
    except (OSError, ValueError) as exc:
        raise GuardError(f"{CAUSES}: {exc}") from exc
    causes = data.get("causes") if isinstance(data, dict) else None
    if not isinstance(causes, list):
        raise GuardError(f"{CAUSES}: no `causes` list")
    for n, cause in enumerate(causes):
        where = f"{CAUSES}: cause {n}"
        if not isinstance(cause, dict) or set(cause) != {"issue", "paths", "os", "run"}:
            raise GuardError(f"{where} must hold exactly issue, paths, os and run")
        if type(cause["issue"]) is not int or cause["issue"] <= 0:
            raise GuardError(f"{where}: issue is not an issue number")
        paths = cause["paths"]
        if not isinstance(paths, list) or not paths or not all(isinstance(p, str) and p for p in paths):
            raise GuardError(f"{where}: paths is not a list of path prefixes")
        if cause["os"] not in RUNNERS:
            raise GuardError(f"{where}: os is not one of {', '.join(RUNNERS)}")
        if not isinstance(cause["run"], str) or not cause["run"].strip():
            raise GuardError(f"{where}: run is empty")
    return causes


def edits_the_rule(path: str) -> bool:
    """Whether `path` can change what the pull request's own run skipped, which `main`'s copy here cannot then say.

    That is ci.yml, and harness-legs.py's directory, where a new module shadows one it imports, but for the top level's
    suites and shell scripts. Case is folded, as the legs' own file systems fold it.
    """
    path = path.lower()
    return path == ".github/workflows/ci.yml" or (
        path.startswith(".claude/scripts/")
        and re.fullmatch(r"\.claude/scripts/(test_[^/]*\.py|[^/]*\.sh)", path) is None)


def _rule_moved(root: Path) -> bool:
    """Whether `main` changed the skip rule, or the reach it reads, since the branch forked, or that cannot be read.

    The pull request's own run may have decided by the older one, on a merge built before the change.
    """
    fork = legs._git(root, "merge-base", "HEAD^1", "HEAD^2")
    out = fork and legs._git(root, "diff", "--name-only", "--no-renames", "-z", fork.strip(), "HEAD^1")
    if out is None:
        return True
    return any(path in (legs.MANIFEST, legs.CONFIG) or edits_the_rule(path) for path in out.split("\0"))


def _merge_is_stale(root: Path, newest: str) -> bool:
    """Whether `main` at `newest` changed the rule, the reach or the causes since the merge was built, or that cannot
    be read: GitHub does not rebuild a merge ref when `main` moves.
    """
    out = legs._git(root, "diff", "--name-only", "--no-renames", "-z", "HEAD^1", newest)
    return out is None or any(path in (legs.MANIFEST, legs.CONFIG, CAUSES) or edits_the_rule(path)
                              for path in out.split("\0"))


def _since(root: Path, since: str) -> list[str] | None:
    """What the head changed after `since`, or None where that pass cannot narrow this one.

    It cannot where `since` lacks a commit of `main` the merge holds, or this clone lacks `since`, as after a rebase.
    """
    if legs._git(root, "merge-base", "--is-ancestor", "HEAD^1", since) is None:
        return None
    out = legs._git(root, "diff", "--name-only", "--no-renames", "-z", since, "HEAD^2")
    return None if out is None else [path for path in out.split("\0") if path]


def decide(root: Path, since: str = "", newest: str = "") -> dict:
    """Whether the skipped harness legs run, and which causes, for the merge ref at `root`."""
    whole = legs.changed_paths(root)
    if whole is None:
        raise GuardError("HEAD is not a merge commit, so it is not a pull request's merge ref")
    if newest and _merge_is_stale(root, newest):
        raise GuardError("`main` changed the skip rule or the causes after this merge was built: "
                         "rebase the branch onto main")
    # The pull request's own run decided its legs over the whole merge, so `since` narrows what is run here, not
    # whether that run skipped them.
    skipped = (not legs.should_test("pull_request", root) or any(edits_the_rule(path) for path in whole)
               or _rule_moved(root))
    paths = whole
    if since:
        delta = _since(root, since)
        paths = whole if delta is None else delta
    # A cause added after `since` never ran on the commits before it, so the causes narrow only where the list is
    # the one that pass read.
    same = not since or legs._git(root, "show", f"{since}:{CAUSES}") == legs._git(root, "show", f"HEAD:{CAUSES}")
    reach = paths if same else whole
    causes = [cause for cause in load_causes(root) if any(path.startswith(tuple(cause["paths"])) for path in reach)]
    return {"legs": bool(paths) and skipped, "causes": causes}


def lay_out(repo: Path, merge: str, into: Path) -> None:
    """`into` becomes a clone whose HEAD is `merge`, holding on disk only the data files the decision reads.

    The merge is the pull request's, so no file of it that could run is ever written here.
    """
    if (legs._git(repo, "clone", "--quiet", "--shared", "--no-checkout", str(repo), str(into)) is None
            or legs._git(into, "update-ref", "--no-deref", "HEAD", merge) is None):
        raise GuardError(f"{merge} could not be read")
    for path in (legs.MANIFEST, legs.CONFIG, CAUSES):
        text = legs._git(into, "show", f"HEAD:{path}")
        if text is not None:
            (into / path).parent.mkdir(parents=True, exist_ok=True)
            (into / path).write_text(text, encoding="utf-8", errors="surrogateescape")


def main(argv: list[str], repo: Path = ROOT) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--merge", required=True, help="the commit of the pull request's merge ref, already fetched")
    parser.add_argument("--since", default="", help="the head the guard last passed on, or empty")
    args = parser.parse_args(argv)
    try:
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch) / "merge"
            lay_out(repo, args.merge, root)
            newest = legs._git(repo, "rev-parse", "HEAD")
            if newest is None:
                raise GuardError("`main`'s own commit could not be read")
            decision = decide(root, args.since, newest.strip())
    except GuardError as exc:
        print(f"::error::{exc}", file=sys.stderr)
        return 1
    print(f"legs={str(decision['legs']).lower()}")
    print(f"causes={json.dumps(decision['causes'], separators=(',', ':'))}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
