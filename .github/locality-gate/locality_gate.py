#!/usr/bin/env python3
"""A pull request's diff must sit inside the class and the touch set it declares, leave no ignored path behind,
and touch no path the owner holds.

What it reads and judges, and how to run it, is `README.md`'s, beside this file."""

from __future__ import annotations

import argparse
import json
import os
import re
import subprocess
import sys
from collections.abc import Callable
from pathlib import Path

DEFAULT_MAP = Path(__file__).resolve().parent / "classes.yml"

CLASSES = "ABCDE"

# Paths no class admits, each with why, compared case-folded because the
# Windows checkouts that read them open `.MCP.json` as `.mcp.json`. The
# ignored-path check reads the pull request's own .gitignore, which the same
# pull request can edit; this list is code, so the base copy CI runs holds it.
OWNER_ONLY = {
    ".mcp.json": "Claude Code approves its MCP servers by name, so a branch that changes it runs its own "
                 "command under the existing approval (#797); the owner lands it by a pull request that "
                 "first changes this gate",
    ".claude/settings.local.json": "Claude Code loads it as the checkout's own settings, so a tracked copy "
                                   "reaches every clone and fork with grants and hooks no settings render "
                                   "controls (#799); it is never tracked",
}

# A touch-set token: path, glob characters, and the two extra characters
# git permits in a name (`@`, `+`). Same set pr-locality.sh admits.
_TOKEN = re.compile(r"^[A-Za-z0-9_./*?{},()@+-]+$")
# A changed path, as the diff names it. Narrower than a token by every
# glob character; the same set pr-locality.sh admits.
_PLAIN_PATH = re.compile(r"^[A-Za-z0-9_./@+()-]+$")
# A widened token's reason, the form `/pr` prescribes: a backticked token, a
# space and one parenthesis holding no backtick and no nested parenthesis.
# The pattern is pr-locality.sh's, and the reason is dropped unread.
_REASONED = re.compile(r"(`[^`]+`)[ \t\n\r\f\v]+\([^`()]*\)")
_REASON_OPENED = re.compile(r"`[^`]+`[ \t\n\r\f\v]+\(.*", re.DOTALL)

_CLASS_ROW = re.compile(r"^\| *Class *\|(.*)$")
_TOUCH_ROW = re.compile(r"^\| *Touch set *\|(.*)$")
# CommonMark: a backtick opener's info string holds no backtick, and a closer is the fence alone.
_FENCE_OPEN = re.compile(r"^ {0,3}(`{3,}(?=[^`]*$)|~{3,})")
_FENCE_CLOSE = re.compile(r"^ {0,3}(`{3,}|~{3,})[ \t]*$")
# A list item, block quote or HTML block start, after which GitHub can end a fence sooner than a line reader does,
# and a row in any spelling GitHub could render once the fence ends: indented, or without its leading pipe.
_CONTAINER = re.compile(r"^ {0,3}([-+*]|[0-9]{1,9}[.)])([ \t]|$)|^ {0,3}[<>]")
_ROWISH = re.compile(r"^[ \t]*\|?[ \t]*(Class|Touch set)[ \t]*\|")
# Any fence-like run, info string or not: after an open HTML comment it is refused, not read.
_FENCE_LINE = re.compile(r"^ {0,3}(`{3,}|~{3,})")
# An HTML block start other than a comment, whose own refusal is `_opens_comment`'s: an element, a closing tag, a
# processing instruction, a CDATA section or a declaration. As an open comment is, it is never closed here: GitHub
# folds or drops the markdown a `<details>` or `<script>` holds, past blank lines, and where it ends turns on
# nesting, quoted attributes and inline context a line reader cannot see. An autolink, whose name holds a `:` or `@`
# before any space, starts none; an inline tag opening a line of prose is still counted, as GitHub may.
_HTML_START = re.compile(r"^ {0,3}<(?:(?![^\s<>]*[:@])[A-Za-z]|[/?]|![A-Za-z\[])")
_MAP_CLASS = re.compile(r"^([A-E]):\s*$")
_MAP_ITEM = re.compile(r"^  - '([^']+)'\s*$")


