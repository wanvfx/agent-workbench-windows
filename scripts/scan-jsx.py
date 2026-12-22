# Lists what a person actually reads in each component: JSX text nodes and the
# attributes a screen reader or a tooltip shows (aria-label, title, placeholder,
# alt). CSS class names, api paths and identifiers are not listed.
#
# Run: py -3 scripts/scan-jsx.py [--all]
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SRC = ROOT / "web" / "src"

# JSX text: >text< or >text{ ... } on one line, or a line that is only text
# between tags. A tag line starts with < and is skipped.
TAG = re.compile(r"<[^>]*>")
ATTR = re.compile(r"""(?:aria-label|title|placeholder|alt)\s*=\s*["']([^"']{2,240})["']""")
# A JSX text node between > and <: only the part that is a sentence.
BETWEEN = re.compile(r">([^<>{}]{2,240})<")


def strip_comments(text: str) -> str:
    out = []
    i, n = 0, len(text)
    while i < n:
        ch = text[i]
        if ch in "'\"`":
            q = ch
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
                if c == q:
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


def looks_ui(s: str) -> bool:
    s = s.strip()
    if not s:
        return False
    # all lowercase with a dash is a class or an id
    if re.fullmatch(r"[a-z0-9 _.-]+", s) and " " not in s:
        return False
    # a path, a url, an api route
    if re.match(r"^(\.{1,2}/|/api/|https?:|[\w-]+/[\w-]+)", s):
        return False
    return True


def main(argv: list[str]) -> int:
    total = 0
    for path in sorted(SRC.rglob("*")):
        if path.suffix != ".tsx" or path.name.endswith(".test.tsx"):
            continue
        text = strip_comments(path.read_text(encoding="utf-8", errors="replace"))
        found: list[str] = []
        for m in ATTR.finditer(text):
            s = m.group(1).strip()
            if looks_ui(s):
                found.append(f"{m.group(0)[:28]} = {s!r}")
        # JSX text between tags, per line to keep line numbers meaningful
        for line in text.splitlines():
            for m in BETWEEN.finditer(line):
                s = m.group(1).strip()
                if looks_ui(s) and re.search(r"[A-Za-z]{2}", s):
                    found.append(f"text: {s!r}")
        if not found:
            continue
        rel = path.relative_to(SRC.parent)
        print(f"\n## {rel} ({len(found)})")
        for s in (found if "--all" in argv else found[:30]):
            print(f"  {s}")
        total += len(found)
    print(f"\n-- {total} candidates")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
