# Lists the page's user-facing English strings, so web/src/i18n/*.json can be
# written from what the code actually says rather than from memory.
#
# It reads .tsx/.ts under web/src, drops comments, drops strings that are CSS
# classes, keys, paths or identifiers, and prints what is left grouped by file.
# Run: py -3 scripts/scan-strings.py [--all]
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent / "web" / "src"

# Strings that are never shown to a person.
NOT_UI = re.compile(
    r"""^(
        |[a-z-]+(/[a-z-]+)*              # css class lists
        |/[\w./:-]*                        # paths and urls
        |[\w.-]+@[\w.-]+                   # an address
        |[A-Z_]+                           # a constant name
        |\d+(\.\d+)?(px|em|rem|%|s|ms)?    # numbers
        |[a-z][a-zA-Z0-9]*                 # a single css-ish token
    )$""",
    re.X,
)

# A string that is a sentence: has a space and a letter, or ends like one.
SENTENCE = re.compile(r"[A-Za-z][A-Za-z ,'—–\-]*[a-z][.?!…:]?$")

# A literal in the source: '<body>', "<body>", or `...`.
LITERAL = re.compile(r"""(?P<q>['"`])(?P<body>(?:\\.|(?!\1)[^\\]){2,240})(?P=q)""")


def strip_comments(text: str) -> str:
    """Removes // and /* */ comments, leaving strings alone."""
    out = []
    i, n = 0, len(text)
    while i < n:
        ch = text[i]
        if ch in "'\"`":
            quote = ch
            out.append(ch)
            i += 1
            while i < n:
                c = text[i]
                out.append(c)
                if c == "\\" and i + 1 < n:
                    out.append(text[i + 1])
                    i += 2
                    continue
                i += 1
                if c == quote:
                    break
            continue
        if text.startswith("//", i):
            j = text.find("\n", i)
            i = n if j < 0 else j
            continue
        if text.startswith("/*", i):
            j = text.find("*/", i + 2)
            i = n if j < 0 else j + 2
            continue
        out.append(ch)
        i += 1
    return "".join(out)


def ui_strings(path: Path) -> list[str]:
    text = strip_comments(path.read_text(encoding="utf-8", errors="replace"))
    # Import specifiers and module paths are never shown: drop every quoted
    # string on a line that is part of an import, so the list is only UI text.
    lines = []
    for line in text.split("\n"):
        s = line.lstrip()
        if s.startswith(("import ", "export ", "} from ", "from ")) or " from \"" in line:
            continue
        lines.append(line)
    text = "\n".join(lines)
    seen: list[str] = []
    for m in LITERAL.finditer(text):
        body = m.group("body")
        # JSX text and template text can be long; a UI string is one line.
        if "\n" in body or not body.strip():
            continue
        s = body.strip()
        # Module paths, urls, css and identifiers are not UI text.
        if re.match(r"^(\.{1,2}/|https?:|/api/|/assets/|@/|[\w-]+/[\w-]+)", s):
            continue
        if NOT_UI.match(s):
            continue
        if not SENTENCE.search(s) and not s[0].isupper():
            continue
        if len(s.split()) < 2 and not re.search(r"[.?!]", s):
            continue
        if s not in seen:
            seen.append(s)
    return seen


def main(argv: list[str]) -> int:
    everything = "--all" in argv
    total = 0
    for path in sorted(ROOT.rglob("*")):
        if path.suffix not in (".ts", ".tsx"):
            continue
        if path.name.endswith((".test.ts", ".test.tsx")):
            continue
        strings = ui_strings(path)
        if not strings:
            continue
        rel = path.relative_to(ROOT.parent)
        print(f"\n## {rel}  ({len(strings)})")
        for s in strings if everything else strings[:14]:
            print(f'  - {s}')
        total += len(strings)
    print(f"\n-- {total} candidate strings")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