class InputRefused(Exception):
    """The input is not something this gate can judge, and says why."""


# --------------------------------------------------------------------------
# the map
# --------------------------------------------------------------------------

def read_map(text: str) -> dict[str, list[str]]:
    """The class -> tokens map, from the one shape `classes.yml` may take."""
    found: dict[str, list[str]] = {}
    current: str | None = None
    for number, raw in enumerate(text.splitlines(), start=1):
        line = raw.rstrip()
        if not line.strip() or line.lstrip().startswith("#"):
            continue
        klass = _MAP_CLASS.match(line)
        if klass:
            name = klass.group(1)
            if name in found:
                raise InputRefused(f"classes.yml names class {name} twice (line {number})")
            found[name] = []
            current = name
            continue
        item = _MAP_ITEM.match(line)
        if item and current is not None:
            token = _normalise_token(item.group(1), where=f"classes.yml line {number}")
            found[current].append(token)
            continue
        raise InputRefused(
            f"classes.yml line {number} is outside the map's grammar: a class line is "
            f"`A:` to `E:`, an item line is two spaces, a dash, a space and one "
            f"single-quoted path token, and anything else is a comment"
        )
    for name in CLASSES:
        if name not in found:
            raise InputRefused(f"classes.yml has no entry for class {name}")
        if not found[name]:
            raise InputRefused(f"classes.yml class {name} has no items")
    return found


# --------------------------------------------------------------------------
# the rows
# --------------------------------------------------------------------------

def read_rows(body: str) -> tuple[list[str], list[str]]:
    """The class members and the touch-set tokens the body declares.

    Exactly one row of each. The refusal messages name the row and never its
    content, for the reason README.md beside this file gives.
    """
    lines = _unfenced(body)
    class_rows = [m.group(1) for m in map(_CLASS_ROW.match, lines) if m]
    touch_rows = [m.group(1) for m in map(_TOUCH_ROW.match, lines) if m]
    if len(class_rows) > 1:
        raise InputRefused("the body carries more than one `| Class |` row")
    if len(touch_rows) > 1:
        raise InputRefused("the body carries more than one `| Touch set |` row")
    if not class_rows:
        raise InputRefused(
            "the body carries no `| Class |` row; docs/change-locality.md section 5 asks "
            "the PR body to name the class and the touch set"
        )
    if not touch_rows:
        raise InputRefused(
            "the body carries no `| Touch set |` row; docs/change-locality.md section 5 asks "
            "the PR body to name the class and the touch set"
        )
    return _read_class(class_rows[0]), _read_touch_set(touch_rows[0])


def _unfenced(body: str) -> list[str]:
    """The body's lines outside fenced code blocks, where a row is an example; a line ends on a newline alone, as in
    pr-locality.sh. Refused, since GitHub may show or hide what a line reader reads: a lone CR, a fenced row after a
    list, block quote or HTML block, a row or fence line after an open comment (`_opens_comment`), and outside a fence
    a row after an HTML block start or one the row patterns do not read. Not every hiding form is seen: a tag opened
    mid-line, a link reference definition's open title and a decoy row the patterns never match still pass."""
    body = body.replace("\r\n", "\n")
    if "\r" in body:
        raise InputRefused("the body carries a carriage return that is not part of a CRLF line ending")
    lines: list[str] = []
    fence = ""
    after_container = contained = comment = html = False
    for line in body.split("\n"):
        if comment:
            if _ROWISH.match(line) or _FENCE_LINE.match(line):
                raise InputRefused(
                    "a Class or Touch set row, or a fence line, sits after an HTML comment left open, "
                    "which GitHub may hide"
                )
            continue
        if fence:
            if contained and _ROWISH.match(line):
                raise InputRefused(
                    "a Class or Touch set row sits in a fenced block after a list, block quote or HTML block"
                )
            if contained and _opens_comment(line):
                comment = True
            # GitHub may have ended a contained fence above this line, so an HTML block start here is one too.
            html = html or (contained and bool(_HTML_START.match(line)))
            closed = _FENCE_CLOSE.match(line)
            if closed and closed.group(1)[0] == fence[0] and len(closed.group(1)) >= len(fence):
                fence = ""
            continue
        if _CONTAINER.match(line):
            after_container = True
        if opened := _FENCE_OPEN.match(line):
            fence = opened.group(1)
            contained = after_container
            continue
        html = html or bool(_HTML_START.match(line))
        if _ROWISH.match(line):
            if html:
                raise InputRefused("a Class or Touch set row sits after an HTML block start, which GitHub may hide")
            if not (_CLASS_ROW.match(line) or _TOUCH_ROW.match(line)):
                raise InputRefused(
                    "a Class or Touch set row is indented, has no leading pipe or has a tab beside its label, "
                    "which GitHub may still show as the table"
                )
        comment = _opens_comment(line)
        lines.append(line)
    return lines


