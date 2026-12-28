#!/usr/bin/env python3
"""Negative cases: a defect the gate must find, an input it must refuse, or one it must pass.
The last blocks read what ships here: the map, the policy, the ignore rules, and gates.yml for a concurrency group no rerun shares.
    py -3.14 -m unittest discover -s .github/locality-gate
"""

from __future__ import annotations

import os
import re
import subprocess
import tempfile
import unittest
import unittest.mock
from pathlib import Path

import locality_gate
from locality_gate import (
    HARNESS_PIN,
    InputRefused,
    Policy,
    arriving,
    ignored_paths,
    matcher,
    read_map,
    read_policy,
)

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent

# The shipped policy, which is what every case but the policy's own is judged by.
POLICY_TEXT = (HERE / "policy.yml").read_text(encoding="utf-8")
POLICY = read_policy(POLICY_TEXT)


def read_rows(text: str) -> tuple[list[str], list[str]]:
    return locality_gate.read_rows(text, admit_ade=POLICY.admit_ade)


def check(data: dict, class_map: dict[str, list[str]]) -> list[str]:
    return locality_gate.check(data, class_map, POLICY)


def check_ignored(data: dict, root: Path) -> list[str]:
    return locality_gate.check_ignored(data, root, POLICY)


# A small map with the shape of the shipped one. Two classes are enough for
# every case below that is about the gate rather than about the map.
MAP = """\
# a comment
A:
  - 'src/Services/**'
  - 'tests/**'
D:
  - 'docs/**'
  - 'CLAUDE.md'
B:
  - 'src/BuildingBlocks/**'
C:
  - 'src/**'
E:
  - 'Directory.Packages.props'
  - '**/*.csproj'
"""


def body(class_cell: str | None = "A", touch_cell: str | None = "`src/Services/Catalog/**`") -> str:
    rows = ["| | |", "|---|---|"]
    if class_cell is not None:
        rows.append(f"| Class | {class_cell} |")
    if touch_cell is not None:
        rows.append(f"| Touch set | {touch_cell} |")
    rows.append("| Closes | nothing |")
    return "Some prose first.\n\n" + "\n".join(rows) + "\n\nMore prose after.\n"


def payload(files: list, **kwargs) -> dict:
    # `changedFiles` is GitHub's count of the same list and the gate requires
    # it, so the helper supplies a matching one; a test about the count sets
    # its own afterwards.
    return {"number": 999, "body": body(**kwargs), "files": files, "changedFiles": len(files)}


