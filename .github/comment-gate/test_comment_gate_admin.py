"""Every tracked C# line held to the comment gate's width, against the record `width_baseline_admin.txt` keeps.

The payload's whole-tree case only reads each file, and the gate judges added lines alone (its README, The width of a
C# line). The record keys each wide line by a digest of its text, so a rename or a moved line passes untouched, as a
Class A or B change needs; `--record` drops what the tree lost and adds nothing; review refuses a hand-added digest."""

import collections
import hashlib
import subprocess
import sys
import unittest

import comment_gate as gate
from test_comment_gate import ROOT

BASELINE = ROOT / ".github" / "comment-gate" / "width_baseline_admin.txt"
HEADER = "# test_comment_gate_admin.py: one digest per tracked C# line over the width; --record lowers it\n"


def tracked():
    def listed(*args):
        out = subprocess.run(
            ["git", "-C", str(ROOT), "ls-files", "-z", *args, "--", "*.cs"],
            capture_output=True,
            check=True).stdout
        return {p for p in out.decode("utf-8").split("\0") if p}
    # A tracked file the tree no longer holds is not shipped, as the payload's whole-tree case reads it.
    return sorted(listed() - listed("--deleted"))


def read(path):
    return (ROOT / path).read_bytes().decode("utf-8-sig")


def digest(line):
    return hashlib.sha256(line.strip().encode("utf-8")).hexdigest()[:16]


def wide(path, text):
    """Each line of one file the gate would find over the width were every line added, as (number, digest)."""
    lines = text.split("\n")
    every = set(range(1, len(lines) + 1))
    return [(n, digest(lines[n - 1])) for _, n, message in gate.judge(path, text, every) if "columns" in message]


def measure(paths, reader=read):
    return [(path, n, d) for path in paths for n, d in wide(path, reader(path))]


def recorded():
    lines = BASELINE.read_text(encoding="utf-8").splitlines()
    return collections.Counter(line for line in lines if line and not line.startswith("#"))


def excess(found, baseline):
    """Each wide line beyond what the record holds of its text, as `path:line`."""
    left = collections.Counter(baseline)
    over = []
    for path, n, d in found:
        if left[d]:
            left[d] -= 1
        else:
            over.append(f"{path}:{n}")
    return over


def lowered(found, baseline):
    """The record cut to what the tree still holds, or the lines it would have to add, refused."""
    over = excess(found, baseline)
    if over:
        raise ValueError(over)
    return collections.Counter(d for _, _, d in found)


class TheShippedCSharp(unittest.TestCase):
    def test_no_tracked_csharp_line_runs_past_the_width_unrecorded(self):
        paths = tracked()
        self.assertGreater(len(paths), 100)
        self.assertEqual(
            excess(measure(paths), recorded()),
            [],
            f"wrap each line to {gate.WIDTH_LIMIT} columns; the record never takes a new one")

    def test_a_line_past_the_width_in_a_tracked_file_fails_the_tree(self):
        # The case above passes on an empty list, so it is worth only as much as the measurement that builds it: one
        # wide line put into a real tracked file, in memory, has to be the one line it names.
        paths = tracked()
        target = paths[0]

        def grown(path):
            text = read(path)
            return "// " + "x" * gate.WIDTH_LIMIT + "\n" + text if path == target else text

        self.assertEqual(excess(measure(paths, grown), recorded()), [f"{target}:1"])

    def test_the_width_is_counted_from_one_past_the_limit(self):
        fits, over = "x" * (gate.WIDTH_LIMIT - 7), "x" * (gate.WIDTH_LIMIT - 6)
        text = f"class C\n{{\n    // {fits}\n    // {over}\n}}\n"
        self.assertEqual([n for n, _ in wide("src/C.cs", text)], [4])

    def test_a_recorded_line_passes_wherever_it_moves_and_only_as_often_as_recorded(self):
        line = "    // " + "x" * gate.WIDTH_LIMIT
        baseline = collections.Counter([digest(line)])
        self.assertEqual(excess([("b/Renamed.cs", 9, digest(line))], baseline), [])
        self.assertEqual(excess([("a.cs", 3, digest(line)), ("a.cs", 4, digest(line))], baseline), ["a.cs:4"])
        self.assertEqual(excess([("a.cs", 3, digest(line + "y"))], baseline), ["a.cs:3"])

    def test_record_drops_what_the_tree_lost_and_never_adds(self):
        kept, lost, new = digest("kept"), digest("lost"), digest("new")
        self.assertEqual(lowered([("a.cs", 1, kept)], collections.Counter([kept, lost])), collections.Counter([kept]))
        with self.assertRaises(ValueError) as raised:
            lowered([("a.cs", 1, kept), ("a.cs", 2, new)], collections.Counter([kept]))
        self.assertEqual(raised.exception.args[0], ["a.cs:2"])


def record():
    try:
        lower = lowered(measure(tracked()), recorded())
    except ValueError as over:
        print("not recorded: wrap " + ", ".join(over.args[0]), file=sys.stderr)
        return 1
    BASELINE.write_text(HEADER + "".join(f"{d}\n" for d in sorted(lower.elements())), encoding="utf-8", newline="\n")
    return 0


if __name__ == "__main__":
    if sys.argv[1:] == ["--record"]:
        sys.exit(record())
    unittest.main()
