# Finds dotted strings in the page that look like i18n keys but are not in
# en.json: a component may pass one through a table (HOME_SOURCES, FEATURES)
# rather than call t("...") directly, and check-i18n.py only sees direct calls.
#
# Run: py -3 scripts/find-key-like.py
import json
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SRC = ROOT / "web" / "src"
en = json.loads((SRC / "i18n" / "en.json").read_text(encoding="utf-8"))
PAT = re.compile(r'["\']([a-z][a-zA-Z]*\.[a-zA-Z][a-zA-Z0-9]*)["\']')
# Names that look like a key but are a domain name, a css token or a version.
NOT_KEY = re.compile(r"^(e\.g|v\d|www|io\.|com\.|org\.)", re.I)

found: dict[str, list[str]] = {}
for p in sorted(SRC.rglob("*.ts*")):
    if p.name.endswith((".test.ts", ".test.tsx")):
        continue
    if p.parent == SRC / "i18n":
        continue
    text = p.read_text(encoding="utf-8", errors="replace")
    for m in PAT.finditer(text):
        k = m.group(1)
        if k in en or NOT_KEY.match(k):
            continue
        found.setdefault(k, []).append(f"{p.relative_to(SRC)}:{text[:m.start()].count(chr(10)) + 1}")

for k in sorted(found):
    print(f"{k}\t{', '.join(found[k][:3])}")
print(f"\n{len(found)} key-like strings not in en.json")
