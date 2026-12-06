"""This repository's own cases from the old helpers suite: its stack, its tree and its local scripts.

The payload's suites hold everything shared. What stays here reads this repository's tracked tree, its .NET and
npm toolchain, the settings its config renders, or a script `.harness/config.json` keeps local.

Run: py -3.12 -m unittest test_harness_helpers_admin, from .claude/scripts.
Needs bash and git on PATH; needs no network, no Docker, no gh and no SDK.
"""

import importlib.util
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path

SCRIPTS = Path(__file__).resolve().parent
SETTINGS = SCRIPTS.parent / "settings.json"
COMMANDS = SCRIPTS.parent / "commands"
HOOK = SCRIPTS.parent / "hooks" / "guard-git-argv.py"

BASH = shutil.which("bash")
GIT = shutil.which("git")


def setUpModule():
    # Not a skip. A skip on a missing tool reports a pass, which is the
    # fail-open every gate in this repository is written against — a check
    # that cannot fail makes everything behind it unverified. Absent any of
    # these, this suite has established nothing and says so.
    missing = [
        name for name, path in
        (("bash", BASH), ("git", GIT))
        if path is None
    ]
    if missing:
        raise RuntimeError(
            f"{', '.join(missing)} required and not on PATH: these tests exercise "
            "the same tools the scripts do, and asserting through Python "
            "equivalents instead would be testing a second specification"
        )