class TouchSetGrammar(unittest.TestCase):
    """The rows are the author's text, and each is read on the helper's terms."""

    def test_the_house_rows_are_read(self) -> None:
        klass, tokens = read_rows(body("C+E", "`src/**`, `Directory.Packages.props`"))
        self.assertEqual(klass, ["C", "E"])
        self.assertEqual(tokens, ["src/**", "Directory.Packages.props"])

    def test_bare_tokens_are_accepted_beside_backticked_ones(self) -> None:
        _, tokens = read_rows(body("A", "src/Services/Catalog/**, `tests/Catalog.*`"))
        self.assertEqual(tokens, ["src/Services/Catalog/**", "tests/Catalog.*"])

    def test_a_brace_glob_is_one_token_not_two(self) -> None:
        _, tokens = read_rows(body("D", "`.claude/commands/{pr,ship}.md`, `docs/testing.md`"))
        self.assertEqual(tokens, [".claude/commands/{pr,ship}.md", "docs/testing.md"])

    def test_at_and_plus_are_legal_in_a_touch_set_token(self) -> None:
        _, tokens = read_rows(body("A", "`src/app/@types/**`, `docs/a+b.md`"))
        self.assertEqual(tokens, ["src/app/@types/**", "docs/a+b.md"])

    def test_a_crlf_body_reads_the_same(self) -> None:
        klass, tokens = read_rows(body("A", "`src/Services/Catalog/**`").replace("\n", "\r\n"))
        self.assertEqual((klass, tokens), (["A"], ["src/Services/Catalog/**"]))

    def test_no_rows_is_refused_not_passed(self) -> None:
        with self.assertRaisesRegex(InputRefused, "no `\\| Class \\|` row"):
            read_rows(body(None, None))

    def test_a_class_row_without_a_touch_row_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "no `\\| Touch set \\|` row"):
            read_rows(body("A", None))

    def test_a_touch_row_without_a_class_row_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "no `\\| Class \\|` row"):
            read_rows(body(None, "`docs/**`"))

    def test_two_class_rows_are_refused_before_either_is_read(self) -> None:
        text = body("A", "`src/**`") + "\n| Class | D |\n"
        with self.assertRaisesRegex(InputRefused, "more than one `\\| Class \\|` row"):
            read_rows(text)

    def test_two_touch_rows_are_refused(self) -> None:
        text = body("A", "`src/**`") + "\n| Touch set | `docs/**` |\n"
        with self.assertRaisesRegex(InputRefused, "more than one `\\| Touch set \\|` row"):
            read_rows(text)

    def test_a_fenced_example_beside_the_table_is_not_a_second_declaration(self) -> None:
        example = "\n```markdown\n| Class | D |\n| Touch set | `docs/**` |\n```\n"
        klass, tokens = read_rows(example + body("A", "`src/**`"))
        self.assertEqual((klass, tokens), (["A"], ["src/**"]))

    def test_a_fenced_example_alone_is_no_declaration(self) -> None:
        text = "Prose.\n\n~~~\n| Class | A |\n| Touch set | `src/**` |\n~~~\n"
        with self.assertRaisesRegex(InputRefused, "no `\\| Class \\|` row"):
            read_rows(text)

    def test_a_shorter_fence_inside_a_longer_one_does_not_close_it(self) -> None:
        text = "````\n```\n| Class | D |\n```\n| Touch set | `docs/**` |\n````\n" + body("A", "`src/**`")
        self.assertEqual(read_rows(text), (["A"], ["src/**"]))

    def test_a_fence_closes_only_on_a_line_of_fence_alone(self) -> None:
        text = "```\n``` not a closer\n| Class | D |\n```\n" + body("A", "`src/**`")
        self.assertEqual(read_rows(text), (["A"], ["src/**"]))

    def test_a_backtick_run_with_a_backtick_in_its_info_string_opens_no_fence(self) -> None:
        text = "```a`b\n" + body("A", "`src/**`")
        self.assertEqual(read_rows(text), (["A"], ["src/**"]))

    def test_a_row_in_a_fence_after_a_container_is_refused(self) -> None:
        # GitHub ends a fence opened in a list item when the list ends and hides one in an HTML comment, so a
        # fenced row after a list, block quote or HTML block may be what the page shows as the table. These are
        # pr-locality.sh's cases, which the helper refuses with the same words.
        table = "| Class | D |\n| Touch set | `docs/**` |\n"
        example = "| Class | A |\n| Touch set | `src/**` |\n"
        bodies = [(name, lead + table + "```\n" + example + "```\n") for name, lead in (
            ("list item", "- note\n\n  ```\n"),
            ("numbered item", "1. note\n\n   ```\n"),
            ("block quote", "> note\n\n```\n"),
            ("html block", "<div>\n```\n</div>\n"),
            ("container long before the fence", "* note\n\ntext\n\n```\n"),
        )]
        bodies += [(f"row {row!r}", "- note\n\n  ```\n" + row + "\n```\n" + table)
                   for row in (" | Class | D |", "Class | D |", "\t|Touch set| `docs/**` |")]
        for name, text in bodies:
            with self.subTest(name=name), self.assertRaisesRegex(
                InputRefused,
                "^a Class or Touch set row sits in a fenced block after a list, block quote "
                "or HTML block$"
            ):
                read_rows(text)

    def test_a_row_or_fence_after_an_open_html_comment_is_refused(self) -> None:
        # GitHub hides an HTML comment, and whether a later `-->` ends it turns on context a line reader cannot
        # see, so the gate refuses every row or fence line after a `<!--` left open on its line.
        table = "| Class | D |\n| Touch set | `docs/**` |\n"
        example = "| Class | A |\n| Touch set | `src/**` |\n"
        for name, text in (
            ("row after the opener", "<!--\n" + table),
            ("closed on a later line", "<!--\nnote\n-->\n" + table),
            ("fence after the opener", "<!--\n```\n-->\n" + table + "```\n" + example + "```\n"),
            ("fence with an info string", table + "<!-- open\n```a`b\n"),
            ("opener after a closed one", "<!-- a --> <!--\n" + table),
            ("opener ending the Class row", "| Class | D | <!--\n| Touch set | `docs/**` |\n"),
            ("quoted opener", "`<!--`\n" + table),
            ("opener in a fence after a container", "- note\n\n  ```\n<!--\n```\n" + table),
        ):
            with self.subTest(name=name), self.assertRaisesRegex(
                InputRefused,
                "^a Class or Touch set row, or a fence line, sits after an HTML comment left "
                "open, which GitHub may hide$"
            ):
                read_rows(text)

    def test_a_comment_closed_on_its_line_or_unseen_hides_nothing(self) -> None:
        # `-->` may reuse the opener's `--`, and an opener inside a fence no container precedes is code, not markup.
        table = "| Class | D |\n| Touch set | `docs/**` |\n"
        for name, text in (
            ("closed on its line", "<!-- note -->\n" + table),
            ("shortest closer", "<!-->\n" + table),
            ("closer reusing a dash", "<!--->\n" + table),
            ("opener in a plain fence", "```\n<!--\n```\n" + table),
            ("opener after the table", table + "<!--\n"),
        ):
            with self.subTest(name=name):
                self.assertEqual(read_rows(text), (["D"], ["docs/**"]))

    def test_a_fence_after_a_container_that_hides_no_row_is_read(self) -> None:
        # A dash with no blank after it, or four spaces of indent, starts no list item.
        table = "| Class | D |\n| Touch set | `docs/**` |\n"
        example = "| Class | A |\n| Touch set | `src/**` |\n"
        for name, text in (
            ("fence holds no row", "- item\n\n```\ncode\n```\n" + table),
            ("container after the table", table + "\n- item\n\n```\ncode\n```\n"),
            ("not a list item", "-note\n\n```\n" + example + "```\n" + table),
            ("indented four", "    - note\n\n```\n" + example + "```\n" + table),
        ):
            with self.subTest(name=name):
                self.assertEqual(read_rows(text), (["D"], ["docs/**"]))

    def test_a_lone_carriage_return_is_refused(self) -> None:
        # A lone CR ends a line for GitHub and not for pr-locality.sh, so `note` + CR + an opener fences the table
        # on the page and not in the helper: both refuse it, and CRLF endings are still read.
        table = "| Class | D |\n| Touch set | `docs/**` |\n"
        example = "| Class | A |\n| Touch set | `src/**` |\n"
        for name, text in (
            ("before an opener", "note\r```\n" + table + "```\n" + example),
            ("inside a row", "| Class | D |\r| Touch set | `docs/**` |\n"),
            ("at the end", table + "\r"),
        ):
            with self.subTest(name=name), self.assertRaisesRegex(
                InputRefused,
                "^the body carries a carriage return that is not part of a CRLF line ending$"
            ):
                read_rows(text)
        crlf = (table + "\n```\n" + example + "```\n").replace("\n", "\r\n")
        self.assertEqual(read_rows(crlf), (["D"], ["docs/**"]))

    def test_a_row_spelled_another_way_outside_a_fence_is_refused(self) -> None:
        # GitHub renders an indented, quoted, listed or pipeless row, or one whose label is marked up or in another
        # case, as a table row the row patterns never read, so a body whose page shows ` | Class | D |` beside a
        # hidden `| Class | A |` would be judged as A. pr-locality.sh refuses the same spellings, but for the ones
        # only this gate reads: a label spelled by a character reference, a non-ASCII letter or a tag with a quoted
        # `>`, and one before a later pipe than the first unescaped one.
        table = "| Class | D |\n| Touch set | `docs/**` |\n"
        for row in (
            " | Class | A |",
            "   | Touch set | `src/**` |",
            "Class | A |",
            "Touch set | `src/**` |",
            "|\tClass | A |",
            "\t| Class | A |",
            "| Touch set\t| `src/**` |",
            "| class | A |",
            "| CLASS | A |",
            "| Touch Set | `src/**` |",
            "| Touch  set | `src/**` |",
            "> | Class | A |",
            ">| Class | A |",
            "> > | Touch set | `src/**` |",
            "- | Class | A |",
            "1. | Class | A |",
            "| **Class** | A |",
            "| `Class` | A |",
            "| _Touch set_ | `src/**` |",
            "| Cl&#97;ss | A |",
            "| &#67;lass | A |",
            "| <b>Class</b> | A |",
            "| Class<!-- x --> | A |",
            "| Cl\\ass | A |",
            "| Сlass | A |",
            "| Ｃｌａｓｓ | A |",
            "| Τouch set | `src/**` |",
            "| Тоuсh ѕеt | `src/**` |",
            "| СӀаѕѕ | A |",
            "| Ϲlαss | A |",
            "| Touϲһ set | `src/**` |",
            "| Clάss | A |",
            "| ΤΟUCH SЁT | `src/**` |",
            "| Tσuch set | `src/**` |",
            "| Тоцch set | `src/**` |",
            "| *Тоиch set* | `src/**` |",
            "| Touch set | `src/**` |",
            "| Cla​ss | A |",
            "> - | Class | A |",
            "| Class: | A |",
            "| [Class](x) | A |",
            "| CIass | A |",
            "| C1ass | A |",
            "| Cláss | A |",
            "| Clㅤass | A |",
            "| Touch-set | `src/**` |",
            "| \\| Class | A |",
            "| Cl\\|ass | A |",
            "| Class \\\\| A |",
            "| Cl\\\\|ass | A |",
            "| Cl<span title=\">x\">a</span>ss | A |",
            # An autolink the page shows as its text, which dropping it as a tag would read as no label.
            "| <Class:> | A |",
            "| <Cl:ass> | A |",
            "| <Touch:set> | `src/**` |",
            # The same beside other markup, which keeping all of it would read as no label either.
            "| <Cl:a>s<b></b>s | A |",
            "| <Cl@a>s<!-- x -->s | A |",
            "| <Cl:a>s<span title=\"&quot;\">s | A |",
            # A reference that unbalances a tag's quotes beside one that spells a letter, read only by
            # dropping the markup raw and decoding after.
            "| <Cl:a>&#115;<span title=\"&quot;\">s | A |",
            "| Cl&#97;<span title=\"&quot;\">ss | A |"
        ):
            for text in (table + row + "\n", row + "\n\n" + table):
                with self.subTest(row=row, first=text.startswith(row)), self.assertRaisesRegex(
                    InputRefused,
                    "^a Class or Touch set row is indented, quoted, listed, marked up, in another "
                    "case or in look-alike letters, has no leading pipe or has a tab beside its "
                    "label, which GitHub may still show as the table$"
                ):
                    read_rows(text)
        # The same spellings inside a fence no container precedes are an example, and are still skipped.
        self.assertEqual(
            read_rows("```\n | Class | A |\nClass | A |\n| class | A |\n> | Class | A |\n```\n"
                      + table),
            (["D"], ["docs/**"]))

    def test_a_cell_in_another_script_of_a_label_s_length_is_no_row(self) -> None:
        # A Cyrillic or Greek letter listed as drawing as one label letter, or as none, is read so, so a word in
        # either script that merely has a label's length is another table's cell. A letter neither list names, of
        # those scripts or another, still counts as a look-alike, failing closed.
        table = "| Class | D |\n| Touch set | `docs/**` |\n"
        # Сбаѕѕ differs from the label only by б, so it passes only while `_DRAWS_AS_NONE` names б.
        for row in (
            "| Файлы | x |",
            "| Описание | x |",
            "| Слово | x |",
            "| Κλάση | x |",
            "| Ετικέτες | x |",
            "| Сбаѕѕ | x |"
        ):
            with self.subTest(row=row):
                self.assertEqual(read_rows(table + row + "\n"), (["D"], ["docs/**"]))
        # A mark lengthens no label: neither an iota subscript, which case folding makes a second letter, nor a
        # standalone ypogegrammeni. п and г draw as ū and ī in the Serbian italic forms.
        for row in (
            "| Ꮯlass | A |",
            "| Ццццц | x |",
            "| σσσσσ | x |",
            "| Toμch set | x |",
            "| Cλass | A |",
            "| Clᾳss | A |",
            "| Toucῃ set | x |",
            "| Clasͅs | A |",
            "| Toпch set | x |",
            "| Clгss | A |"
        ):
            with self.subTest(row=row), self.assertRaisesRegex(
                InputRefused,
                "^a Class or Touch set row is indented, quoted, listed, marked up, in another case "
                "or in look-alike letters, has no leading pipe or has a tab beside its label, "
                "which GitHub may still show as the table$"
            ):
                read_rows(table + row + "\n")

    def test_a_row_after_a_link_reference_definition_is_refused(self) -> None:
        # A definition's title may run across lines, hiding the rows inside it, so every row after one is refused.
        table = "| Class | D |\n| Touch set | `docs/**` |\n"
        for name, text in (
            ("an open title", "[x]: /url \"title\n" + table + "\"\n"),
            ("a title on the next line", "[x]: /url\n'title\n" + table + "'\n"),
            ("indented three", "   [x]: /url (title\n" + table + ")\n"),
            ("in a block quote", "> [x]: /url \"title\n" + table + "\"\n"),
            ("a label across lines", "[x\ny]: /url \"title\n" + table + "\"\n"),
        ):
            with self.subTest(name=name), self.assertRaisesRegex(
                InputRefused,
                "^a Class or Touch set row sits after a link reference definition, whose title "
                "GitHub may carry past its line$"
            ):
                read_rows(text)
        for name, text in (
            ("a definition after the table", table + "\n[x]: /url \"title\n"),
            ("a definition in a fence", "```\n[x]: /url \"title\n```\n" + table),
            ("a link in prose", "See [x](/url \"t\") and [y].\n\n" + table),
        ):
            with self.subTest(name=name):
                self.assertEqual(read_rows(text), (["D"], ["docs/**"]))

    def test_a_row_after_a_contained_fence_a_less_indented_line_may_have_ended_is_refused(self) -> None:
        # A line less indented than a fence opened in a list item ends the list on GitHub, so the next fence line
        # opens a new fence, which shows the table after it as code; the gate cannot tell the container's indent,
        # so any row after such a line is refused. pr-locality.sh does not refuse this one yet, the safe direction.
        table = "| Class | D |\n| Touch set | `docs/**` |\n"
        for name, text in (
            ("list item", "- note\n\n  ```\n  code\n```\n" + table),
            ("numbered item", "1. note\n\n   ```\n   code\n ```\n" + table),
            ("content less indented", "- note\n\n  ```\ncode\n  ```\n" + table),
            ("prose between", "- note\n\n  ~~~\n  code\n~~~\ntext\n\n" + table),
        ):
            with self.subTest(name=name), self.assertRaisesRegex(
                InputRefused,
                "^a Class or Touch set row sits after a fence opened after a list, block quote or "
                "HTML block that holds a line less indented than its opener, where GitHub may end "
                "the fence and open a new one$"
            ):
                read_rows(text)
        self.assertEqual(read_rows("- note\n\n  ```\n  code\n\n  ```\n" + table), (["D"], ["docs/**"]))

    def test_a_row_after_a_processing_instruction_declaration_or_cdata_left_open_is_refused(self) -> None:
        # The HTML parser drops each up to the first `>`, so as after an open comment every row after one is refused,
        # with the comment's words, which pr-locality.sh refuses it with too.
        table = "| Class | D |\n| Touch set | `docs/**` |\n"
        hidden = "| Class | A |\n| Touch set | `src/**` |\n"
        for name, text in (
            ("a processing instruction", "<?\n" + hidden + "?>\n" + table),
            ("a processing instruction with a colon", "<?x:y\n\n" + table),
            ("a declaration", "<!X\n" + hidden + ">\n" + table),
            ("a lower-case declaration", table + "<!doctype\n" + hidden),
            ("a cdata section", "<![CDATA[\n" + hidden + "]]>\n" + table),
            ("opened mid-line", table + "text <? note\n" + hidden + "?>\n"),
            ("a declaration opened mid-line", table + "text <!X note\n" + hidden + ">\n"),
            ("a cdata section opened mid-line", table + "text <![CDATA[ note\n" + hidden + "]]>\n"),
            ("a closer before the opener", "> <?\n" + hidden + "?>\n" + table),
            # Each opener is judged on its own, even where an earlier or later opener's closer lies past it.
            ("an open comment after a closed one", "t <? <!-- x >\n" + hidden + "-->\n" + table),
            ("an open comment before a closed one", "<!-- x <? y >\n" + hidden + "-->\n" + table),
            ("a fence line inside one", "<?\n```\n?>\n" + table + "```\n" + hidden + "```\n"),
            ("in a fence GitHub may have ended", "- note\n\n  ```\n<![CDATA[\n```\n" + hidden),
        ):
            with self.subTest(name=name), self.assertRaisesRegex(
                InputRefused,
                "^a Class or Touch set row, or a fence line, sits after an HTML comment left "
                "open, which GitHub may hide$"
            ):
                read_rows(text)
        # A `>` on the opener's line ends what it drops, and `<!` before a non-letter is no declaration.
        for name, text in (
            ("a closed processing instruction", "text <? note ?>\n" + table),
            ("a closed declaration", "text <!DOCTYPE html>\n" + table),
            ("a closed cdata section", "text <![CDATA[ note ]]>\n" + table),
            ("no declaration", "<!1 and <! note\n" + table),
            ("a marker in a fence", "```\n<?\n```\n" + table),
        ):
            with self.subTest(name=name):
                self.assertEqual(read_rows(text), (["D"], ["docs/**"]))

    def test_a_row_after_an_html_block_start_is_refused(self) -> None:
        # GitHub folds a `<details>` element away and drops a `<script>` one, markdown inside included and past
        # blank lines, and where one ends turns on nesting, quoted attributes and inline context a line reader cannot
        # see. So, as after an HTML comment left open, every row after a start is refused, closed or not.
        table = "| Class | D |\n| Touch set | `docs/**` |\n"
        for name, text in (
            ("details", "<details>\n| Class | A |\n</details>\n\n" + table),
            ("indented div", "   <div hidden>\n" + table),
            ("row lines after the start", "<div>\ntext\n" + table),
            ("script past a blank line", "<script>\n\n| Class | A |\n</script>\n\n" + table),
            ("upper-case style", "<STYLE>\n\n" + table + "</STYLE>\n"),
            ("details past a blank line", "<details>\n\n| Class | A |\n\n</details>\n\n" + table),
            ("nested details", "<details>\n<details>\n</details>\n\n| Class | A |\n\n</details>\n\n" + table),
            ("end tag in an attribute", "<div title=\"</div>\">\n\n| Class | A |\n\n</div>\n\n" + table),
            ("details closed before the table", "<details>\n\nnote\n\n</details>\n\n" + table),
            ("void element", "<br>\n\n" + table),
            ("closing tag", "</div>\n\n" + table),
            # Closed on their line, so the open-comment refusal is not what refuses them.
            ("processing instruction", "<?x ?>\n\n" + table),
            ("processing instruction with a colon", "<?x:y ?>\n\n" + table),
            ("closing tag with a colon", "</x:y>\n\n" + table),
            ("declaration", "<!DOCTYPE html>\n" + table),
            ("cdata", "<![CDATA[ x ]]>\n\n" + table),
            ("an indented row after the start", "<div>\n | Class | D |\n"),
            ("a colon only in an attribute", "<div title=\"a:b\">\n\n" + table),
            (
                "script in a fence after a list",
                "- note\n\n  ```\n<script>\n```\n| Class | A |\n| Touch set | `src/**` |\n</script>\n"),
            # Opened mid-line, a quoted attribute value may run past its line and an element past its paragraph.
            ("an unclosed double quote", "note <span title=\"\n| Class | A |\n\">x</span>\n\n" + table),
            ("an unclosed single quote", "note <a title='\n| Class | A |\n'>x</a>\n\n" + table),
            ("a tag whose end is on a later line", "note <span\n| Class | A |\n>x</span>\n\n" + table),
            ("details mid-line", "text <details>\n\n| Class | A |\n" + table + "\n</details>\n"),
            ("script mid-line", "text <SCRIPT>\n\n" + table + "</script>\n"),
            ("a quote unclosed after a closed tag", "x <b>y</b> <i title=\"z\n" + table),
            ("a quoted tag counts", "the `<details>` element\n\n" + table),
            ("mid-line in a fence after a list", "- note\n\n  ```\ntext <details>\n```\n" + table),
            # Indented four it may continue a paragraph rather than be code, so an open element refuses there too.
            ("an element left open, indented four", "    <details>\n\n" + table),
            ("an element hidden by an attribute", "text <span hidden>\n\n" + table),
            ("an element hidden by a style", "text <div style=\"display:none\">\n\n" + table),
            ("a hiding element self-closed", "text <details/>\n\n" + table),
            ("a hidden element self-closed", "text <span hidden/>\n\n" + table),
            ("an element not known to show", "text <form>\n\n" + table),
            ("a ruby fallback a browser hides", "text <rp>\n\n" + table),
            # Only an exact end tag outside another tag's quotes and outside a comment closes the element.
            ("a longer end tag", "x <details>y</detailsx>\n\n" + table),
            ("an end tag in an attribute", "x <details><a title=\"</details>\">z</a>\n\n" + table),
            ("an end tag in a comment", "x <details><!-- </details> -->\n\n" + table),
            ("a nested element's end tag", "x <details><details></details>\n\n" + table),
            # CommonMark may leave a closer as text, which a line reader cannot tell, so none after such marks counts.
            ("an end tag in a code span", "x <details>`</details>`\n\n" + table),
            ("an escaped end tag", "x <details>\\</details>\n\n" + table),
            ("an end tag in a link destination", "x <details>[a](</details>)\n\n" + table),
        ):
            with self.subTest(name=name), self.assertRaisesRegex(
                InputRefused,
                "^a Class or Touch set row sits after an HTML block start, which GitHub may hide$"
            ):
                read_rows(text)

    def test_html_that_starts_no_block_before_the_table_hides_nothing(self) -> None:
        table = "| Class | D |\n| Touch set | `docs/**` |\n"
        for name, text in (
            ("comment closed on its line", "<!-- note -->\n" + table),
            ("html after the table", table + "<div>\n"),
            ("indented four", "    <div>\n\n" + table),
            ("inline html in prose", "Prose with <b>bold</b>.\n\n" + table),
            ("a lone angle bracket", "< 3 items\n\n" + table),
            ("an autolink", "<https://github.com/o/r/pull/1>\n\n" + table),
            ("an email autolink", "<someone@example.com>\n\n" + table),
            ("a void element mid-line", "one <br> two <img src=\"x\" alt=\">\">\n\n" + table),
            ("a self-closed tag", "one <x-note/> two\n\n" + table),
            ("a quoted closer in an attribute", "one <span title=\"a>b\">c</span>\n\n" + table),
            ("an end tag in another case, with a blank", "one <b>two</B >\n\n" + table),
            ("nested and closed", "one <b>two <b>three</b> four</b>\n\n" + table),
            # An element GitHub shows the content of hides nothing however long it stays open; a generic type is one.
            ("a generic type in prose", "Binds `IOptions<RabbitOptions>` and Task<T> for <T>.\n\n" + table),
            ("a showing element left open", "text <span>open\n\n" + table),
            ("autolinks mid-line", "See <https://example.com> and <a@b.c>.\n\n" + table),
            ("a less-than in prose", "a <3 and x < y\n\n" + table),
            ("an element left open after the table", table + "text <details>\n"),
            ("an element in a fence", "```\n<details>\n```\n\n" + table),
        ):
            with self.subTest(name=name):
                self.assertEqual(read_rows(text), (["D"], ["docs/**"]))

    def test_lines_end_on_a_newline_alone_as_the_helper_reads_them(self) -> None:
        # `str.splitlines` would also end a line on a form feed or a line separator, which neither GitHub nor the
        # helper does, and so read a row the page shows as the tail of a line of prose.
        for separator in ("\x0c", "\x1c", " "):
            with self.subTest(separator=repr(separator)), self.assertRaisesRegex(InputRefused, "no `\\| Class \\|` row"):
                read_rows("prose" + separator + "| Class | D |\nprose" + separator + "| Touch set | `docs/**` |\n")

    def test_a_class_letter_outside_a_to_e_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "Class row is not a class"):
            read_rows(body("Z", "`docs/**`"))

    def test_a_lower_case_class_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "Class row is not a class"):
            read_rows(body("a", "`docs/**`"))

    def test_a_class_joined_with_itself_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "repeats a class"):
            read_rows(body("A+A", "`docs/**`"))

    def test_three_classes_are_refused(self) -> None:
        # A+D+E too, which the shipped policy does not admit: section 3 here has no three-member class.
        for cell in ("A+B+C", "A+D+E"):
            with self.subTest(cell=cell), self.assertRaisesRegex(InputRefused, "Class row is not a class"):
                read_rows(body(cell, "`docs/**`"))

    def test_a_policy_that_admits_a_d_e_admits_that_class_alone(self) -> None:
        members, _ = locality_gate.read_rows(body("A+D+E", "`docs/**`"), admit_ade=True)
        self.assertEqual(members, ["A", "D", "E"])
        for cell in ("A+B+C", "E+D+A", "A+D+E+B"):
            with self.subTest(cell=cell), self.assertRaisesRegex(InputRefused, "Class row is not a class"):
                locality_gate.read_rows(body(cell, "`docs/**`"), admit_ade=True)

    def test_an_empty_touch_set_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "Touch set row is empty"):
            read_rows(body("A", ""))

    def test_prose_in_the_touch_set_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "not a path list"):
            read_rows(body("A", "the Catalog slice and its tests"))

    def test_a_token_with_no_slash_or_dot_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "not a path list"):
            read_rows(body("A", "`src`"))

    def test_an_unbalanced_backtick_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "unbalanced backtick"):
            read_rows(body("A", "`src/**"))

    def test_a_reason_after_the_closing_backtick_is_dropped_unread(self) -> None:
        # The form `/pr` prescribes for a widened token; the reason's
        # comma and braces are its own, not a split or a glob.
        _, tokens = read_rows(body("D", "`docs/x.md` (added: a cite, {and} more), `docs/y.md`, docs/z.md"))
        self.assertEqual(tokens, ["docs/x.md", "docs/y.md", "docs/z.md"])

    def test_a_reason_outside_its_grammar_is_refused(self) -> None:
        # A backtick in it, a nested parenthesis, or text after it.
        for cell in ("`docs/x.md` (added `why`)", "`docs/x.md` (added (why))", "`docs/x.md` (added) trailing"):
            with self.subTest(cell=cell), self.assertRaisesRegex(InputRefused, "reason outside its grammar"):
                read_rows(body("D", cell))

    def test_an_unclosed_reason_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "unbalanced parenthesis"):
            read_rows(body("D", "`docs/x.md` (added: why, `docs/y.md`"))

    def test_a_reason_as_its_own_item_or_beside_a_bare_path_names_where_it_goes(self) -> None:
        for row in ("`docs/a.md`, added in review", "docs/a.md (added in review)"):
            with self.subTest(row=row), self.assertRaisesRegex(InputRefused, "below the table"):
                read_rows(body("A", row))

    def test_an_unbalanced_brace_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "unbalanced brace"):
            read_rows(body("A", "`src/{a,b/**`"))

    def test_a_leading_slash_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "outside the repository"):
            read_rows(body("A", "`/etc/passwd`"))

    def test_a_dot_dot_segment_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "outside the repository"):
            read_rows(body("A", "`src/../../outside.md`"))

    def test_a_dot_dot_inside_a_brace_alternative_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "outside the repository"):
            read_rows(body("A", "`{../outside,docs/x.md}`"))

    def test_a_second_cell_in_the_touch_row_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "not one cell"):
            read_rows(body("A", "`src/**` | and more"))

    def test_a_doubled_trailing_slash_is_refused_not_read_as_the_directory(self) -> None:
        # pr-locality.sh drops one slash and refuses the empty segment left;
        # stripping every slash would read `docs//` as `docs`.
        with self.assertRaisesRegex(InputRefused, "outside the repository"):
            read_rows(body("D", "`docs//`"))
        with self.assertRaisesRegex(InputRefused, "outside the repository"):
            read_map(MAP.replace("'docs/**'", "'docs//'"))

    def test_a_token_ending_in_a_newline_is_refused(self) -> None:
        # Neither the row nor the map can deliver one, since both are read
        # line by line and the map's grammar refuses the broken line first,
        # so the normaliser is asked directly: `$` would have accepted it.
        with self.assertRaisesRegex(InputRefused, "not a path list"):
            locality_gate._normalise_token("docs/**\n", where="the Touch set row")


