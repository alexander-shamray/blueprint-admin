#!/usr/bin/env python3
"""A pull request's diff must sit inside the class and the touch set it declares, leave no ignored path behind,
and touch no path the owner holds.

What it reads and judges, and how to run it, is `README.md`'s, beside this file."""

from __future__ import annotations

import argparse
import html
import json
import os
import re
import subprocess
import sys
import unicodedata
from collections.abc import Callable
from dataclasses import dataclass
from pathlib import Path

DEFAULT_MAP = Path(__file__).resolve().parent / "classes.yml"
POLICY_NAME = "policy.yml"

CLASSES = "ABCDE"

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
# A list item, block quote or HTML block start, after which GitHub can end a fence sooner than a line reader does.
_CONTAINER = re.compile(r"^ {0,3}([-+*]|[0-9]{1,9}[.)])([ \t]|$)|^ {0,3}[<>]")
# What may stand before a row's label, in any spelling GitHub could render as either row: indentation, block quote
# and list markers, and the leading pipe. `_rowish` reads the label after it.
_ROW_LEAD = re.compile(r"^\s*(?:(?:>|[-+*]|[0-9]{1,9}[.)])\s*)*\|?")
# Markup the page does not show as the label's letters: comments, tags, and a link's or image's destination.
_LABEL_MARKUP = re.compile(r"<!--.*?-->|<(?:\"[^\"]*\"|'[^']*'|[^'\">])*>|\]\([^)]*\)|\]\[[^\]]*\]", re.DOTALL)
# A URI or email autolink, whose text the page shows where a tag shows none.
_AUTOLINK = re.compile(r"<([A-Za-z][A-Za-z0-9+.-]{1,31}:[^\s<>]*|[^\s<>@]+@[^\s<>@]+)>")
# Letters that draw as nothing, and ASCII letters and digits that draw as another: a label's skeleton folds both.
_INVISIBLE = frozenset("ᅟᅠ⠀ㅤﾠ")
_SKELETON = str.maketrans("1i0", "llo")
_LABELS = ("class", "touchset")
# Cyrillic and Greek letters, stripped of their marks and case folded (`_fold`): those that draw as one label
# letter, upright or italic, read as that letter, and those that draw as none, upright or italic and in the Serbian
# and Macedonian italic forms too, as no letter. Every other letter, of these scripts (σ, which NFKC and case
# folding make of the lunate sigma, ц, и, й, л, у, г, п, δ, θ, λ, μ and ν among them) or of any other, still counts
# as a look-alike of any, failing closed.
_CONFUSABLE = {
    "с": "c",
    "ӏ": "l",
    "і": "l",
    "а": "a",
    "ѕ": "s",
    "т": "t",
    "о": "o",
    "һ": "h",
    "н": "h",
    "е": "e",
    "ι": "l",
    "α": "a",
    "τ": "t",
    "ο": "o",
    "υ": "u",
    "η": "h",
    "ε": "e"}