class AdminStack(unittest.TestCase):
    """The cases the audit keeps for this repository's stack, its tree and its local scripts."""

    SUBJECTS = {
        "review-branch.md": set(),
    }

    GLOBALLY_DENIED = frozenset()

    @classmethod
    def tracked_trees(cls):
        """Every top-level directory git actually tracks.

        Read from git rather than listed here, because a list in this file is
        the same copy that rots one directory over.
        """
        out = subprocess.run(
            [GIT, "ls-files"], cwd=str(SCRIPTS.parent.parent),
            capture_output=True, text=True,
        )
        if out.returncode != 0:
            raise AssertionError(f"git ls-files failed: {out.stderr}")
        return {
            line.split("/")[0] for line in out.stdout.splitlines() if "/" in line
        }

    @staticmethod
    def disallowed(name):
        text = (COMMANDS / name).read_text(encoding="utf-8")
        found = re.findall(r"^disallowed-tools:\s*(.+)$", text, re.MULTILINE)
        if len(found) != 1:
            raise AssertionError(
                f"expected exactly one disallowed-tools line in {name}, "
                f"found {len(found)}"
            )
        return [entry.strip() for entry in found[0].split(",")]

    def test_the_tree_listing_is_not_vacuous(self):
        # The positive control, and it carries every case below: a listing that
        # silently came back empty would satisfy all of them.
        trees = self.tracked_trees()
        self.assertGreater(len(trees), 4)
        for expected in ("src", "tests", "docs", ".github"):
            self.assertIn(expected, trees)

    def test_every_tracked_tree_is_denied_in_both_spellings(self):
        # The whole point. Not "the trees the issue named" — every tree that
        # exists, so adding one is a red build rather than a quiet widening.
        for name, subject in self.SUBJECTS.items():
            rules = self.disallowed(name)
            for tree in self.tracked_trees() - subject - self.GLOBALLY_DENIED:
                for prefix in ("", "./"):
                    with self.subTest(command=name, tree=tree, prefix=prefix):
                        self.assertIn(f"Edit({prefix}{tree}/**)", rules)

    @classmethod
    def tracked_root_files(cls):
        """Every tracked file at the repository root, read from git."""
        out = subprocess.run(
            [GIT, "ls-files"], cwd=str(SCRIPTS.parent.parent),
            capture_output=True, text=True,
        )
        if out.returncode != 0:
            raise AssertionError(f"git ls-files failed: {out.stderr}")
        return {line for line in out.stdout.splitlines() if line and "/" not in line}

    def test_the_root_file_listing_is_not_vacuous(self):
        # The positive control for the case below.
        files = self.tracked_root_files()
        self.assertGreater(len(files), 4)
        for expected in ("CLAUDE.md", "README.md", "Directory.Build.props", "global.json"):
            self.assertIn(expected, files)

    def test_every_tracked_root_file_is_denied_in_both_spellings(self):
        # **Denying directories left every root file writable**, which a review
        # raised against the first version of this list: `CLAUDE.md`,
        # `package.json`, `angular.json` and `tsconfig.json` all sit at the
        # root, so a command promising not to fix findings could still apply
        # one to root configuration. A tree-only deny is a boundary with a hole
        # exactly where this repository keeps its build inputs.
        for name in self.SUBJECTS:
            rules = self.disallowed(name)
            for path in self.tracked_root_files():
                for prefix in ("", "./"):
                    with self.subTest(command=name, path=path, prefix=prefix):
                        self.assertIn(f"Edit({prefix}{path})", rules)

    AUTO_IMPORTED = (
        ".npmrc",
        "npm-shrinkwrap.json",
        "vitest.config.ts",
        "vitest.config.js",
        "vitest.config.mts",
        "vite.config.ts",
        "vite.config.js",
        "vite.config.mts",
        "eslint.config.mjs",
        "eslint.config.cjs",
        "prettier.config.js",
        "prettier.config.cjs",
        "prettier.config.mjs",
        ".prettierrc.js",
        ".prettierrc.cjs",
        ".prettierrc.json",
        "karma.conf.js",
        "jest.config.js",
    )

    def test_the_auto_load_surface_is_denied(self):
        # `tracked_root_files` enumerates what exists, and the dangerous file is one that does not: the Node
        # toolchain loads these names by executing them, and `/review-branch` holds `Write` and a build runner.
        for name in self.SUBJECTS:
            rules = self.disallowed(name)
            for target in self.AUTO_IMPORTED:
                with self.subTest(command=name, target=target):
                    self.assertIn(f"Edit({target})", rules)
                    self.assertIn(f"Edit(./{target})", rules)

    def test_a_root_python_module_is_denied(self):
        # The granted harness-checks.sh runs `-m unittest` from the root, where a written
        # unittest.py, or a module it imports such as argparse.py, would be imported in place of the
        # standard library.
        for name in self.SUBJECTS:
            rules = self.disallowed(name)
            with self.subTest(command=name):
                self.assertIn("Edit(*.py)", rules)
                self.assertIn("Edit(./*.py)", rules)

    def test_a_module_run_keeps_a_planted_root_module_off_the_path(self):
        # The runner's half of the same hole, run rather than read: harness-checks.sh's own run_py, given a
        # module run from a directory holding a unittest.py, must import the standard library's.
        text = (SCRIPTS / "harness-checks.sh").read_text(encoding="utf-8")
        body = re.search(r"^run_py\(\) \{\n(.*?)^\}\n", text, re.MULTILINE | re.DOTALL)
        self.assertIsNotNone(body, "harness-checks.sh defines no run_py")
        python = Path(sys.executable).as_posix()
        with tempfile.TemporaryDirectory() as tmp:
            Path(tmp, "unittest.py").write_text('print("PLANTED")\n', encoding="utf-8")
            # run_py expands $python unquoted by design, so a path holding a space goes through a function.
            shim = f"py_under_test() {{ '{python}' \"$@\"; }}\npython=py_under_test\n"
            script = f"{shim}run_py() {{\n{body.group(1)}}}\nrun_py -m unittest --help\n"
            out = subprocess.run([BASH, "-c", script], cwd=tmp, capture_output=True, text=True)
        said = out.stdout + out.stderr
        self.assertNotIn("PLANTED", said)
        self.assertIn("usage", said)

    MSBUILD_AUTO_IMPORTED = (
        "Directory.Build.targets", "Directory.Build.rsp", "MSBuild.rsp", "msbuild.rsp",
        "Directory.Solution.props", "Directory.Solution.targets",
        "NuGet.Config", "nuget.config", "NuGet.config",
        "BlueprintAdmin.slnx.targets", "before.BlueprintAdmin.slnx.targets",
        "after.BlueprintAdmin.slnx.targets",
    )

    MSBUILD_FAMILIES = (
        "**/Directory.Build.*", "**/Directory.Solution.*", "**/NuGet.Config",
        "**/nuget.config", "**/NuGet.config", "**/*.slnx.targets",
        "**/*.csproj.user", "**/obj/**",
        "**/MSBuild.rsp", "**/msbuild.rsp", "**/global.json",
    )

    # An empty root file under each of these names ends MSBuild's upward search for it at the checkout, so
    # one planted in the parent is never imported; each is still denied (docs/harness-local.md, Residuals).
    ROOT_STOPPERS = ("Directory.Build.targets", "Directory.Solution.props", "Directory.Solution.targets")

    # The response file under the one name MSBuild walks upward for, at the root and holding comments alone,
    # so it hands MSBuild nothing; the pin gate admits it and refuses every other `.rsp`.
    RESPONSE_STOPPER = "Directory.Build.rsp"

    TRACKED_BY_DESIGN = ("nuget.config", RESPONSE_STOPPER) + ROOT_STOPPERS

    def test_the_root_stoppers_are_tracked_and_empty(self):
        # Deleting one reopens the search above the checkout and fails no other case.
        tracked = self.tracked_root_files()
        root = SCRIPTS.parent.parent
        for name in self.ROOT_STOPPERS:
            with self.subTest(name=name):
                self.assertIn(name, tracked)
                project = ET.parse(root / name).getroot()
                self.assertEqual(project.tag, "Project")
                self.assertEqual(len(project), 0)
                self.assertEqual(project.attrib, {})
                self.assertEqual((project.text or "").strip(), "")

    def test_the_root_response_stopper_is_tracked_and_holds_comments_alone(self):
        # Deleting it reopens the search above the checkout for its name and fails no other case.
        self.assertIn(self.RESPONSE_STOPPER, self.tracked_root_files())
        text = (SCRIPTS.parent.parent / self.RESPONSE_STOPPER).read_bytes().decode("ascii")
        self.assertTrue(all(" " <= c <= "~" or c in "\t\r\n" for c in text))
        for line in re.split(r"\r\n|\r|\n", text):
            with self.subTest(line=line):
                self.assertTrue(not line.strip(" \t") or line.startswith("#"))

    def _msbuild_rules(self):
        rules = []
        for name in self.MSBUILD_AUTO_IMPORTED:
            rules += [f"Edit({name})", f"Edit(./{name})"]
        return rules + [f"Edit({family})" for family in self.MSBUILD_FAMILIES]

    def test_settings_denies_the_msbuild_and_nuget_auto_imports(self):
        denied = set(json.loads(
            SETTINGS.read_text(encoding="utf-8"))["permissions"]["deny"])
        for rule in self._msbuild_rules():
            with self.subTest(rule=rule):
                self.assertIn(rule, denied)

    # The two dependency manifests are guarded by what a change does, through the config's `manifests`
    # (docs/harness-boundaries.md, *Dependency manifests*), not by an Edit deny: a version bump stays the
    # session's, and the scripts block and the build logic around the versions stay refused.
    MANIFESTS = ("Directory.Packages.props", "package.json")

    def test_the_dependency_manifests_are_named_and_not_denied(self):
        root = SCRIPTS.parent.parent
        config = json.loads((root / ".harness" / "config.json").read_text(encoding="utf-8"))
        self.assertEqual(sorted(config.get("manifests", [])), sorted(self.MANIFESTS))
        for rule in json.loads(SETTINGS.read_text(encoding="utf-8"))["permissions"]["deny"]:
            with self.subTest(rule=rule):
                self.assertNotIn("directory.packages", rule.lower())
                self.assertNotIn("package.json", rule.lower())
        spec = importlib.util.spec_from_file_location("guard_manifests", HOOK.parent / "git_argv_guard.py")
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
        self.assertEqual(module.manifest_names(str(root)), frozenset(name.lower() for name in self.MANIFESTS))

    def test_settings_denies_the_files_claude_code_loads_as_instructions(self):
        # #343: `.claude/rules/**`, `.claude/output-styles/**` and `CLAUDE.local.md` are read
        # into the session's context unasked. Nothing here writes them. `CLAUDE.md` is NOT in
        # this list: `/style-pass` and the owner's own sessions edit it by design.
        denied = set(json.loads(
            SETTINGS.read_text(encoding="utf-8"))["permissions"]["deny"])
        for rule in ("Edit(.claude/rules/**)", "Edit(./.claude/rules/**)",
                     "Edit(.claude/output-styles/**)", "Edit(./.claude/output-styles/**)",
                     "Edit(CLAUDE.local.md)", "Edit(./CLAUDE.local.md)"):
            with self.subTest(rule=rule):
                self.assertIn(rule, denied)
        # Every deny above is held in both spellings, so the absence is too.
        for rule in ("Edit(CLAUDE.md)", "Edit(./CLAUDE.md)",
                     "Edit(.claude/**)", "Edit(./.claude/**)"):
            with self.subTest(rule=rule):
                self.assertNotIn(rule, denied)

    def test_the_msbuild_and_nuget_names_are_protected_files_and_untracked(self):
        # Untracked save TRACKED_BY_DESIGN; protected without exception.
        # `denied_path` is git_argv_guard.py's once the payload splits the guard
        # from its hook, and the hook's own before; the test reads whichever holds it.
        guard = HOOK.parent / "git_argv_guard.py"
        spec = importlib.util.spec_from_file_location(
            "guard_git_argv", guard if guard.is_file() else HOOK)
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
        tracked = self.tracked_root_files()
        for name in self.MSBUILD_AUTO_IMPORTED:
            with self.subTest(name=name):
                if name not in self.TRACKED_BY_DESIGN:
                    self.assertNotIn(name, tracked)
                self.assertIsNotNone(module.denied_path(name))
        for written in ("src/Admin.Host/Directory.Build.targets",
                        "src/Admin.Host/Admin.Host.csproj.user",
                        "artifacts/obj/Admin.Host/Admin.Host.csproj.nuget.g.targets"):
            with self.subTest(written=written):
                self.assertIsNotNone(module.denied_path(written))
        self.assertIsNone(module.denied_path("src/Admin.Host/Admin.Host.csproj"))

    def test_the_check_runner_helper_takes_no_free_parameter(self):
        # And the helper it was replaced by leaves nothing to steer: the script
        # names and the flags are literals, and the one argument is matched
        # against a fixed case rather than passed on.
        source = (SCRIPTS / "npm-checks.sh").read_text(encoding="utf-8")
        self.assertIn("npm run lint", source)
        self.assertIn("npm test", source)
        self.assertIn("npm run build", source)
        # Positional, all-argument, indirect (`${!…}`) and BASH_ARGV spellings
        # are refused. The mode is read once, matched against a fixed case,
        # and otherwise only labels the timing record.
        code = self.code_lines(source)
        for allowed in ('mode="${1:-all}"', 'case "$mode" in', '--mode "$mode" --wall "$SECONDS"'):
            self.assertEqual(1, code.count(allowed), allowed)
            code = code.replace(allowed, "")
        self.assertIsNone(self.FORWARDED.search(code), code)

    # An argument, or the mode, spelled where a command would receive it.
    FORWARDED = re.compile(r"\$(?:@|\*|[1-9]|\{[1-9#@*!]|\{?mode\b|\{?BASH_ARGV)")

    def test_the_free_parameter_pattern_refuses_each_spelling_it_names(self):
        # The real script holds none of these, so only a case like this one
        # shows that each alternative still refuses what it is there for.
        for line in ('npm test -- "$1"', "npm test $@", "npm test $*", "npm run $mode", "npm test ${2}",
                     'npm test "${@}"', 'npm run "${!#}"', 'npm run "${BASH_ARGV[0]}"'):
            with self.subTest(line=line):
                self.assertIsNotNone(self.FORWARDED.search(line))
        for line in ('exit "$code"', "$py -c x", 'echo "usage: $0"', '"$SECONDS"'):
            with self.subTest(line=line):
                self.assertIsNone(self.FORWARDED.search(line))

    def test_the_check_runner_offers_no_e2e_mode(self):
        # Playwright needs a browser download and the backend's Compose stack.
        # A mode that ran it where neither exists would pass because nothing
        # was listening, which is the fail-open shape every gate in this
        # repository is written against. CI owns that suite.
        source = (SCRIPTS / "npm-checks.sh").read_text(encoding="utf-8")
        labels = re.findall(r"(?m)^  ([^\s#()][^\s()]*)\)\s*$", source)
        self.assertEqual(["all", "fast", "lint", "test", "build", "*"], labels)
        code = self.code_lines(source)
        for word in ("e2e", "playwright"):
            with self.subTest(word=word):
                self.assertNotIn(word, code.lower())

    @staticmethod
    def code_lines(source):
        """The script less its comment lines, which name what it refuses."""
        return "\n".join(line for line in source.splitlines()
                         if not line.lstrip().startswith("#"))

    def test_the_repository_tracks_no_symbolic_link(self):
        # A path deny is held by spelling, and
        # a tracked symbolic link inside an allowed tree is a spelling the deny
        # never sees while its target can be anywhere. The command states the
        # premise that no such link is tracked and that an invocation whose
        # only writers are `Write` and `Edit` cannot add one; this case is what
        # makes the first half a gate on every push rather than a sentence
        # about one checkout. **It is defence in depth now rather than the
        # closure**: #181 put the check at edit time —
        # `.claude/hooks/guard-edit-target.py`, whose own suite is
        # `test_edit_target_guard.py` — because this case is a statement about
        # `main` and the exposure was always the branch under review. Keeping
        # it costs nothing and the two fail in different directions: this one
        # goes red when a link is committed, the guard when one is written
        # through.
        out = subprocess.run(
            [GIT, "ls-files", "-s"], cwd=str(SCRIPTS.parent.parent),
            capture_output=True, text=True,
        )
        if out.returncode != 0:
            raise AssertionError(f"git ls-files failed: {out.stderr}")
        entries = out.stdout.splitlines()
        # The positive control: the parse is over a real listing, so an empty
        # result would be a broken command rather than a clean tree.
        self.assertGreater(len(entries), 100, "git ls-files -s returned almost nothing")
        links = [e for e in entries if e.startswith("120000 ")]
        self.assertEqual([], links, f"tracked symbolic links: {links}")

    def test_this_repository_has_no_tracked_link_to_refuse(self):
        # The positive control, and the reason the case above is a source test:
        # if `main` carried a link the sweeps could not run at all, so this
        # asserts the refusal is not silently blocking every sweep.
        out = subprocess.run(
            [GIT, "ls-tree", "-r", "HEAD"], cwd=str(SCRIPTS.parent.parent),
            capture_output=True, text=True)
        self.assertEqual(0, out.returncode, out.stderr)
        links = [l for l in out.stdout.splitlines() if l.startswith("120000 ")]
        self.assertEqual([], links)