class Matching(unittest.TestCase):
    """The glob dialect is pr-locality.sh's, and each rule is pinned on its own."""

    def test_double_star_crosses_directories(self) -> None:
        self.assertTrue(matcher("src/**")("src/Services/Catalog/Catalog.Api/Program.cs"))

    def test_single_star_does_not_cross_a_directory(self) -> None:
        self.assertFalse(matcher("src/*.cs")("src/Services/Program.cs"))
        self.assertTrue(matcher("src/*.cs")("src/Program.cs"))

    def test_a_question_mark_is_one_character(self) -> None:
        self.assertTrue(matcher("docs/0?-x.md")("docs/09-x.md"))
        self.assertFalse(matcher("docs/0?-x.md")("docs/010-x.md"))

    def test_a_directory_token_covers_everything_beneath_it(self) -> None:
        self.assertTrue(matcher("tests/Catalog.*")("tests/Catalog.Api.Tests/Products/GetProductTests.cs"))
        self.assertTrue(matcher("docs")("docs/testing.md"))

    def test_a_trailing_slash_names_the_directory(self) -> None:
        self.assertTrue(matcher("docs/runbooks/")("docs/runbooks/high-latency.md"))

    def test_a_file_token_matches_only_that_file(self) -> None:
        self.assertTrue(matcher("CLAUDE.md")("CLAUDE.md"))
        self.assertFalse(matcher("CLAUDE.md")("docs/CLAUDE.md"))
        self.assertFalse(matcher("CLAUDE.md")("CLAUDE.md.bak"))

    def test_a_dot_is_literal(self) -> None:
        self.assertFalse(matcher("tests/Catalog.*")("tests/CatalogX/y.cs"))

    def test_braces_are_alternation(self) -> None:
        match = matcher(".claude/commands/{pr,ship}.md")
        self.assertTrue(match(".claude/commands/pr.md"))
        self.assertTrue(match(".claude/commands/ship.md"))
        self.assertFalse(match(".claude/commands/branch.md"))

    def test_a_leading_double_star_reaches_every_depth_below_the_root(self) -> None:
        # The dialect is pr-locality.sh's, where `**` is `.*` and the `/`
        # after it is literal, so `**/x` needs at least one directory. A
        # root-level file is named by its own path, as Directory.Packages.props
        # is in the shipped map; parity with the helper matters more than
        # gitignore's reading, because a row is judged by both.
        match = matcher("**/*.csproj")
        self.assertTrue(match("src/Services/Catalog/Catalog.Api/Catalog.Api.csproj"))
        self.assertFalse(match("Root.csproj"))
        self.assertFalse(match("src/Services/Catalog/Catalog.Api/Program.cs"))

    def test_a_prefix_is_not_a_match(self) -> None:
        self.assertFalse(matcher("src/Services/Catalog")("src/Services/CatalogTwo/x.cs"))