_DRAWS_AS_NONE = frozenset("бвджзкмрфхчшщъыьюя" "βγζκξπρφχψω")
_COVERED = ("CYRILLIC ", "GREEK ")
# Any fence-like run, info string or not: after an open HTML comment it is refused, not read.
_FENCE_LINE = re.compile(r"^ {0,3}(`{3,}|~{3,})")
# What CommonMark passes through as raw HTML and GitHub never shows: a comment, which `-->` ends, and a processing
# instruction, declaration or CDATA section, which the HTML parser drops up to the first `>`.
_HIDING_OPENER = re.compile(r"<!--|<\?|<!\[CDATA\[|<![A-Za-z]")
# An HTML block start other than a comment, whose own refusal is `_opens_comment`'s: an element, a closing tag, a
# processing instruction, a CDATA section or a declaration. As an open comment is, it is never closed here: GitHub
# folds or drops the markdown a `<details>` or `<script>` holds, past blank lines, and where it ends turns on
# nesting, quoted attributes and inline context a line reader cannot see. An autolink, whose name holds a `:` or `@`
# before any space, starts none; an inline tag opening a line of prose is still counted, as GitHub may.
_HTML_START = re.compile(r"^ {0,3}<(?:(?![^\s<>]*[:@])[A-Za-z]|[/?]|![A-Za-z\[])")
# A tag opened anywhere on a line, judged by `_opens_element`: its name ends at a blank, `/`, `>` or the line's end,
# so an autolink such as `<https://x>` is none. An HTML element may hide the lines after it unless it is void or
# known to show what it holds; a name HTML lacks, as in `IOptions<T>`, is dropped by GitHub and its text kept.
_TAG_OPEN = re.compile(r"<([A-Za-z][A-Za-z0-9-]*)(?=[ \t/>]|$)")
_HTML_ELEMENTS = frozenset(
    "a abbr acronym address applet area article aside audio b base basefont bdi bdo bgsound big blink blockquote "
    "body br button canvas caption center cite code col colgroup data datalist dd del details dfn dialog dir div dl "
    "dt em embed fieldset figcaption figure font footer form frame frameset h1 h2 h3 h4 h5 h6 head header hgroup hr "
    "html i iframe image img input ins isindex kbd keygen label legend li link listing main map mark marquee math "
    "menu menuitem meta meter multicol nav nextid nobr noembed noframes noscript object ol optgroup option output p "
    "param picture plaintext pre progress q rb rp rt rtc ruby s samp script search section select slot small source "
    "spacer span strike strong style sub summary sup svg table tbody td template textarea tfoot th thead time title "
    "tr track tt u ul var video wbr xmp".split())
_VOID = frozenset("area base br col embed hr img input keygen link meta param source track wbr".split())
# Elements a browser shows the content of. `rp` is not one: a browser that supports ruby hides it.
_SHOWING = frozenset(
    "a abbr address article aside b bdi bdo big blockquote caption center cite code dd del dfn div dl dt em "
    "figcaption figure footer h1 h2 h3 h4 h5 h6 header hgroup i ins kbd li main mark nav ol p picture pre q rb rt "
    "rtc ruby s samp section small span strike strong sub summary sup table tbody td tfoot th thead time tr tt u ul "
    "var".split())
_HIDING_ATTRIBUTE = re.compile(r"[\s\"'](?:hidden|style)(?=[\s=/>]|$)", re.IGNORECASE)
# A link reference definition's mark. Its label, destination and title may each run across lines, and it may sit in
# a container, so any line holding the mark outside a fence counts as one, never closed here.
_REFERENCE = "]:"
_MAP_CLASS = re.compile(r"^([A-E]):\s*$")
_MAP_ITEM = re.compile(r"^  - '([^']+)'\s*$")
_POLICY_ADE = re.compile(r"^admit_ade: (true|false)\s*$")
_POLICY_OWNER = re.compile(r"^owner_only:\s*$")
_POLICY_ITEM = re.compile(r"^  '([^']+)': '((?:[^']|'')+)'\s*$")
# Class D's, outside class E's fence: a harness sync writes them, and once one has, `harness-drift` refuses any other
# change to them.
HARNESS_PIN = (".github/duplication-gate/package.json", ".github/duplication-gate/package-lock.json")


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
# the policy
# --------------------------------------------------------------------------

@dataclass(frozen=True)
class Policy:
    """What `policy.yml` holds: whether `A+D+E` is a class, and the owner's paths, case-folded, each with why."""

    admit_ade: bool
    owner_only: dict[str, str]

    def owners(self, path: str) -> str | None:
        """Why `path` is the owner's, or None. A listed path is held at the root and below any directory."""
        folded = "/" + path.lower()
        return next((why for held, why in self.owner_only.items() if folded.endswith("/" + held)), None)