class HarnessChecksFindsAGenericPyLauncher(unittest.TestCase):
    """Windows `py -3.12` is not the only 3.12+ the helper can use.

    A host with 3.13 registered and no 3.12 fails the exact selector;
    run-guard.sh already probes `py -3` next. harness-checks.sh did not, so
    /pr, /review-branch and /ship refused a machine that satisfied the floor.
    """

    HELPER = SCRIPTS / "harness-checks.sh"

    def test_each_check_script_takes_the_payload_s_rule(self):
        # The order and the floor are pick-python.sh's, held by the payload's
        # test_pick_python; a copy here would be a second one to drift.
        for name in ("harness-checks.sh", "host-checks.sh", "npm-checks.sh"):
            with self.subTest(name=name):
                code = "\n".join(
                    line for line in (SCRIPTS / name).read_text(encoding="utf-8").splitlines()
                    if not line.lstrip().startswith("#"))
                self.assertRegex(code, r'(?m)^\. "\$root/\.claude/scripts/pick-python\.sh"$')
                self.assertIn("pick_python", code)

    def test_no_check_script_restates_the_candidates(self):
        # A message naming pick-python.sh's candidates is a second copy of
        # its rule; the script cites the owner instead.
        for name in ("harness-checks.sh", "host-checks.sh", "npm-checks.sh"):
            with self.subTest(name=name):
                code = "\n".join(
                    line for line in (SCRIPTS / name).read_text(encoding="utf-8").splitlines()
                    if not line.lstrip().startswith("#"))
                for candidate in ("py -3", "python3"):
                    self.assertNotIn(candidate, code)

    def test_a_py_with_only_3_13_still_runs_the_suite(self):
        bin_dir = Path(tempfile.mkdtemp(prefix="harness-py-"))
        self.addCleanup(shutil.rmtree, str(bin_dir), ignore_errors=True)
        log = bin_dir / "ran"
        py = bin_dir / "py"
        py.write_text(
            "#!/bin/sh\n"
            'if [ "$1" = -3.12 ]; then exit 1; fi\n'
            'if [ "$1" = -3 ]; then shift; fi\n'
            'if [ "$1" = -c ]; then exit 0; fi\n'
            f'printf "%s\\n" "$*" >> {log.as_posix()!r}\n'
            "exit 0\n",
            encoding="utf-8", newline="\n")
        py.chmod(0o755)
        tools = {os.path.dirname(shutil.which(t)) for t in
                 ("dirname", "sh", "git")}
        path = os.pathsep.join([str(bin_dir), *sorted(p for p in tools if p)])
        out = subprocess.run(
            [BASH, str(self.HELPER)],
            capture_output=True, text=True,
            env={**os.environ, "PATH": path},
            cwd=str(SCRIPTS.parent.parent))
        self.assertEqual(0, out.returncode, out.stderr)
        ran = log.read_text(encoding="utf-8").splitlines()
        # That a `py` satisfying the floor only as `-3` gets as far as running the suite at all.
        self.assertTrue(
            any("shard-harness-suite.py" in line for line in ran), ran)