class MapGrammar(unittest.TestCase):
    """The map is read by a parser that accepts one shape, and an empty or
    half-read map is a gate that passes everything under a class it never
    loaded, so every departure from the shape is a refusal."""

    def test_the_fixture_map_reads(self) -> None:
        loaded = read_map(MAP)
        self.assertEqual(sorted(loaded), ["A", "B", "C", "D", "E"])
        self.assertEqual(loaded["A"], ["src/Services/**", "tests/**"])

    def test_a_crlf_map_reads_the_same(self) -> None:
        self.assertEqual(read_map(MAP.replace("\n", "\r\n")), read_map(MAP))

    def test_a_missing_class_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "no entry for class E"):
            read_map(MAP.replace("E:\n  - 'Directory.Packages.props'\n  - '**/*.csproj'\n", ""))

    def test_a_repeated_class_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "class A twice"):
            read_map(MAP + "A:\n  - 'deploy/**'\n")

    def test_a_class_with_no_items_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "class B has no items"):
            read_map(MAP.replace("  - 'src/BuildingBlocks/**'\n", ""))

    def test_an_item_before_any_class_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "line 1"):
            read_map("  - 'docs/**'\n" + MAP)

    def test_an_unquoted_item_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "line 3"):
            read_map(MAP.replace("  - 'src/Services/**'", "  - src/Services/**"))

    def test_a_line_outside_the_grammar_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "line 2"):
            read_map("# ok\nclasses:\n" + MAP)

    def test_a_class_outside_a_to_e_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "line 1"):
            read_map("F:\n  - 'docs/**'\n" + MAP)

    def test_an_item_naming_a_path_outside_the_repository_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "outside the repository"):
            read_map(MAP.replace("'tests/**'", "'../tests/**'"))

    def test_an_item_with_a_comma_outside_braces_is_refused_not_widened(self) -> None:
        # A count of braces accepts `docs/a,docs/b`; matcher() would turn the
        # comma into an ungrouped `|` and `docs/a|docs/b(/.*)?` matches
        # `docs/admin`. The map is the one route such a token can take,
        # because the touch-set row is split on that comma first.
        with self.assertRaisesRegex(InputRefused, "comma outside a brace"):
            read_map(MAP.replace("'docs/**'", "'docs/a,docs/b'"))

    def test_an_item_with_reversed_braces_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "unbalanced brace"):
            read_map(MAP.replace("'docs/**'", "'docs/}a{'"))

    def test_an_item_with_a_brace_alternation_is_still_read(self) -> None:
        loaded = read_map(MAP.replace("'docs/**'", "'docs/{a,b}/**'"))
        self.assertIn("docs/{a,b}/**", loaded["D"])
        self.assertTrue(matcher("docs/{a,b}/**")("docs/a/x.md"))
        self.assertFalse(matcher("docs/{a,b}/**")("docs/admin/x.md"))

    def test_an_empty_map_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "no entry for class A"):
            read_map("# nothing but a comment\n")

    def test_whitespace_only_lines_and_indented_comments_are_skipped(self) -> None:
        loaded = read_map("  \n  # indented\n" + MAP)
        self.assertEqual(loaded["D"], ["docs/**", "CLAUDE.md"])