def _opens_comment(line: str) -> bool:
    # A `<!--` with no `-->` after its last one on the line leaves a comment open, and the `-->` may reuse the
    # opener's own `--`, so `<!-->` and `<!--->` close where they open. An open one is never closed here, since
    # whether a later `-->` ends it turns on context a line reader cannot see, and a backtick is no code span: a
    # quoted `<!--` opens one too.
    return "<!--" in line and "-->" not in "--" + line.rsplit("<!--", 1)[1]


def _cell(rest: str, row: str) -> str:
    # The text between the second `|` and the closing one, and one cell only.
    if not rest.rstrip().endswith("|"):
        raise InputRefused(f"the {row} row is not one cell")
    cell = rest.rstrip()[:-1].strip()
    if "|" in cell:
        raise InputRefused(f"the {row} row is not one cell")
    return cell


def _read_class(rest: str) -> list[str]:
    cell = _cell(rest, "Class")
    if not re.fullmatch(r"[A-E](\+[A-E])?", cell):
        raise InputRefused("the Class row is not a class: one letter A-E, or two distinct letters joined by `+`")
    members = cell.split("+")
    if len(set(members)) != len(members):
        raise InputRefused("the Class row repeats a class")
    return members


def _read_touch_set(rest: str) -> list[str]:
    cell = _cell(rest, "Touch set")
    if not cell:
        raise InputRefused("the Touch set row is empty")
    tokens = []
    for item in _split_outside_braces(cell):
        token = item.strip(" ")
        reasoned = _REASONED.fullmatch(token)
        if reasoned:
            token = reasoned.group(1)
        elif _REASON_OPENED.fullmatch(token):
            # Named as a reason, not as the backtick it would otherwise read as.
            raise InputRefused("the Touch set row has a reason outside its grammar")
        if token.startswith("`") and token.endswith("`") and len(token) >= 2:
            token = token[1:-1]
        elif "`" in token:
            raise InputRefused(
                "the Touch set row has an item that is not one path: an "
                "unbalanced backtick, or text beside a path that is not a reason. "
                + TOUCH_SET_HINT
            )
        tokens.append(_normalise_token(token, where="the Touch set row"))
    return tokens


def _split_outside_braces(cell: str) -> list[str]:
    # A `(` outside backticks and after whitespace opens a reason, whose
    # commas and braces are its own; pr-locality.sh splits the same way.
    items, current, depth = [], "", 0
    in_backticks, reason_depth, previous = False, 0, ""
    for character in cell:
        if reason_depth:
            if character == "(":
                reason_depth += 1
            elif character == ")":
                reason_depth -= 1
            current += character
            previous = character
            continue
        if character == "`":
            in_backticks = not in_backticks
        elif character == "(" and not in_backticks and previous and previous in " \t\n\r\f\v":
            reason_depth = 1
        elif character == "{":
            depth += 1
        elif character == "}":
            depth -= 1
            if depth < 0:
                raise InputRefused("the Touch set row has an unbalanced brace")
        elif character == "," and depth == 0:
            items.append(current)
            current, previous = "", ""
            continue
        current += character
        previous = character
    if reason_depth:
        raise InputRefused("the Touch set row has an unbalanced parenthesis")
    if depth != 0:
        raise InputRefused("the Touch set row has an unbalanced brace")
    items.append(current)
    return items