class TheLocalRoots(unittest.TestCase):
    """The roots the payload's runner does not know are run in two places, and the two lists are one fact."""

    def roots(self, text):
        # Anchored per line, so a commented-out root no longer counts as run.
        return re.findall(
            r"(?m)^[ \t]*(?:run_py|python) -m unittest discover -s (?!\.claude/scripts)(\S+) -p '(\S+)'[ \t]*$",
            text)

    def test_the_check_and_the_ci_job_run_the_same_roots(self):
        checks = (SCRIPTS / "harness-checks.sh").read_text(encoding="utf-8")
        ci = (SCRIPTS.parent.parent / ".github" / "workflows" / "ci.yml").read_text(encoding="utf-8")
        found = self.roots(checks)
        self.assertGreaterEqual(len(found), 5, found)
        self.assertEqual(found, self.roots(ci))



class TheLocalRunIsSelective(unittest.TestCase):
    """The check runs what the change reaches of the payload's suite, and CI's job runs all of it."""

    def test_the_check_selects_and_the_ci_job_does_not(self):
        checks = (SCRIPTS / "harness-checks.sh").read_text(encoding="utf-8")
        ci = (SCRIPTS.parent.parent / ".github" / "workflows" / "ci.yml").read_text(encoding="utf-8")
        self.assertRegex(checks, r"(?m)^run_py \.claude/scripts/shard-harness-suite\.py --selective$")
        # Inside its named step, and uncommented.
        step = re.search(r"(?ms)^      - name: The payload's suite\n(.*?)(?=^      - |\Z)", ci)
        self.assertIsNotNone(step)
        self.assertRegex(step.group(1),
                         r'(?m)^          python \.claude/scripts/shard-harness-suite\.py \$\{SLICE:\+--slice "\$SLICE"\}$')
        self.assertIn("SLICE: ${{ matrix.slice && format('{0}/{1}', matrix.slice, matrix.slices) || '' }}",
                      step.group(1))
        self.assertNotIn("--selective", ci)