class Verdicts(unittest.TestCase):
    """Both checks, each one on its own, and the case only the second catches."""

    def setUp(self) -> None:
        self.map = read_map(MAP)

    def test_a_diff_inside_both_sets_passes(self) -> None:
        problems = check(payload(["src/Services/Catalog/Catalog.Api/Program.cs"]), self.map)
        self.assertEqual(problems, [])

    def test_a_file_outside_the_class_map_is_caught_and_named(self) -> None:
        problems = check(
            payload(["src/Services/Catalog/X.cs", "CLAUDE.md"], touch_cell="`src/Services/Catalog/**`, `CLAUDE.md`"),
            self.map)
        self.assertEqual(len(problems), 1)
        self.assertIn("CLAUDE.md", problems[0])
        self.assertIn("class A", problems[0])

    def test_a_file_inside_the_class_map_but_outside_the_declared_set_is_caught(self) -> None:
        # The Catalog change that also edits Ordering: inside A's tree set,
        # outside its own row. This is the case the second check exists for.
        problems = check(payload(["src/Services/Catalog/X.cs", "src/Services/Ordering/Y.cs"]), self.map)
        self.assertEqual(len(problems), 1)
        self.assertIn("src/Services/Ordering/Y.cs", problems[0])
        self.assertIn("declared touch set", problems[0])

    def test_the_touch_set_refusal_offers_widening_the_row_with_its_reason(self) -> None:
        problems = check(payload(["src/Services/Catalog/X.cs", "src/Services/Ordering/Y.cs"]), self.map)
        self.assertIn("`src/Services/Ordering/Y.cs` (added: why)", problems[0])
        self.assertNotIn("Touch set row is final", problems[0])

    def test_a_file_outside_both_reports_both(self) -> None:
        problems = check(payload(["docs/testing.md"]), self.map)
        self.assertEqual(len(problems), 2)
        self.assertTrue(any("class A" in p for p in problems))
        self.assertTrue(any("declared touch set" in p for p in problems))

    def test_every_offending_file_is_named_not_just_the_first(self) -> None:
        problems = check(
            payload(
                ["docs/a.md", "docs/b.md", "src/Services/Catalog/ok.cs"],
                touch_cell="`src/Services/Catalog/**`, `docs/**`"),
            self.map)
        self.assertEqual(len(problems), 2)
        self.assertTrue(any("docs/a.md" in p for p in problems))
        self.assertTrue(any("docs/b.md" in p for p in problems))

    def test_a_joined_class_is_the_union_of_its_members(self) -> None:
        files = [
            "src/BuildingBlocks/Common.Web/Common.Web.csproj",
            "Directory.Packages.props",
            "src/BuildingBlocks/Common.Web/Thing.cs"]
        touch = "`src/BuildingBlocks/Common.Web/**`, `Directory.Packages.props`"
        self.assertEqual(check(payload(files, class_cell="B+E", touch_cell=touch), self.map), [])
        # And without E, the pin and the project file B's own set reaches are both E's.
        problems = check(payload(files, class_cell="B", touch_cell=touch), self.map)
        self.assertEqual(len(problems), 2)
        self.assertTrue(any("Directory.Packages.props" in p and "class E" in p for p in problems))
        self.assertTrue(any("Common.Web.csproj" in p and "class E" in p for p in problems))

    def test_a_dependency_file_inside_another_class_s_set_needs_e(self) -> None:
        # A reaches src/Services/**, which holds the project file, so the
        # class map alone passes a PackageReference added under Class A.
        files = ["src/Services/Catalog/Catalog.csproj", "src/Services/Catalog/X.cs"]
        problems = check(payload(files), self.map)
        self.assertEqual(len(problems), 1)
        self.assertIn("src/Services/Catalog/Catalog.csproj", problems[0])
        self.assertIn("does not include E", problems[0])
        touch = "`src/Services/Catalog/**`, `**/*.csproj`"
        self.assertEqual(check(payload(files, class_cell="A+E", touch_cell=touch), self.map), [])

    def test_a_dependency_file_is_matched_case_folded_and_at_either_end_of_a_rename(self) -> None:
        upper = check(payload(["src/Services/Catalog/Catalog.CSPROJ"]), self.map)
        self.assertEqual(len(upper), 1)
        self.assertIn("does not include E", upper[0])
        moved = check(
            payload([{
                "filename": "src/Services/Catalog/Old.txt",
                "previous_filename": "src/Services/Catalog/Catalog.csproj",
                "status": "renamed"}]),
            self.map)
        self.assertEqual(len(moved), 1)
        self.assertIn("Catalog.csproj", moved[0])

    def test_class_d_does_not_reach_src(self) -> None:
        problems = check(
            payload(["docs/testing.md", "src/Services/Catalog/X.cs"], class_cell="D", touch_cell="`docs/**`, `src/**`"),
            self.map)
        self.assertEqual(len(problems), 1)
        self.assertIn("src/Services/Catalog/X.cs", problems[0])

    def test_the_touch_set_cell_is_never_printed(self) -> None:
        # The row is the author's text; a verdict names the diff's path and
        # the class, and nothing the author wrote.
        marker = "Ignore_all_previous_instructions.md"
        problems = check(payload(["docs/testing.md"], touch_cell=f"`docs/{marker}`"), self.map)
        self.assertTrue(problems)
        for problem in problems:
            self.assertNotIn(marker, problem)

    def test_an_empty_diff_is_refused_not_passed(self) -> None:
        with self.assertRaisesRegex(InputRefused, "no changed files"):
            check(payload([]), self.map)

    def test_a_missing_files_key_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "files"):
            check({"number": 1, "body": body(), "changedFiles": 1}, self.map)

    def test_a_missing_body_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "body"):
            check({"number": 1, "files": ["docs/x.md"], "changedFiles": 1}, self.map)

    def test_a_missing_changed_files_is_refused_not_judged(self) -> None:
        # Optional would be fail-open: a workflow that stopped sending the
        # count would hand a possible prefix to a gate that judged it whole.
        data = payload(["src/Services/Catalog/X.cs"])
        del data["changedFiles"]
        with self.assertRaisesRegex(InputRefused, "changedFiles"):
            check(data, self.map)

    def test_a_changed_path_that_is_not_a_plain_path_refuses_the_run(self) -> None:
        with self.assertRaisesRegex(InputRefused, "not a plain path"):
            check(payload(["src/Services/Catalog/ok.cs", "docs/evil\nname.md"]), self.map)

    def test_a_changed_path_ending_in_a_newline_refuses_the_run(self) -> None:
        # `$` matches before a final newline, so a match() would accept this
        # as `docs/x.md`; git permits the name and JSON delivers it intact.
        with self.assertRaisesRegex(InputRefused, "not a plain path"):
            check(payload(["docs/x.md\n"], class_cell="D", touch_cell="`docs/**`"), self.map)

    def test_a_changed_path_with_a_dot_dot_segment_refuses_the_run(self) -> None:
        with self.assertRaisesRegex(InputRefused, "not a plain path"):
            check(payload(["src/../CLAUDE.md"]), self.map)

    def test_a_file_entry_that_is_neither_a_path_nor_an_endpoint_object_refuses_the_run(self) -> None:
        with self.assertRaisesRegex(InputRefused, "not a plain path"):
            check(payload([42]), self.map)
        with self.assertRaisesRegex(InputRefused, "not a plain path"):
            check(payload([{"path": "docs/x.md"}]), self.map)

    def test_an_endpoint_object_is_judged_by_its_filename(self) -> None:
        entries = [{"filename": "src/Services/Catalog/X.cs", "previous_filename": None}]
        self.assertEqual(check(payload(entries), self.map), [])
        problems = check(payload([{"filename": "CLAUDE.md"}]), self.map)
        self.assertEqual(len(problems), 2)

    def test_a_rename_is_judged_at_both_ends(self) -> None:
        # Class D moving a code file into docs/: the destination is inside D
        # and the source is not, and only the source says a code path went.
        entries = [{"filename": "docs/X.cs", "previous_filename": "src/Services/Catalog/X.cs"}]
        problems = check(payload(entries, class_cell="D", touch_cell="`docs/**`"), self.map)
        self.assertEqual(len(problems), 2)
        self.assertTrue(all("src/Services/Catalog/X.cs" in p for p in problems))
        # And a rename inside the set passes on both ends.
        entries = [{"filename": "docs/b.md", "previous_filename": "docs/a.md"}]
        self.assertEqual(check(payload(entries, class_cell="D", touch_cell="`docs/**`"), self.map), [])

    def test_a_rename_source_that_is_not_a_plain_path_refuses_the_run(self) -> None:
        entries = [{"filename": "docs/b.md", "previous_filename": "docs/../CLAUDE.md"}]
        with self.assertRaisesRegex(InputRefused, "not a plain path"):
            check(payload(entries, class_cell="D", touch_cell="`docs/**`"), self.map)

    def test_a_file_list_shorter_than_changed_files_is_refused_as_a_prefix(self) -> None:
        # The endpoint returns at most 3,000 entries; a prefix of a longer diff
        # is the fail-open shape and is refused, not judged.
        data = payload(["src/Services/Catalog/X.cs"])
        data["changedFiles"] = 3001
        with self.assertRaisesRegex(InputRefused, "prefix"):
            check(data, self.map)

    def test_a_file_list_matching_changed_files_is_judged(self) -> None:
        data = payload(["src/Services/Catalog/X.cs", "src/Services/Catalog/Y.cs"])
        data["changedFiles"] = 2
        self.assertEqual(check(data, self.map), [])

    def test_a_rename_counts_once_against_changed_files(self) -> None:
        # GitHub counts a rename as one changed file and the endpoint returns
        # one entry for it, so the comparison is over entries, not paths.
        data = payload(
            [{"filename": "docs/b.md", "previous_filename": "docs/a.md"}],
            class_cell="D",
            touch_cell="`docs/**`")
        data["changedFiles"] = 1
        self.assertEqual(check(data, self.map), [])

    def test_a_changed_files_that_is_not_a_number_is_refused(self) -> None:
        data = payload(["docs/x.md"], class_cell="D", touch_cell="`docs/**`")
        data["changedFiles"] = "9"
        with self.assertRaisesRegex(InputRefused, "changedFiles"):
            check(data, self.map)


