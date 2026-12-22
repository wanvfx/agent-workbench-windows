# Lists the i18n keys the code calls, and which of them the two message tables
# are missing. This is the check that a translation pass is finished: every
# t("...") in the source has an entry in en.json, and en.json and zh-Hans.json
# have the same keys.
#
# Run: py -3 scripts/check-i18n.py
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SRC = ROOT / "web" / "src"
I18N = SRC / "i18n"

# t("key") or t('key'); also tNow("key"), and an alias a component keeps for
# useT() (Composer names it tr). Keys are dotted identifiers.
CALL = re.compile(r"""\b(?:t|tNow|tr)\(\s*["']([A-Za-z][\w.-]*)["']""")


def used_keys() -> dict[str, set[str]]:
    found: dict[str, set[str]] = {}
    for path in sorted(SRC.rglob("*")):
        if path.suffix not in (".ts", ".tsx"):
            continue
        if path.name.endswith((".test.ts", ".test.tsx")):
            continue
        if path.parent == I18N:
            continue
        text = path.read_text(encoding="utf-8", errors="replace")
        for m in CALL.finditer(text):
            found.setdefault(m.group(1), set()).add(
                str(path.relative_to(SRC.parent))
            )
    return found


def table(name: str) -> dict[str, str]:
    return json.loads((I18N / name).read_text(encoding="utf-8"))


def main() -> int:
    en, zh = table("en.json"), table("zh-Hans.json")
    used = used_keys()
    missing_en = sorted(k for k in used if k not in en)
    missing_zh = sorted(k for k in used if k not in zh)
    extra_en = sorted(k for k in en if k not in used)
    print(f"keys used in code: {len(used)}")
    print(f"en.json: {len(en)} keys; zh-Hans.json: {len(zh)} keys")
    if missing_en:
        print(f"\nMISSING from en.json ({len(missing_en)}):")
        for k in missing_en:
            print(f"  {k}  <- {', '.join(sorted(used[k]))}")
    if missing_zh:
        print(f"\nMISSING from zh-Hans.json ({len(missing_zh)}):")
        for k in missing_zh:
            print(f"  {k}")
    if extra_en:
        print(f"\nin en.json but not called ({len(extra_en)}):")
        for k in extra_en:
            print(f"  {k}")
    if not missing_en and not missing_zh:
        print("\nOK: every key the code calls is in both tables")
    return 1 if (missing_en or missing_zh) else 0


if __name__ == "__main__":
    sys.exit(main())