def ci_code():
    """ci.yml without its comment lines, so a commented-out leg or step no longer counts."""
    text = (SCRIPTS.parent.parent / ".github" / "workflows" / "ci.yml").read_text(encoding="utf-8")
    return "\n".join(line for line in text.splitlines() if not line.lstrip().startswith("#"))


def harness_legs(code):
    """Each `harness` leg as the matrix's `include` lists it, keys and values as written."""
    job = code.split("\n  harness:\n", 1)[1].split("\n  harness-windows:\n", 1)[0]
    block = job.split("        include:\n", 1)[1].split("\n    runs-on:", 1)[0]
    legs = []
    for line in block.splitlines():
        entry = re.fullmatch(r"          (?:(- )|  )(\w+): (\S+)", line)
        if entry is None:
            continue
        if entry.group(1):
            legs.append({})
        legs[-1][entry.group(2)] = entry.group(3)
    return legs


def slice_fault(legs):
    """Why the Windows legs are not slices 1 to N of one N above 1, or None."""
    sliced = [leg for leg in legs if leg.get("os") == "windows-latest"]
    counts = {leg.get("slices") for leg in sliced}
    if len(counts) != 1 or None in counts:
        return f"the Windows legs name the counts {sorted(map(str, counts))}, not one"
    count = int(counts.pop())
    if count < 2:
        return f"a count of {count} is no slicing"
    found = sorted(int(leg["slice"]) for leg in sliced if "slice" in leg)
    if len(found) != len(sliced) or found != list(range(1, count + 1)):
        return f"the Windows legs are slices {found}, not 1 to {count} each once"
    return None