def read_policy(text: str) -> Policy:
    """The policy, from the one shape `policy.yml` may take, which `pr-locality.sh` reads by the same grammar.

    Both keys are required here, though the helper reads a missing one as a target that has none: a gate whose
    owner's list went missing would pass every path the list exists to refuse."""
    admit: bool | None = None
    owner: dict[str, str] | None = None
    in_owner = False
    for number, raw in enumerate(text.splitlines(), start=1):
        line = raw.rstrip()
        if not line.strip() or line.lstrip().startswith("#"):
            continue
        ade = _POLICY_ADE.match(line)
        if ade:
            if admit is not None:
                raise InputRefused("policy.yml sets admit_ade twice")
            admit, in_owner = ade.group(1) == "true", False
            continue
        if _POLICY_OWNER.match(line):
            if owner is not None:
                raise InputRefused("policy.yml lists owner_only twice")
            owner, in_owner = {}, True
            continue
        item = _POLICY_ITEM.match(line)
        if not item or not in_owner or owner is None:
            raise InputRefused(f"policy.yml has a line outside its grammar (line {number})")
        path, segments = item.group(1), item.group(1).split("/")
        if not _PLAIN_PATH.match(path) or any(segment in ("", ".", "..") for segment in segments):
            raise InputRefused(f"policy.yml has an owner_only path that is not a plain path (line {number})")
        if path.lower() in owner:
            raise InputRefused(f"policy.yml names an owner_only path twice (line {number})")
        owner[path.lower()] = item.group(2).replace("''", "'")
    if admit is None:
        raise InputRefused("policy.yml does not set admit_ade")
    if not owner:
        raise InputRefused("policy.yml names no owner_only path")
    return Policy(admit, owner)


# --------------------------------------------------------------------------
# the rows
# --------------------------------------------------------------------------

def read_rows(body: str, *, admit_ade: bool) -> tuple[list[str], list[str]]:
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
    return _read_class(class_rows[0], admit_ade), _read_touch_set(touch_rows[0])


def _unfenced(body: str) -> list[str]:
    """The body's lines outside fenced code blocks, where a row is an example; a line ends on a newline alone, as in
    pr-locality.sh. Refused, since GitHub may show or hide what a line reader reads: a lone CR, a fenced row after a
    list, block quote or HTML block, a row or fence line after an open comment (`_opens_comment`), and outside a fence
    a row after an HTML block start or a tag left open (`_opens_element`), after a link reference definition, after
    a contained fence a less-indented line may have ended, or in a spelling the row patterns do not read (`_rowish`)."""
    body = body.replace("\r\n", "\n")
    if "\r" in body:
        raise InputRefused("the body carries a carriage return that is not part of a CRLF line ending")
    lines: list[str] = []
    fence = ""
    indent = 0
    after_container = contained = comment = html = reference = reopened = False
    for line in body.split("\n"):
        if comment:
            if _rowish(line) or _FENCE_LINE.match(line):
                raise InputRefused(
                    "a Class or Touch set row, or a fence line, sits after an HTML comment left open, "
                    "which GitHub may hide"
                )
            continue
        if fence:
            if contained and _rowish(line):
                raise InputRefused(
                    "a Class or Touch set row sits in a fenced block after a list, block quote or HTML block"
                )
            # GitHub may have ended a contained fence above this line, so what hides the lines after it here does
            # so as it would outside: a comment-like opener, an HTML block start and a tag left open.
            if contained and _opens_comment(line):
                comment = True
            html = html or (contained and (bool(_HTML_START.match(line)) or _opens_element(line)))
            # A line less indented than such a fence's opener may stand outside the container, which then ends there
            # and leaves the next fence line an opener; whether it does turns on the content indent, unseen here.
            reopened = reopened or (contained and bool(line.strip()) and len(line) - len(line.lstrip(" ")) < indent)
            closed = _FENCE_CLOSE.match(line)
            if closed and closed.group(1)[0] == fence[0] and len(closed.group(1)) >= len(fence):
                fence = ""
            continue
        if _CONTAINER.match(line):
            after_container = True
        if opened := _FENCE_OPEN.match(line):
            fence, contained, indent = opened.group(1), after_container, len(line) - len(line.lstrip(" "))
            continue
        html = html or bool(_HTML_START.match(line))
        reference = reference or _REFERENCE in line
        if _rowish(line):
            if html:
                raise InputRefused("a Class or Touch set row sits after an HTML block start, which GitHub may hide")
            if reference:
                raise InputRefused(
                    "a Class or Touch set row sits after a link reference definition, whose title GitHub may carry "
                    "past its line"
                )
            if reopened:
                raise InputRefused(
                    "a Class or Touch set row sits after a fence opened after a list, block quote or HTML block that "
                    "holds a line less indented than its opener, where GitHub may end the fence and open a new one"
                )
            if not (_CLASS_ROW.match(line) or _TOUCH_ROW.match(line)):
                raise InputRefused(
                    "a Class or Touch set row is indented, quoted, listed, marked up, in another case or in look-alike "
                    "letters, has no leading pipe or has a tab beside its label, which GitHub may still show as the "
                    "table"
                )
        comment = _opens_comment(line)
        # Past this line, a tag opened mid-line may hold the lines after it.
        html = html or _opens_element(line)
        lines.append(line)
    return lines


