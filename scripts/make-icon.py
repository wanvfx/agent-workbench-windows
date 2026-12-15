# Generates src/AgentWorkbench/Assets/app.ico from the project's own mark.
#
# The mark is web/public/favicon.svg and web/src/components/Logo.tsx: three
# agents on a bench, 16x9 pixels, each figure its agent's colour. An icon is
# raster, so this draws the same 16x9 grid at 16x upscale into a 256 canvas and
# writes a multi-size .ico (16, 24, 32, 48, 64, 128, 256), so Explorer, the
# taskbar and the window title bar each get a size that is not resampled from
# a bigger one.
#
# Run: py -3 scripts/make-icon.py
import struct
import sys
from pathlib import Path

from PIL import Image, ImageDraw

# The same grids and colours as Logo.tsx. "#" is the bench and is drawn in the
# foreground colour, as the svg draws it with currentColor.
CLAWD = ["CCCCC", "C.C.C", "CCCCC", "CCCCC", ".C.C."]
TILE = ["XXXXX", "XoXXX", "XXoXX", "XoXoX", "XXXXX"]
ARCH = [".AA.", "A..A", "AAAA", "A..A", "A..A"]
BENCH = ["################", ".#............#.", ".#............#."]

# Seats left to right, as Logo.tsx has them.
SEATS = [(CLAWD, 0), (TILE, 6), (ARCH, 12)]
BENCH_Y = 9

# The light-scheme colours from favicon.svg; a pixel mark reads the same in
# both themes, and Explorer may show an icon on either.
COLORS = {
    "C": (0xDD, 0x6D, 0x45, 255),  # Claude, the warm one
    "X": (0x3F, 0x49, 0x55, 255),  # Codex, slate
    "A": (0x4B, 0x6E, 0xE9, 255),  # Antigravity, blue
    "#": (0x17, 0x17, 0x17, 255),  # the bench
    ".": (0, 0, 0, 0),        # nothing
}


def draw(size: int) -> Image.Image:
    """The mark at `size` px square: one canvas, the 16x9 grid centred."""
    # A pixel is as large as fits, leaving one pixel of margin all round and
    # keeping the 16x9 aspect: at 256 that is 14 px per cell.
    cell = max(1, (size - 2) // 16)
    w, h = 16 * cell, 9 * cell
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    ox, oy = (size - w) // 2, (size - h) // 2

    def cell_rect(x: int, y: int) -> None:
        d.rectangle(
            [ox + x * cell, oy + y * cell, ox + (x + 1) * cell - 1, oy + (y + 1) * cell - 1],
            fill=None,
        )

    # The figures, each on its seat.
    for grid, left in SEATS:
        for row, line in enumerate(grid):
            for col, ch in enumerate(line):
                color = COLORS.get(ch, COLORS["."])
                if color[3] == 0:
                    continue
                x, y = left + col, row
                d.rectangle(
                    [ox + x * cell, oy + y * cell, ox + (x + 1) * cell - 1, oy + (y + 1) * cell - 1],
                    fill=color,
                )

    # The bench, under them.
    for row, line in enumerate(BENCH):
        for col, ch in enumerate(line):
            if ch != "#":
                continue
            x, y = col, BENCH_Y + row
            d.rectangle(
                [ox + x * cell, oy + y * cell, ox + (x + 1) * cell - 1, oy + (y + 1) * cell - 1],
                fill=COLORS["#"],
            )
    return img


# The sizes Windows asks for: 16 the title bar and small list, 24 the taskbar
# at 125%, 32 the desktop at 100%, 48 the desktop at 150%, and the rest for the
# large-icon views and the Alt-Tab switcher.
SIZES = [16, 24, 32, 48, 64, 128, 256]


def write_ico(path: Path, frames: list[Image.Image]) -> None:
    """A PNG-compressed .ico: a 6-byte header, 16 bytes an entry, then the
    frames. Every frame is stored as PNG, which every Windows from Vista on
    reads, and keeps the file small for a pixel mark."""
    import io

    blobs = []
    for frame in frames:
        buf = io.BytesIO()
        frame.save(buf, format="PNG", optimize=True)
        blobs.append(buf.getvalue())

    header = struct.pack("<HHH", 0, 1, len(frames))
    offset = 6 + 16 * len(frames)
    entries = b""
    for frame, blob in zip(frames, blobs):
        w = frame.width if frame.width < 256 else 0
        h = frame.height if frame.height < 256 else 0
        entries += struct.pack("<BBBBHHII", w, h, 0, 0, 1, 32, len(blob), offset)
        offset += len(blob)
    path.write_bytes(header + entries + b"".join(blobs))


def main() -> int:
    root = Path(__file__).resolve().parent.parent
    out = root / "src" / "AgentWorkbench" / "Assets" / "app.ico"
    out.parent.mkdir(parents=True, exist_ok=True)
    frames = [draw(s) for s in SIZES]
    write_ico(out, frames)
    # A PNG beside it for anything that wants one (the page's own favicon is
    # the svg; this is for documentation and for a quick look).
    png = out.with_suffix(".png")
    draw(256).save(png, format="PNG")
    print(f"wrote {out} ({out.stat().st_size} bytes, {len(frames)} sizes)")
    print(f"wrote {png} ({png.stat().st_size} bytes)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
