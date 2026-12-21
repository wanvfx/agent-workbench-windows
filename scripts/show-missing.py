# For each key the code calls but the tables lack, prints the hunk that
# introduced it: the removed English lines and the added lines that carry the
# key. The translator needs the sentence, and the diff is where it still is.
#
# Run: py -3 scripts/show-missing.py
import json
import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
CALL = re.compile(r"""\b(?:t|tNow)\(\s*["']([A-Za-z][\w.-]*)["']""")


def main() -> int:
    en = json.loads((ROOT / "web/src/i18n/en.json").read_text(encoding="utf-8"))
    diff = subprocess.run(
        ["git", "diff", "--unified=3", "--", "web/src"],
        cwd=ROOT,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
    ).stdout
    missing = set()
    for path in (ROOT / "web/src").rglob("*.tsx"):
        if path.name.endswith(".test.tsx"):
            continue
        for m in CALL.finditer(path.read_text(encoding="utf-8", errors="replace")):
            if m.group(1) not in en:
                missing.add(m.group(1))
    hunk: list[str] = []
    cur = ""
    for line in diff.splitlines():
        if line.startswith("diff --git"):
            cur = line.split(" b/")[-1]
        if line.startswith("@@"):
            if hunk:
                _emit(cur, hunk, missing)
            hunk = []
        elif line.startswith(("+", "-")) or (hunk and not line.startswith(("---", "+++"))):
            hunk.append(line)
    if hunk:
        _emit(cur, hunk, missing)
    return 0


def _emit(path: str, hunk: list[str], missing: set[str]) -> None:
    keys = set()
    for line in hunk:
        if line.startswith("+"):
            keys.update(CALL.findall(line))
    hit = keys & missing
    if not hit:
        return
    print(f"\n=== {path}  [{', '.join(sorted(hit))}]")
    for line in hunk:
        if line.startswith(("-", "+")):
            print("  " + line[:200])


if __name__ == "__main__":
    sys.exit(main())