def _opens_comment(line: str) -> bool:
    """Whether one of the line's `_HIDING_OPENER` matches has no closer after it on the line.

    `-->` may reuse a comment opener's own `--`, so `<!-->` closes where it opens. Every opener is judged, not only
    the last, and none is ever closed on a later line, since whether a closer ends it there turns on context a line
    reader cannot see; a backtick is no code span here, so a quoted opener counts too."""
    return any(
        line.find("-->" if opener.group() == "<!--" else ">", opener.start() + 2) < 0
        for opener in _HIDING_OPENER.finditer(line))


def _opens_element(line: str) -> bool:
    """Whether a tag on the line may hold the lines after it on GitHub; like a block start it is never closed here.

    One whose `>` is not on the line outside quotes may carry a quoted attribute value past it, as inline raw HTML
    allows, and a hiding element, or one with a hiding attribute, with no `</name>` after it may stay open past the
    paragraph, as `<details>` can. A backtick is no code span here."""
    for tag in _TAG_OPEN.finditer(line):
        end = _tag_end(line, tag.end())
        if end < 0:
            return True
        name = tag.group(1).lower()
        if name in _VOID:
            continue
        # HTML ignores the slash of a non-void start tag, so `<details/>` opens one as `<details>` does.
        hiding = name in _HTML_ELEMENTS - _SHOWING or _HIDING_ATTRIBUTE.search(line, tag.end(), end + 1)
        if hiding and not _closed_after(line, end + 1, name):
            return True
    return False


def _tag_end(line: str, start: int) -> int:
    """The index of the `>` ending the tag whose name ends before `start`, outside quotes, or -1."""
    quote = ""
    for at in range(start, len(line)):
        if quote:
            quote = "" if line[at] == quote else quote
        elif line[at] in "\"'":
            quote = line[at]
        elif line[at] == ">":
            return at
    return -1


def _closed_after(line: str, start: int, name: str) -> bool:
    """Whether the element's own end tag `</name>` follows on the line, nested ones of its name counted, outside
    another tag's quotes and outside a comment, with no backtick, backslash or `](` before it."""
    closer = re.compile(rf"</{re.escape(name)}[ \t]*>", re.IGNORECASE)
    at, depth = start, 1
    while (at := line.find("<", at)) >= 0:
        if closer.match(line, at):
            # A code span, an escape or a link destination may make the closer text, which a line reader cannot tell.
            if any(mark in line[start:at] for mark in ("`", "\\", "](")):
                return False
            depth -= 1
            if depth == 0:
                return True
            at += 1
            continue
        if line.startswith("<!--", at):
            close = line.find("-->", at + 4)
            if close < 0:
                return False
            at = close + 3
            continue
        tag = _TAG_OPEN.match(line, at)
        if tag:
            end = _tag_end(line, tag.end())
            if end < 0:
                return False
            depth += tag.group(1).lower() == name
            at = end + 1
            continue
        at += 1
    return False