# Where a widened token's reason goes (docs/change-locality.md section 3).
# Said by the backtick and not-a-path-list refusals of the Touch set row,
# which a reason out of form reaches; a `|` meets the cell refusal first, and
# an unbalanced `{`/`}` outside a reason's parenthesis the brace refusal,
# and those name their own fault.
TOUCH_SET_HINT = (
    "a widened token takes its reason after its closing backtick, as `docs/x.md` (added: why), "
    "and a reason outside that form goes in a sentence below the table"
)


def _normalise_token(token: str, *, where: str) -> str:
    """One path-or-glob token, checked and with a trailing slash dropped."""
    # fullmatch, because `$` matches before a final newline and a token
    # ending in one would pass as its newline-free spelling.
    if not _TOKEN.fullmatch(token) or not re.search(r"[/.]", token):
        hint = ("; " + TOUCH_SET_HINT) if where == "the Touch set row" else ""
        raise InputRefused(f"{where} is not a path list{hint}")
    # Braces are walked, not counted. A count accepts `docs/}a{` and, worse,
    # `docs/a,docs/b` — a comma outside any brace, which the touch-set row
    # can never carry because it is split on that comma first, but which a
    # single-quoted map item hands straight here. `matcher()` turns that
    # comma into an ungrouped `|`, and `^docs/a|docs/b(/.*)?$` matches
    # `docs/admin` — a malformed map silently widening a class rather than
    # being refused.
    depth = 0
    for character in token:
        if character == "{":
            depth += 1
        elif character == "}":
            depth -= 1
            if depth < 0:
                raise InputRefused(f"{where} has an unbalanced brace")
        elif character == "," and depth == 0:
            raise InputRefused(f"{where} has a comma outside a brace alternation")
    if depth != 0:
        raise InputRefused(f"{where} has an unbalanced brace")
    # At most one trailing slash, as pr-locality.sh drops one with `${t%/}`:
    # `docs/` names the directory, and `docs//` keeps an empty segment for
    # the boundary check below to refuse. Stripping every slash would read
    # the malformed token as the whole tree.
    if token.endswith("/"):
        token = token[:-1]
    # A brace alternative is a segment start too: `{../outside,docs/x.md}`
    # expands to a path that leaves the checkout, so the boundary is judged
    # over the token with its braces dropped and its alternatives joined as
    # segments, where a leading `/`, a `./` and a `..` all show as segments.
    joined = token.replace("{", "").replace("}", "").replace(",", "/")
    if re.search(r"(^|/)(\.{1,2})?(/|$)", joined):
        raise InputRefused(f"{where} names a path outside the repository")
    return token


# --------------------------------------------------------------------------
# matching
# --------------------------------------------------------------------------

def matcher(token: str) -> Callable[[str], bool]:
    """The token as an anchored predicate over a repository-relative path.

    `**` crosses directories, `*` and `?` do not, braces are alternation, and
    a token also covers everything beneath the directory it names.
    """
    if token.endswith("/"):
        token = token[:-1]
    out = []
    index = 0
    while index < len(token):
        character = token[index]
        if token.startswith("**", index):
            out.append(".*")
            index += 2
            continue
        if character == "*":
            out.append("[^/]*")
        elif character == "?":
            out.append("[^/]")
        elif character == "{":
            out.append("(")
        elif character == "}":
            out.append(")")
        elif character == ",":
            out.append("|")
        else:
            out.append(re.escape(character))
        index += 1
    pattern = re.compile("^" + "".join(out) + "(/.*)?$")
    return lambda path: pattern.match(path) is not None


def _plain_path(entry: object) -> str:
    # fullmatch rather than match: `$` matches before a final newline, and
    # git permits a name ending in one, so `docs/x.md\n` would otherwise pass
    # as `docs/x.md` and be judged as the path it is not.
    if not isinstance(entry, str) or not _PLAIN_PATH.fullmatch(entry) or not re.search(r"[/.]", entry):
        raise InputRefused("a changed path is not a plain path, so the run is refused rather than judged short")
    if re.search(r"(^|/)(\.{1,2})?(/|$)", entry):
        raise InputRefused("a changed path is not a plain path, so the run is refused rather than judged short")
    return entry


