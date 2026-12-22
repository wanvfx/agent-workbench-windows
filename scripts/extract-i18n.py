# Prints, for each i18n key, the English text the change replaced. A key on
# its own says nothing about the wording (a translator needs the sentence, not
# the identifier), and the working-tree diff is the only place the wording
# still exists: the source now calls t("key").
#
# Pairs the removed string literals of a hunk with the keys the same hunk adds,
# in order, and prints the result as TSV. Run: py -3 scripts/extract-i18n.py
import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
CALL = re.compile(r"""\b(?:t|tNow)\(\s*["']([A-Za-z][\w.-]*)["']""")
STR = re.compile(r"""["'`]([^"'`\n]{3,300})["'`]""")


def strings(line: str) -> list[str]:
    """The literals of a removed line, minus those that are clearly not UI
    text (a class name, an api path, a css token)."""
    out = []
    for m in STR.finditer(line):
        s = m.group(1)
        if not s.strip():
            continue
        if re.match(r"^(\.{1,2}/|/api/|/assets/|[a-z-]+ [a-z-]+$|[\w-]+$)", s):
            continue
        out.append(s)
    return out


def main() -> int:
    diff = subprocess.run(
        ["git", "diff", "--unified=0", "--", "web/src"],
        cwd=ROOT,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
    ).stdout
    seen: dict[str, str] = {}
    removed: list[str] = []
    added_keys: list[str] = []
    def flush() -> None:
        _pair(removed, added_keys, seen)
        removed.clear()
        added_keys.clear()
    for line in diff.splitlines():
        # A hunk boundary is the @@ line (unified=0 has no blank lines inside
        # a hunk), and a file header ends the previous file's last hunk.
        if line.startswith("@@") or line.startswith("--- ") or line.startswith("+++ ") or line.startswith("diff --git"):
            flush()
            continue
        if line.startswith("-"):
            removed.extend(strings(line[1:]))
        elif line.startswith("+"):
            added_keys.extend(CALL.findall(line))
    flush()
    for key in sorted(seen):
        print(f"{key}\t{seen[key]}")
    return 0


def _pair(removed: list[str], keys: list[str], seen: dict[str, str]) -> None:
    # One string replaced by one key, in order. The subagent usually put each
    # literal on its own line, so the counts match; when they do not, the run
    # is skipped rather than guessed.
    if len(removed) == len(keys):
        for key, text in zip(keys, removed):
            seen.setdefault(key, text)
    elif len(removed) == len(keys) * 2:
        # an aria-label/title pair per key
        for i, key in enumerate(keys):
            seen.setdefault(key, removed[i * 2])


if __name__ == "__main__":
    sys.exit(main())