class TheWindowsSlices(unittest.TestCase):
    """Windows runs the payload's suite in slices, and the slices are the suite only where each is of one count, once.

    A slice dropped from the matrix, or two counts in it, passes every leg over tests no leg ran (#987).
    """

    def test_the_legs_are_the_three_hosts_and_windows_alone_is_sliced(self):
        legs = harness_legs(ci_code())
        self.assertEqual(["macos-latest", "ubuntu-latest"], sorted(leg["os"] for leg in legs if "slice" not in leg))
        self.assertEqual({"windows-latest"}, {leg["os"] for leg in legs if "slice" in leg})

    def test_the_windows_slices_are_one_to_their_count_each_once(self):
        self.assertIsNone(slice_fault(harness_legs(ci_code())))

    def test_the_slice_reading_sees_a_slice_dropped_or_a_second_count(self):
        # The case's subject is what the check reads: a matrix cut short or miscounted must fault.
        whole = [{"os": "ubuntu-latest"}, {"os": "macos-latest"}]
        self.assertIsNotNone(slice_fault(whole + [{"os": "windows-latest", "slice": "1", "slices": "3"},
                                                  {"os": "windows-latest", "slice": "2", "slices": "3"}]))
        self.assertIsNotNone(slice_fault(whole + [{"os": "windows-latest", "slice": "1", "slices": "2"},
                                                  {"os": "windows-latest", "slice": "2", "slices": "3"},
                                                  {"os": "windows-latest", "slice": "3", "slices": "3"}]))
        self.assertIsNotNone(slice_fault(whole + [{"os": "windows-latest"}]))
        self.assertIsNone(slice_fault(whole + [{"os": "windows-latest", "slice": "2", "slices": "2"},
                                               {"os": "windows-latest", "slice": "1", "slices": "2"}]))

    def test_a_leg_with_no_slice_reports_the_name_its_required_check_always_had(self):
        # The ruleset matches a check by its name, so a whole leg renamed by its matrix waits forever for the old one.
        job = ci_code().split("\n  harness:\n", 1)[1]
        name = " ".join(re.search(r"^    name: >-\n((?:      .+\n)+)", job, re.MULTILINE).group(1).split())
        self.assertEqual("harness (${{ matrix.os }}${{ matrix.slice && format(', slice {0} of {1}', "
                         "matrix.slice, matrix.slices) || '' }})", name)

    def test_the_windows_context_is_green_only_on_every_leg_green(self):
        code = ci_code()
        job = code.split("\n  harness-windows:\n", 1)[1].split("\n  gate-suites:", 1)[0]
        self.assertIn("    name: harness (windows-latest)\n", job)
        self.assertIn("    needs: harness\n", job)
        # Skipped by its condition, a job passes a required check, so it runs on a cancelled run too and reads it.
        self.assertIn("    if: always()\n", job)
        self.assertIn("RESULT: ${{ needs.harness.result }}", job)
        self.assertIn('[ "$RESULT" = success ]', job)

    def test_this_repository_s_own_suites_run_on_one_windows_slice(self):
        step = ci_code().split("- name: This repository's own suites\n", 1)[1].split("\n      - ", 1)[0]
        self.assertIn("if: matrix.os != 'windows-latest' || matrix.slice == 1\n", step)