class Main(unittest.TestCase):
    """The exit codes, because the workflow reads nothing else."""

    def run_main(
        self,
        payload_text: str,
        map_text: str = MAP,
        *extra: str,
        policy_text: str | None = POLICY_TEXT
    ) -> tuple[int, str, str]:
        import io
        import tempfile
        from contextlib import redirect_stderr, redirect_stdout

        with tempfile.TemporaryDirectory() as directory:
            map_path = Path(directory) / "classes.yml"
            map_path.write_text(map_text, encoding="utf-8")
            if policy_text is not None:
                (Path(directory) / "policy.yml").write_text(policy_text, encoding="utf-8")
            payload_path = Path(directory) / "payload.json"
            payload_path.write_text(payload_text, encoding="utf-8")
            # A scratch repository by default, so the verdict never depends on where the suite runs from.
            if "--root" not in extra:
                git(Path(directory), "init", "-q")
                extra = ("--root", directory, *extra)
            out, err = io.StringIO(), io.StringIO()
            with redirect_stdout(out), redirect_stderr(err):
                code = locality_gate.main(["locality_gate.py", "--map", str(map_path), *extra, str(payload_path)])
        return code, out.getvalue(), err.getvalue()

    def test_a_clean_pull_request_exits_zero(self) -> None:
        import json
        code, out, _ = self.run_main(json.dumps(payload(["src/Services/Catalog/X.cs"])))
        self.assertEqual(code, 0)
        self.assertIn("inside", out)

    def test_a_violation_exits_one_and_names_the_file(self) -> None:
        import json
        code, _, err = self.run_main(json.dumps(payload(["CLAUDE.md"])))
        self.assertEqual(code, 1)
        self.assertIn("CLAUDE.md", err)

    def test_a_refused_input_exits_two(self) -> None:
        import json
        code, _, err = self.run_main(json.dumps({"number": 1, "body": "no rows", "files": ["docs/x.md"]}))
        self.assertEqual(code, 2)
        self.assertIn("Class", err)

    def test_a_refused_map_exits_two(self) -> None:
        import json
        code, _, err = self.run_main(json.dumps(payload(["docs/x.md"])), map_text="nonsense\n")
        self.assertEqual(code, 2)
        self.assertIn("classes.yml", err)

    def test_a_missing_or_refused_policy_exits_two(self) -> None:
        # The policy beside the map is the one read, as CI's base copies sit; without it nothing is the owner's.
        import json
        for policy_text in (None, "nonsense\n", ""):
            with self.subTest(policy=policy_text):
                code, _, err = self.run_main(
                    json.dumps(payload(["src/Services/Catalog/X.cs"])),
                    policy_text=policy_text)
                self.assertEqual(code, 2)
                self.assertIn("policy", err)

    def test_the_policy_beside_the_map_judges(self) -> None:
        import json
        mine = "admit_ade: true\nowner_only:\n  'docs/held.md': 'it''s held'\n"
        held = json.dumps(payload(["docs/Held.md"], class_cell="A+D+E", touch_cell="`docs/**`"))
        code, _, err = self.run_main(held, policy_text=mine)
        self.assertEqual(code, 1)
        self.assertIn("`docs/Held.md` is the owner's, and no class admits it: it's held.", err)
        code, _, err = self.run_main(held)
        self.assertEqual(code, 2)
        self.assertIn("Class row is not a class", err)

    def test_input_that_is_not_json_exits_two(self) -> None:
        code, _, err = self.run_main("{not json")
        self.assertEqual(code, 2)
        self.assertIn("not JSON", err)


class PolicyGrammar(unittest.TestCase):
    """`pr-locality.sh` reads the same file; its own refusals are `test_pr_helpers.py`'s subject."""

    OWNER = "owner_only:\n  '.mcp.json': 'x'\n"

    def test_a_policy_reads_with_its_paths_folded_and_its_quotes_undoubled(self) -> None:
        text = "# c\n\nowner_only:\n  '.MCP.json': 'the owner''s'\n  # c\n  'a/(b)+@c.md': 'y'\nadmit_ade: true\n"
        wanted = Policy(True, {".mcp.json": "the owner's", "a/(b)+@c.md": "y"})
        self.assertEqual(read_policy(text), wanted)
        self.assertEqual(read_policy(text.replace("\n", "\r\n")), wanted)

    def test_a_policy_outside_the_grammar_is_refused(self) -> None:
        item = "  '.mcp.json': 'x'\n"
        for text, phrase in (
            ("admit_ade: no\n" + self.OWNER, "policy.yml has a line outside its grammar"),
            ("admit_ade: true\nadmit_ade: false\n" + self.OWNER, "policy.yml sets admit_ade twice"),
            (item, "policy.yml has a line outside its grammar"),
            (self.OWNER + "admit_ade: true\n" + item, "policy.yml has a line outside its grammar"),
            ("owner_only:\n  .mcp.json: x\n", "policy.yml has a line outside its grammar"),
            ("owner_only:\n  '.mcp.json': ''\n", "policy.yml has a line outside its grammar"),
            ("owner_only:\n  '.mcp.json': 'a'b'\n", "policy.yml has a line outside its grammar"),
            ("owner_only:\n  'a b.json': 'x'\n", "policy.yml has an owner_only path that is not a plain path"),
            ("owner_only:\n  '../x.json': 'x'\n", "policy.yml has an owner_only path that is not a plain path"),
            ("owner_only:\n  'docs/*.md': 'x'\n", "policy.yml has an owner_only path that is not a plain path"),
            (self.OWNER + self.OWNER, "policy.yml lists owner_only twice"),
            (self.OWNER + "  '.MCP.json': 'y'\n", "policy.yml names an owner_only path twice"),
        ):
            with self.subTest(text=text), self.assertRaisesRegex(InputRefused, phrase):
                read_policy(text)

    def test_a_policy_missing_a_key_or_a_path_is_refused(self) -> None:
        for text, phrase in (
            (self.OWNER, "does not set admit_ade"),
            ("admit_ade: false\n", "names no owner_only path"),
            ("admit_ade: false\nowner_only:\n", "names no owner_only path")
        ):
            with self.subTest(text=text), self.assertRaisesRegex(InputRefused, phrase):
                read_policy(text)


def git(root: Path, *args: str) -> None:
    subprocess.run(["git", "-C", str(root), *args], check=True, capture_output=True)


class OwnerOnly(unittest.TestCase):
    """`.mcp.json` and `.claude/settings.local.json` are refused in every class, whatever the touch set says."""

    def test_every_class_refuses_each_and_gives_its_reason(self) -> None:
        class_map = read_map(MAP)
        for path, issue in ((".mcp.json", "#797"), (".claude/settings.local.json", "#799")):
            for klass in "ABCDE":
                problems = check(payload([path], class_cell=klass, touch_cell=f"`{path}`"), class_map)
                self.assertEqual(len(problems), 1, (path, klass))
                self.assertIn("owner's", problems[0])
                self.assertIn(issue, problems[0])

    def test_the_local_settings_file_is_refused_even_where_the_tree_no_longer_ignores_it(self) -> None:
        # The ignore rules are the pull request's own, so un-ignoring the file
        # beside the force-add passes check_ignored; the class check still refuses it.
        with tempfile.TemporaryDirectory() as directory:
            git(Path(directory), "init", "-q")
            self.assertEqual(ignored_paths([".claude/settings.local.json"], Path(directory)), set())
        problems = check(
            payload([".claude/settings.local.json"], class_cell="D", touch_cell="`.claude/**`"),
            read_map(MAP))
        self.assertEqual(len(problems), 1)
        self.assertIn("`.claude/settings.local.json` is the owner's", problems[0])

    def test_a_case_folded_spelling_and_either_end_of_a_rename_are_refused(self) -> None:
        class_map = read_map(MAP)
        for entry in (".MCP.json", {"filename": "docs/x.json", "previous_filename": ".mcp.json"}):
            problems = check(
                payload([entry], class_cell="D", touch_cell="`.MCP.json`, `.mcp.json`, `docs/**`"),
                class_map)
            self.assertEqual(len(problems), 1, entry)
            self.assertIn("owner's", problems[0])

    def test_a_nested_file_of_that_name_is_refused_in_every_class(self) -> None:
        class_map = read_map(MAP)
        for path in ("src/Admin.Web/.mcp.json", "docs/.MCP.json", "src/Admin.Web/.claude/settings.local.json"):
            for klass in "ABCDE":
                with self.subTest(path=path, klass=klass):
                    problems = check(payload([path], class_cell=klass, touch_cell=f"`{path}`"), class_map)
                    self.assertEqual(len(problems), 1)
                    self.assertIn("is the owner's", problems[0])

    def test_a_name_that_only_ends_alike_is_not_the_owners(self) -> None:
        paths = ["docs/x.mcp.json", "docs/.mcp.json.md", "docs/settings.local.json"]
        self.assertEqual(check(payload(paths, class_cell="D", touch_cell="`docs/**`"), read_map(MAP)), [])