def _rowish(line: str) -> bool:
    """Whether GitHub could render the line as a Class or Touch set row, in any spelling.

    The label is read as its skeleton: references decoded, markup dropped, forms folded, case ignored, letters and
    digits alone kept, invisible ones dropped, look-alike ASCII folded, and other letters read by `_draws_as`."""
    rest = line[_ROW_LEAD.match(line).end():]
    # Which pipe ends the cell turns on backslash escapes, so the label before each one is judged.
    return any(_looks_like_a_label(rest[:at]) for at, char in enumerate(rest) if char == "|")


def _looks_like_a_label(text: str) -> bool:
    # Markup is dropped as the page drops it, but `<Class:>` is an autolink the page shows as its text, and a
    # reference may spell markup or be one, so the label is judged with markup kept, and with markup dropped from
    # the decoded text and from the raw text, that last read as it is and decoded, each with autolinks dropped and
    # read as their text.
    unescaped = html.unescape(text)
    decoded = [_LABEL_MARKUP.sub("", form) for form in (unescaped, _AUTOLINK.sub(r"\1", unescaped))]
    raw = [_LABEL_MARKUP.sub("", form) for form in (text, _AUTOLINK.sub(r"\1", text))]
    return any(map(_is_a_label, (unescaped, *decoded, *raw, *map(html.unescape, raw))))


def _is_a_label(text: str) -> bool:
    label = "".join(map(_fold, unicodedata.normalize("NFKC", text)))
    label = "".join(c for c in label if c.isalnum() and c not in _INVISIBLE).translate(_SKELETON)
    return any(len(label) == len(want) and all(map(_draws_as, label, want)) for want in _LABELS)


def _fold(char: str) -> str:
    # A mark draws no letter of its own, and a covered letter is folded from its base, so neither a ypogegrammeni,
    # which case folding makes an ι, nor a Greek letter whose fold is two letters lengthens the label.
    if unicodedata.combining(char):
        return ""
    if unicodedata.name(char, "").startswith(_COVERED):
        return unicodedata.normalize("NFD", char)[0].casefold()
    return char.casefold()


def _draws_as(letter: str, want: str) -> bool:
    if letter.isascii():
        return letter == want
    if not unicodedata.name(letter, "").startswith(_COVERED):
        return True
    if letter in _CONFUSABLE:
        return _CONFUSABLE[letter] == want
    return letter not in _DRAWS_AS_NONE


def _cell(rest: str, row: str) -> str:
    # The text between the second `|` and the closing one, and one cell only.
    if not rest.rstrip().endswith("|"):
        raise InputRefused(f"the {row} row is not one cell")
    cell = rest.rstrip()[:-1].strip()
    if "|" in cell:
        raise InputRefused(f"the {row} row is not one cell")
    return cell


def _read_class(rest: str, admit_ade: bool) -> list[str]:
    cell = _cell(rest, "Class")
    if not re.fullmatch(r"[A-E](\+[A-E])?", cell) and not (admit_ade and cell == "A+D+E"):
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