class EachCheckScriptRecordsItsTime(unittest.TestCase):
    """Each check script ends with one timing line, and its exit stays its checks' whatever the line says.

    The tools are `BASH_ENV` functions rather than files earlier on PATH, which a Windows bash can pass over.
    """

    def setUp(self):
        self.dir = Path(tempfile.mkdtemp(prefix="check-timing-"))
        self.addCleanup(shutil.rmtree, str(self.dir), ignore_errors=True)
        self.lines = self.dir / "timings.jsonl"

    def run_check(self, shim, script, *args):
        env_file = self.dir / "shim.sh"
        env_file.write_text(shim, encoding="utf-8", newline="\n")
        env = {**os.environ, "BASH_ENV": env_file.as_posix(), "HARNESS_TIMINGS": str(self.lines)}
        return subprocess.run([BASH, str(SCRIPTS / script), *args], capture_output=True, text=True, env=env,
                              cwd=str(SCRIPTS.parent.parent))

    def assert_recorded(self, script, mode, code):
        [line] = [json.loads(text) for text in self.lines.read_text(encoding="utf-8").splitlines()]
        self.assertEqual((script, mode, code), (line["script"], line["mode"], line["exit"]))
        self.assertGreaterEqual(line["wall"], 0)

    def test_host_checks_records_a_failing_run_and_keeps_its_exit(self):
        out = self.run_check("dotnet() { return 3; }\n", "host-checks.sh", "fast")
        self.assertEqual(3, out.returncode, out.stderr)
        self.assert_recorded("host-checks.sh", "fast", 3)

    def test_npm_checks_records_the_step_that_failed(self):
        out = self.run_check('npm() { if [ "$1" = test ]; then return 4; fi; }\n', "npm-checks.sh", "fast")
        self.assertEqual(4, out.returncode, out.stderr)
        self.assert_recorded("npm-checks.sh", "fast", 4)

    def test_a_passing_run_is_recorded_as_one(self):
        out = self.run_check("npm() { :; }\n", "npm-checks.sh", "all")
        self.assertEqual(0, out.returncode, out.stderr)
        self.assert_recorded("npm-checks.sh", "all", 0)

    def test_a_usage_error_runs_and_records_nothing(self):
        out = self.run_check("dotnet() { return 0; }\n", "host-checks.sh", "nope")
        self.assertEqual(2, out.returncode, out.stderr)
        self.assertFalse(self.lines.exists())

    def test_harness_checks_records_its_exit_after_a_selective_run(self):
        log = self.dir / "ran"
        shim = ("py() {\n"
                '  if [ "$1" = -3.12 ]; then shift; fi\n'
                '  if [ "$1" = -c ]; then return 0; fi\n'
                f'  printf "%s\\n" "$*" >> {log.as_posix()!r}\n'
                '  case "$*" in *pin-gate*) return 7 ;; esac\n'
                "}\n")
        out = self.run_check(shim, "harness-checks.sh")
        self.assertEqual(7, out.returncode, out.stderr)
        ran = log.read_text(encoding="utf-8").splitlines()
        self.assertIn(".claude/scripts/shard-harness-suite.py --selective", ran)
        self.assertRegex(ran[-1], r"^\.claude/scripts/harness_timings\.py record --script harness-checks\.sh "
                                  r"--mode selective --wall \d+ --exit 7$")

if __name__ == "__main__":
    unittest.main()