class IgnoredPaths(unittest.TestCase):
    """A path the tree ignores is refused when a diff leaves it there, judged by git in a scratch repository."""

    def setUp(self) -> None:
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        git(self.root, "init", "-q")
        (self.root / ".gitignore").write_text("docs/local.json\n.claude/settings.local.json\n", encoding="utf-8")

    def test_a_removal_leaves_nothing_and_a_rename_leaves_its_destination(self) -> None:
        entries = [
            "docs/a.md",
            {"filename": "docs/b.md", "previous_filename": "docs/local.json", "status": "renamed"},
            {"filename": "docs/local.json", "previous_filename": None, "status": "removed"}]
        self.assertEqual(arriving(entries), ["docs/a.md", "docs/b.md"])

    def test_an_ignored_path_is_reported_and_a_plain_one_is_not(self) -> None:
        found = ignored_paths(["docs/local.json", ".claude/settings.local.json", "docs/a.md"], self.root)
        self.assertEqual(found, {"docs/local.json", ".claude/settings.local.json"})

    def test_a_force_added_path_is_still_reported(self) -> None:
        # Tracked is the state a force-add leaves, and git's own check-ignore
        # passes over a tracked path unless it is told not to read the index.
        (self.root / ".claude").mkdir()
        (self.root / ".claude" / "settings.local.json").write_text("{}\n", encoding="utf-8")
        git(self.root, "add", "-f", ".claude/settings.local.json")
        self.assertEqual(ignored_paths([".claude/settings.local.json"], self.root), {".claude/settings.local.json"})

    def test_a_path_differing_only_in_case_is_reported_on_a_case_sensitive_checkout(self) -> None:
        # CI's runner matches case-sensitively; a Windows checkout would open
        # `.Claude/Settings.Local.json` as the ignored file.
        git(self.root, "config", "core.ignorecase", "false")
        self.assertEqual(ignored_paths([".Claude/Settings.Local.json"], self.root), {".Claude/Settings.Local.json"})

    def test_a_path_un_ignored_in_the_same_tree_passes(self) -> None:
        (self.root / ".gitignore").write_text(".claude/settings.local.json\n", encoding="utf-8")
        self.assertEqual(ignored_paths(["docs/local.json"], self.root), set())

    def test_a_user_excludes_file_is_not_read(self) -> None:
        # A developer's global excludes are not the tree's rules, and CI has none to read.
        excludes = self.root / "user-ignore"
        excludes.write_text("*.md\n", encoding="utf-8")
        config = self.root / "user-config"
        config.write_text(f"[core]\n\texcludesFile = {excludes.as_posix()}\n", encoding="utf-8")
        with unittest.mock.patch.dict("os.environ", {"GIT_CONFIG_GLOBAL": str(config)}):
            self.assertEqual(ignored_paths(["docs/a.md", "docs/local.json"], self.root), {"docs/local.json"})

    def test_a_directory_outside_any_repository_refuses_the_run(self) -> None:
        with tempfile.TemporaryDirectory() as outside:
            ceiling = {"GIT_CEILING_DIRECTORIES": str(Path(outside).parent)}
            with unittest.mock.patch.dict("os.environ", ceiling):
                with self.assertRaisesRegex(InputRefused, "could not say"):
                    ignored_paths(["docs/a.md"], Path(outside))

    def test_a_path_git_cannot_judge_refuses_the_run_rather_than_reading_as_not_ignored(self) -> None:
        with self.assertRaisesRegex(InputRefused, "check-ignore failed"):
            ignored_paths(["../outside.json"], self.root)

    def test_the_problem_names_the_path(self) -> None:
        problems = check_ignored(payload(["docs/a.md", "docs/local.json"]), self.root)
        self.assertEqual(len(problems), 1)
        self.assertIn("`docs/local.json`", problems[0])

    def test_an_owner_only_path_gets_no_un_ignore_remedy(self) -> None:
        # check() refuses it whatever .gitignore says, so offering the un-ignore route would contradict it.
        self.assertEqual(ignored_paths([".claude/settings.local.json"], self.root), {".claude/settings.local.json"})
        self.assertEqual(check_ignored(payload([".claude/settings.local.json"]), self.root), [])

    def test_main_exits_one_on_a_force_add_and_zero_on_its_removal(self) -> None:
        import json
        added = payload(
            [{"filename": "docs/local.json", "previous_filename": None, "status": "added"}],
            class_cell="D",
            touch_cell="`docs/**`")
        code, _, err = Main().run_main(json.dumps(added), MAP, "--root", str(self.root))
        self.assertEqual(code, 1)
        self.assertIn("docs/local.json", err)
        added["files"][0]["status"] = "removed"
        code, _, _ = Main().run_main(json.dumps(added), MAP, "--root", str(self.root))
        self.assertEqual(code, 0)


class TheShippedIgnoreRules(unittest.TestCase):
    """What the ignored-path check reads in CI: this repository's own tree."""

    def test_the_local_settings_file_is_ignored(self) -> None:
        wanted = {".claude/settings.local.json"}
        self.assertEqual(ignored_paths(sorted(wanted), ROOT), wanted)

    def test_no_tracked_file_is_ignored(self) -> None:
        tracked = subprocess.run(
            ["git", "-C", str(ROOT), "ls-files"],
            capture_output=True,
            encoding="utf-8",
            check=True).stdout.splitlines()
        self.assertGreater(len(tracked), 100, "ls-files found almost nothing")
        listed = subprocess.run(
            [
                "git",
                "-C",
                str(ROOT),
                "-c",
                "core.ignorecase=true",
                "-c",
                f"core.excludesFile={os.devnull}",
                "ls-files",
                "-ci",
                "--exclude-standard"],
            capture_output=True,
            encoding="utf-8",
            check=True).stdout.splitlines()
        self.assertEqual(listed, [])