# --------------------------------------------------------------------------
# the verdict
# --------------------------------------------------------------------------

def _names(entry: object) -> list[str]:
    """The paths one file entry names: a string is one path, and an object is
    the endpoint's own shape, where a rename carries the source as
    `previous_filename` beside the destination. Both ends are judged, because
    a move out of `src/` removes a code path whatever the destination is."""
    if isinstance(entry, str):
        return [entry]
    if isinstance(entry, dict) and isinstance(entry.get("filename"), str):
        previous = entry.get("previous_filename")
        return [entry["filename"]] + ([previous] if isinstance(previous, str) and previous else [])
    raise InputRefused("a changed path is not a plain path, so the run is refused rather than judged short")


def check(payload: dict, class_map: dict[str, list[str]]) -> list[str]:
    """Every problem with the diff against both sets; empty when it passes."""
    if not isinstance(payload.get("body"), str):
        raise InputRefused("the payload carries no `body`")
    if not isinstance(payload.get("files"), list):
        raise InputRefused("the payload carries no `files` list")
    members, declared = read_rows(payload["body"])
    entries = payload["files"]
    if not entries:
        raise InputRefused("the pull request has no changed files, which is an empty subject rather than a pass")
    # The files endpoint returns at most 3,000 entries however it is paginated,
    # so a longer pull request hands this gate a non-empty prefix that looks
    # exactly like a complete list. `changedFiles` is GitHub's own count of the
    # same list, and a list shorter than it is refused rather than judged. The
    # count is required, not optional: a payload without it is a workflow
    # that stopped sending it, and judging the list anyway is the fail-open
    # the field exists to close.
    expected = payload.get("changedFiles")
    if not isinstance(expected, int) or isinstance(expected, bool):
        raise InputRefused(
            "the payload carries no numeric `changedFiles`; without GitHub's own count a file list "
            "cannot be told from a prefix of one, so it is refused rather than judged"
        )
    if expected != len(entries):
        raise InputRefused(
            f"the file list carries {len(entries)} entries against the pull request's changedFiles "
            f"of {expected}; the files endpoint returns at most 3,000, so a shorter list is a prefix "
            f"and is refused rather than judged"
        )
    paths = [_plain_path(name) for entry in entries for name in _names(entry)]

    allowed = [matcher(token) for member in members for token in class_map[member]]
    own = [matcher(token) for token in declared]
    # Class E's set is a fence as well as a reach: A, B and C reach the trees
    # that hold the project files and the SPA's manifest, lockfile and .npmrc.
    # Case-folded as OWNER_ONLY is, since NuGet and npm on a Windows checkout
    # read `NuGet.Config` or `.NPMRC` as the file the map names.
    dependency = [matcher(token.lower()) for token in class_map["E"]]
    label = "+".join(members)
    problems = []
    for path in paths:
        if path.lower() in OWNER_ONLY:
            problems.append(f"`{path}` is the owner's, and no class admits it: {OWNER_ONLY[path.lower()]}. "
                            f"Leave it out")
            continue
        in_e = any(match(path.lower()) for match in dependency)
        if in_e and "E" not in members:
            problems.append(
                f"`{path}` is a dependency or registry file in class E's tree set in "
                f".github/locality-gate/classes.yml, and class {label} does not include E; "
                f"docs/change-locality.md section 3: the Class row is final once the pull request is open, so narrow "
                f"the diff or file the change, declaring E joined with the other class where both are needed"
            )
        elif not in_e and not any(match(path) for match in allowed):
            problems.append(
                f"`{path}` is outside class {label}'s tree set in .github/locality-gate/classes.yml; "
                f"docs/change-locality.md section 3: the class is wrong, and the Class row is final once the pull "
                f"request is open, so narrow the diff or file the change this path needs"
            )
        if not any(match(path) for match in own):
            problems.append(
                f"`{path}` is outside the declared touch set; docs/change-locality.md section 3: "
                f"the Touch set row is final once the pull request is open, so narrow the diff or file the change "
                f"this path needs"
            )
    return problems