def check(payload: dict, class_map: dict[str, list[str]], policy: Policy) -> list[str]:
    """Every problem with the diff against both sets; empty when it passes."""
    if not isinstance(payload.get("body"), str):
        raise InputRefused("the payload carries no `body`")
    if not isinstance(payload.get("files"), list):
        raise InputRefused("the payload carries no `files` list")
    members, declared = read_rows(payload["body"], admit_ade=policy.admit_ade)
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
    # Class E's set, HARNESS_PIN aside, is a fence as well as a reach: A, B and C reach the trees
    # that hold the project files and the SPA's manifest, lockfile and .npmrc.
    # Case-folded as the owner's paths are, since NuGet and npm on a Windows checkout
    # read `NuGet.Config` or `.NPMRC` as the file the map names.
    dependency = [matcher(token.lower()) for token in class_map["E"]]
    label = "+".join(members)
    problems = []
    for path in paths:
        if why := policy.owners(path):
            problems.append(f"`{path}` is the owner's, and no class admits it: {why}. Leave it out")
            continue
        in_e = path not in HARNESS_PIN and any(match(path.lower()) for match in dependency)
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
                f"once the pull request is open the Touch set row only grows, for a fix the pull request needs in a "
                f"file its class admits, the token appended with its reason as `{path}` (added: why); otherwise "
                f"narrow the diff or file the change this path needs"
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
        top = subprocess.run(
            ["git", "-C", str(root), "rev-parse", "--show-toplevel"],
            capture_output=True,
            encoding="utf-8",
            check=True).stdout.strip()
        result = subprocess.run(
            [
                "git",
                "-c",
                "core.ignorecase=true",
                "-c",
                f"core.excludesFile={os.devnull}",
                "check-ignore",
                "--no-index",
                "--stdin",
                "-z"],
            cwd=top,
            input="\0".join(paths) + "\0",
            capture_output=True,
            encoding="utf-8")
    except (OSError, subprocess.CalledProcessError) as error:
        raise InputRefused(f"git could not say which changed paths the tree ignores: {error}") from error
    # Exit 1 is git's "none of them"; anything above it is git failing to answer.
    if result.returncode not in (0, 1):
        raise InputRefused(f"git check-ignore failed: {result.stderr.strip()}")
    return {path for path in result.stdout.split("\0") if path}


def check_ignored(payload: dict, root: Path, policy: Policy) -> list[str]:
    """Every path the diff leaves in the tree that the ignore rules match case-folded; empty when there is none.

    An owner's path is left to `check`, whose refusal un-ignoring does not lift."""
    asked = [path for path in arriving(payload["files"]) if not policy.owners(path)]
    excluded = ignored_paths(asked, root)
    return [
        f"`{path}` matches this checkout's ignore rules read case-folded, as a Windows checkout reads them; "
        f"leave it out, or un-ignore it in .gitignore in the same pull request"
        for path in sorted(excluded)
    ]


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument(
        "payload",
        nargs="?",
        type=argparse.FileType(encoding="utf-8"),
        default=sys.stdin,
        help="JSON with `number`, `body` and `files`; stdin by default")
    parser.add_argument(
        "--map",
        type=Path,
        default=DEFAULT_MAP,
        help="the class -> tree-set map, read with the policy.yml beside it; classes.yml beside "
             "this file by default")
    parser.add_argument(
        "--root",
        type=Path,
        default=Path.cwd(),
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
        policy = read_policy((args.map.parent / POLICY_NAME).read_text(encoding="utf-8"))
        problems = check(payload, class_map, policy)
        problems += check_ignored(payload, args.root, policy)
    except InputRefused as refusal:
        print(f"locality-gate: refused: {refusal}", file=sys.stderr)
        return 2
    except OSError as error:
        print(f"locality-gate: cannot read the map or the policy: {error}", file=sys.stderr)
        return 2

    number = payload.get("number", "?")
    if problems:
        print(f"locality-gate: {len(problems)} problem(s) with where PR #{number}'s diff lands:\n", file=sys.stderr)
        for problem in problems:
            print(f"  - {problem}", file=sys.stderr)
        return 1

    members, _ = read_rows(payload["body"], admit_ade=policy.admit_ade)
    print(
        f"locality-gate: every changed path in PR #{number} is inside class {'+'.join(members)}'s "
        f"tree set and inside the declared touch set."
    )
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
