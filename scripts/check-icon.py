# Prints the colours the generated icon actually uses, to check it against
# the project's palette (Logo.tsx: Claude #dd6d45, Codex #3f4955, Antigravity
# #4b6ee9, the bench #171717). Run after scripts/make-icon.py.
import sys
from collections import Counter
from pathlib import Path

from PIL import Image

PNG = Path(__file__).resolve().parent.parent / "src" / "AgentWorkbench" / "Assets" / "app.png"

WANT = {
    (0xDD, 0x6D, 0x45): "Claude",
    (0x3F, 0x49, 0x55): "Codex",
    (0x4B, 0x6E, 0xE9): "Antigravity",
    (0x17, 0x17, 0x17): "bench",
}


def main() -> int:
    im = Image.open(PNG).convert("RGBA")
    counts: Counter[tuple[int, int, int]] = Counter()
    for y in range(im.height):
        for x in range(im.width):
            r, g, b, a = im.getpixel((x, y))
            if a > 200:
                counts[(r, g, b)] += 1
    print(f"{PNG.name}: {len(counts)} opaque colours")
    total = sum(counts.values())
    for colour, n in counts.most_common(8):
        name = WANT.get(colour, "?")
        print(f"  rgb{colour} {name:<12} {n:>6} px  {100 * n / max(total, 1):5.1f}%")
    missing = [name for colour, name in WANT.items() if colour not in counts]
    if missing:
        print("MISSING:", ", ".join(missing))
        return 1
    print("all four palette colours present")
    return 0


if __name__ == "__main__":
    sys.exit(main())