# --------------------------------------------------------------------------
# the ignored paths
# --------------------------------------------------------------------------

def arriving(entries: list) -> list[str]:
    """The paths a diff leaves in the tree: every destination but a removal's."""
    paths = []
    for entry in entries:
        if isinstance(entry, dict) and entry.get("status") == "removed":
            continue
        paths.append(_names(entry)[0])
    return paths


def ignored_paths(paths: list[str], root: Path) -> set[str]:
    """Which of `paths` the ignore rules of the tree holding `root` exclude, asked of git.

    `--no-index` because a force-added file is tracked, which git otherwise never reports as ignored,
    case-folded because the Windows checkouts that read these files fold `.Claude/` to `.claude/`, and with
    no user excludes file, which is the developer's and not the tree's."""
    if not paths:
        return set()
    try:
        top = subprocess.run(["git", "-C", str(root), "rev-parse", "--show-toplevel"],
                             capture_output=True, encoding="utf-8", check=True).stdout.strip()
        result = subprocess.run(["git", "-c", "core.ignorecase=true", "-c", f"core.excludesFile={os.devnull}",
                                 "check-ignore", "--no-index", "--stdin", "-z"],
                                cwd=top,
                                input="\0".join(paths) + "\0", capture_output=True, encoding="utf-8")
    except (OSError, subprocess.CalledProcessError) as error:
        raise InputRefused(f"git could not say which changed paths the tree ignores: {error}") from error
    # Exit 1 is git's "none of them"; anything above it is git failing to answer.
    if result.returncode not in (0, 1):
        raise InputRefused(f"git check-ignore failed: {result.stderr.strip()}")
    return {path for path in result.stdout.split("\0") if path}


def check_ignored(payload: dict, root: Path) -> list[str]:
    """Every path the diff leaves in the tree that the ignore rules match case-folded; empty when there is none.

    An `OWNER_ONLY` path is left to `check`, whose refusal un-ignoring does not lift."""
    excluded = ignored_paths([path for path in arriving(payload["files"]) if path.lower() not in OWNER_ONLY], root)
    return [
        f"`{path}` matches this checkout's ignore rules read case-folded, as a Windows checkout reads them; "
        f"leave it out, or un-ignore it in .gitignore in the same pull request"
        for path in sorted(excluded)
    ]


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("payload", nargs="?", type=argparse.FileType(encoding="utf-8"), default=sys.stdin,
                        help="JSON with `number`, `body` and `files`; stdin by default")
    parser.add_argument("--map", type=Path, default=DEFAULT_MAP,
                        help="the class -> tree-set map; classes.yml beside this file by default")
    parser.add_argument("--root", type=Path, default=Path.cwd(),
                        help="a directory in the checkout whose .gitignore judges the diff; the current one by default")
    args = parser.parse_args(argv[1:])

    try:
        payload = json.load(args.payload)
    except json.JSONDecodeError as error:
        print(f"locality-gate: the input is not JSON: {error}", file=sys.stderr)
        return 2
    if not isinstance(payload, dict):
        print("locality-gate: the input is not a JSON object", file=sys.stderr)
        return 2

    try:
        class_map = read_map(args.map.read_text(encoding="utf-8"))
        problems = check(payload, class_map)
        problems += check_ignored(payload, args.root)
    except InputRefused as refusal:
        print(f"locality-gate: refused: {refusal}", file=sys.stderr)
        return 2
    except OSError as error:
        print(f"locality-gate: cannot read classes.yml: {error}", file=sys.stderr)
        return 2

    number = payload.get("number", "?")
    if problems:
        print(f"locality-gate: {len(problems)} problem(s) with where PR #{number}'s diff lands:\n", file=sys.stderr)
        for problem in problems:
            print(f"  - {problem}", file=sys.stderr)
        return 1

    members, _ = read_rows(payload["body"])
    print(
        f"locality-gate: every changed path in PR #{number} is inside class {'+'.join(members)}'s "
        f"tree set and inside the declared touch set."
    )
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