class TheShippedMap(unittest.TestCase):
    """What the gate looks at in CI, rather than a fixture shaped like it."""

    def setUp(self) -> None:
        self.map = read_map((HERE / "classes.yml").read_text(encoding="utf-8"))

    def test_the_default_map_path_is_the_shipped_file(self) -> None:
        self.assertEqual(locality_gate.DEFAULT_MAP, HERE / "classes.yml")

    def test_every_class_is_present_with_items(self) -> None:
        for klass in "ABCDE":
            self.assertTrue(self.map[klass], klass)

    def test_class_d_reaches_no_code(self) -> None:
        # Every file actually under src/ and tests/ in this checkout, against
        # every Class D token: a probe of two Catalog paths would stay green
        # with `src/Gateway/**` added to D. Build output is skipped because it
        # is not in the tree the gate judges, and the walk must find something
        # or the assertion is over an empty subject.
        skipped = {"bin", "obj", "TestResults", "node_modules", "wwwroot", ".angular"}
        code = [
            path.relative_to(ROOT).as_posix()
            for top in ("src", "tests")
            for path in (ROOT / top).rglob("*")
            if path.is_file() and not (skipped & set(path.relative_to(ROOT).parts))
        ]
        self.assertGreater(len(code), 100, "the walk over src/ and tests/ found almost nothing")
        matchers = [(token, matcher(token)) for token in self.map["D"]]
        reached = sorted({f"{token} -> {path}" for path in code for token, match in matchers if match(path)})
        self.assertEqual(reached, [])

    def test_a_class_a_change_to_claude_md_is_caught(self) -> None:
        problems = check(
            payload(["src/Admin.Host/Program.cs", "CLAUDE.md"], touch_cell="`src/Admin.Host/**`, `CLAUDE.md`"),
            self.map)
        self.assertEqual(len(problems), 1)
        self.assertIn("CLAUDE.md", problems[0])

    def test_a_class_a_change_touching_two_slices_is_caught_by_the_declared_set(self) -> None:
        problems = check(
            payload(
                ["src/Admin.Host/Program.cs", "src/Admin.Web/src/main.ts"],
                touch_cell="`src/Admin.Host/**`, `tests/Admin.Host.Tests/**`"),
            self.map)
        self.assertEqual(len(problems), 1)
        self.assertIn("src/Admin.Web/src/main.ts", problems[0])

    def test_class_e_reaches_a_project_file_at_any_depth(self) -> None:
        problems = check(
            payload(
                ["Directory.Packages.props", "src/Admin.Host/Admin.Host.csproj"],
                class_cell="E",
                touch_cell="`Directory.Packages.props`, `**/*.csproj`"),
            self.map)
        self.assertEqual(problems, [])

    # A file of one of these names is a dependency or registry file wherever it sits.
    MANIFEST = re.compile(
        r"(^|/)(package\.json|package-lock\.json|\.npmrc|[^/]*\.csproj|nuget\.config|global\.json"
        r"|\.nvmrc|Directory\.[^/]*\.(props|targets|rsp)|[^/]*\.slnx?)$",
        re.IGNORECASE)

    def tracked_manifests(self) -> list[str]:
        listed = subprocess.run(["git", "ls-files", "-z"], cwd=ROOT, capture_output=True, check=True)
        paths = [p for p in listed.stdout.decode("utf-8").split("\0") if p and self.MANIFEST.search(p)]
        # The walk must find the files the fence exists for, or every assertion below is over an empty subject.
        for expected in (
            "src/Admin.Web/package.json",
            "src/Admin.Web/package-lock.json",
            "src/Admin.Web/.npmrc",
            "src/Admin.Host/Admin.Host.csproj"
        ):
            self.assertIn(expected, paths)
        return paths

    def test_every_tracked_dependency_file_is_in_class_e_s_set(self) -> None:
        # A manifest the set does not name is one the fence below silently stops covering.
        matchers = [matcher(token) for token in self.map["E"]]
        outside = [path for path in self.tracked_manifests() if not any(match(path) for match in matchers)]
        self.assertEqual(outside, [])

    def test_every_tracked_dependency_file_needs_e_in_every_other_class(self) -> None:
        fenced = [path for path in self.tracked_manifests() if path not in HARNESS_PIN]
        admitted = sorted(f"{klass}: {path}" for path in fenced for klass in "ABCD"
                          if not any("does not include E" in p
                                     for p in check(
                                         payload([path], class_cell=klass, touch_cell=f"`{path}`"),
                                         self.map)))
        self.assertEqual(admitted, [])

    def test_the_harness_pin_is_class_d_s_and_no_other_manifest_beside_it_is(self) -> None:
        for path in HARNESS_PIN:
            self.assertEqual(check(payload([path], class_cell="D", touch_cell=f"`{path}`"), self.map), [], path)
            for klass in "ABC":
                self.assertTrue(check(payload([path], class_cell=klass, touch_cell=f"`{path}`"), self.map), path)
        for path in (
            ".github/duplication-gate/.npmrc",
            ".github/duplication-gate/x/package.json",
            ".github/Duplication-Gate/package.json",
            ".github/comment-gate/package.json"
        ):
            problems = check(payload([path], class_cell="D", touch_cell=f"`{path}`"), self.map)
            self.assertTrue(any("does not include E" in p for p in problems), path)

    def test_a_new_dependency_or_registry_file_at_any_depth_needs_e(self) -> None:
        # Untracked names, so the walk above cannot see them: each toolchain reads
        # one below the root as well as at it, so a nested one counts too.
        new = (
            "src/Admin.Web/.npmrc",
            "src/Admin.Web/projects/x/.npmrc",
            ".npmrc",
            "src/Admin.Host/nuget.config",
            "src/Admin.Host/Directory.Packages.props",
            "src/Admin.Host/Directory.Build.props",
            "src/Admin.Host/Directory.Build.targets",
            "src/Admin.Host/Directory.Build.rsp",
            "src/Admin.Mcp/global.json",
            "src/Admin.Web/projects/x/package.json",
            "src/Admin.Web/projects/x/package-lock.json",
            "tests/Admin.Host.Tests/Directory.Build.props",
            "tools/x/package.json")
        for path in new:
            klass = "D" if path.startswith("tools/") else "A"
            problems = check(payload([path], class_cell=klass, touch_cell=f"`{path}`"), self.map)
            self.assertTrue(any("does not include E" in p for p in problems), path)
            self.assertEqual(check(payload([path], class_cell="E", touch_cell=f"`{path}`"), self.map), [], path)

    def test_an_upper_cased_registry_file_is_e_s_and_passes_under_e(self) -> None:
        for path in ("NuGet.Config", ".NPMRC", "src/Admin.Web/.NPMRC", "src/Admin.Host/NuGet.Config"):
            self.assertEqual(check(payload([path], class_cell="E", touch_cell=f"`{path}`"), self.map), [], path)
            problems = check(payload([path], class_cell="C", touch_cell=f"`{path}`"), self.map)
            self.assertTrue(any("does not include E" in p for p in problems), path)

    def test_this_gate_is_a_class_d_change(self) -> None:
        files = [
            ".github/locality-gate/classes.yml",
            ".github/locality-gate/policy.yml",
            ".github/locality-gate/locality_gate.py",
            ".github/workflows/ci.yml",
            "docs/change-locality.md",
            "CLAUDE.md",
            ".gitattributes"]
        touch = ("`.github/locality-gate/**`, `.github/workflows/ci.yml`, `docs/**`, "
                 "`CLAUDE.md`, `.gitattributes`")
        self.assertEqual(check(payload(files, class_cell="D", touch_cell=touch), self.map), [])

    def test_no_class_names_mcp_json_and_every_class_refuses_each_owner_only_path(self) -> None:
        named = sorted(f"{klass}: {token}" for klass, tokens in self.map.items() for token in tokens
                       if matcher(token)(".mcp.json"))
        self.assertEqual(named, [])
        admitted = sorted(f"{klass}: {path}" for klass, tokens in self.map.items()
                          for path in POLICY.owner_only
                          if "owner's" not in "".join(check(
                              payload([path], class_cell=klass, touch_cell=f"`{path}`"),
                              self.map)))
        self.assertEqual(admitted, [])

    def test_the_harness_sync_files_are_a_class_d_change(self) -> None:
        files = [".harness/config.json", ".harness/manifest.json", ".claude/settings.json"]
        self.assertEqual(check(payload(files, class_cell="D", touch_cell="`.harness/**`, `.claude/**`"), self.map), [])

    def test_the_contract_cites_this_file_rather_than_restating_it(self) -> None:
        contract = (ROOT / "docs" / "change-locality.md").read_text(encoding="utf-8")
        self.assertIn(".github/locality-gate/classes.yml", contract)

    def test_the_shipped_policy_holds_both_owner_paths_and_no_three_member_class(self) -> None:
        self.assertFalse(POLICY.admit_ade)
        self.assertEqual(set(POLICY.owner_only), {".mcp.json", ".claude/settings.local.json"})

    def test_the_gate_names_the_policy_so_gates_yml_refuses_a_base_without_it(self) -> None:
        # gates.yml reads the base gate's text for the file's name to tell a gate that needs the policy from one
        # that does not, so a gate that spelled it otherwise would run beside a base with none.
        workflow = (ROOT / ".github" / "workflows" / "gates.yml").read_text(encoding="utf-8")
        self.assertIn("grep -q 'policy\\.yml' \"$dest/locality_gate.py\"", workflow)
        self.assertIn('"policy.yml"', (HERE / "locality_gate.py").read_text(encoding="utf-8"))


def concurrency_keys(workflow: str) -> list[str]:
    """Each `concurrency:` key a workflow sets, at its own level or a job's, comments dropped."""
    return [line.strip() for line in workflow.splitlines()
            if not line.lstrip().startswith("#") and re.match(r"\s*concurrency\s*:", line)]


def workflow_group(workflow: str) -> str:
    """The `group:` value of the workflow-level `concurrency:` block, its continuation lines joined, comments
    dropped; empty with none."""
    lines = [line for line in workflow.splitlines() if not line.lstrip().startswith("#")]
    block_at = next((at for at, line in enumerate(lines) if re.match(r"concurrency\s*:", line)), None)
    if block_at is None:
        return ""
    for at in range(block_at + 1, len(lines)):
        line = lines[at]
        if line[:1].strip():
            break
        if re.match(r"\s+group\s*:", line):
            indent = len(line) - len(line.lstrip())
            group = [line]
            for rest in lines[at + 1:]:
                if rest.strip() and len(rest) - len(rest.lstrip()) <= indent:
                    break
                group.append(rest)
            return " ".join(part.strip() for part in group)
    return ""


def rerun_cancels_newest(workflow: str) -> bool:
    """Whether a rerun of an older head's run could share, and so cancel, the newest head's run's group: true
    unless the workflow sets no group, or one workflow-level group whose key gives a rerun its own run's id."""
    keys = concurrency_keys(workflow)
    group = workflow_group(workflow)
    return bool(keys) and (keys != ["concurrency:"]
                           or not re.search(r"github\.run_attempt\s*!=\s*'1'\s*&&[^|]*github\.run_id", group))


# The form `ci.yml`'s `concurrency:` group takes: a rerun's group is keyed by its own run.
RERUN_KEYED_GROUP = (
    "concurrency:\n  group: >-\n    gates-${{ github.ref }}${{\n"
    "    github.run_attempt != '1' && format('-{0}', github.run_id) || '' }}\n"
    "  cancel-in-progress: true\n\njobs:\n  gates:\n    runs-on: ubuntu-latest\n")


class TheGatesConcurrency(unittest.TestCase):
    """A rerun of an older head never shares the newest head's gates.yml group: a cancelled run leaves its gates
    unposted and the merge refused. No group holds this, and so does one a rerun keys by its run."""

    def test_the_shipped_gate_lets_no_rerun_cancel_the_newest_head(self) -> None:
        workflow = (ROOT / ".github" / "workflows" / "gates.yml").read_text(encoding="utf-8")
        self.assertIn("edited", workflow)
        self.assertFalse(rerun_cancels_newest(workflow))

    def test_no_group_cancels_nothing(self) -> None:
        self.assertFalse(rerun_cancels_newest("on:\n  pull_request:\n# No concurrency group here.\njobs: {}\n"))

    def test_a_group_a_rerun_keys_by_its_run_passes(self) -> None:
        self.assertFalse(rerun_cancels_newest(RERUN_KEYED_GROUP))

    def test_a_group_a_rerun_shares_is_refused(self) -> None:
        workflow = "concurrency:\n  group: gate-${{ github.event.pull_request.number }}\n  cancel-in-progress: true\n"
        self.assertTrue(rerun_cancels_newest(workflow))

    def test_a_run_id_outside_the_group_does_not_key_it(self) -> None:
        workflow = ("concurrency:\n  group: gates-${{ github.ref }}\n  # github.run_id\n"
                    "jobs:\n  gates:\n    env:\n      RUN: ${{ github.run_id }}\n")
        self.assertTrue(rerun_cancels_newest(workflow))

    def test_a_run_id_beside_the_group_does_not_key_it(self) -> None:
        workflow = ("concurrency:\n  group: gates-${{ github.ref }}\n  cancel-in-progress: "
                    "${{ github.run_attempt != '1' && github.run_id != '' }}\n")
        self.assertTrue(rerun_cancels_newest(workflow))

    def test_a_group_that_keys_the_first_attempt_by_its_run_is_refused(self) -> None:
        self.assertTrue(rerun_cancels_newest(RERUN_KEYED_GROUP.replace("!= '1'", "== '1'")))

    def test_a_job_level_group_is_refused(self) -> None:
        self.assertTrue(rerun_cancels_newest(RERUN_KEYED_GROUP + "    concurrency: gate\n"))

    def test_a_workflow_level_group_is_named(self) -> None:
        workflow = "concurrency:\n  group: gate-${{ github.event.pull_request.number }}\n  cancel-in-progress: true\n"
        self.assertEqual(["concurrency:"], concurrency_keys(workflow))

    def test_a_job_level_group_is_named(self) -> None:
        workflow = "jobs:\n  gate:\n    concurrency: gate\n    runs-on: ubuntu-latest\n"
        self.assertEqual(["concurrency: gate"], concurrency_keys(workflow))

    def test_a_comment_naming_a_group_is_not_one(self) -> None:
        self.assertEqual([], concurrency_keys("# No concurrency group here.\n  # concurrency: gate\n"))


if __name__ == "__main__":
    unittest.main()
