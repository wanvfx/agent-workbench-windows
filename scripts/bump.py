#!/usr/bin/env python3
"""Move the upstream pin in UPSTREAM.md, and optionally the client version.

Two calls are accepted, because two callers exist and neither should have to
know the other's habit:

    python scripts/bump.py --pin <sha> --tag <tag> [--version <ver>]
    python scripts/bump.py <version> [--pin <sha>]

Changes UPSTREAM.md's `pinned:`, `pinned-tag:` and `followed-at:` (today), and
sets `<WorkbenchVersion>` in Directory.Build.props when a version is given --
the key is inserted when missing. Prints each file it changed, and never
commits: the caller decides whether the change becomes a developer's commit or
a pull request, and a script that committed would make the follow workflow's
own commit trigger itself. Exit status 0 when both files are as asked, 1 on a
bad argument or an unreadable file.
"""

from __future__ import annotations

import re
import sys
from datetime import date
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
UPSTREAM_MD = ROOT / "UPSTREAM.md"
PROPS = ROOT / "Directory.Build.props"

VERSION_RE = re.compile(r"^\d+\.\d+\.\d+(?:\.\d+)?$")
SHA_RE = re.compile(r"^[0-9a-fA-F]{7,40}$")
TAG_RE = re.compile(r"^v\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]+)?$")
VERSION_RE_PROPS = re.compile(r"(<WorkbenchVersion\b[^>]*>)([^<]*)(</WorkbenchVersion>)")
# A metadata line: the block is the leading run of these, nothing else.
META_LINE = re.compile(r"^([a-z][a-z0-9-]*):\s*\S")


def usage() -> str:
    return (
        "usage: bump.py --pin <sha> --tag <tag> [--version <ver>]\n"
        "       bump.py <version> [--pin <sha>]"
    )


def split_meta(text: str) -> tuple[list[str], str]:
    """Split UPSTREAM.md into its leading metadata lines and the rest.

    Only the leading run of `key: value` lines is the metadata block; the first
    heading, blank line or prose ends it. Splitting on "\\n" alone (not
    str.splitlines()) matters: splitlines() also breaks on \\u2028 and \\x0b, so
    the remainder would be rejoined with different bytes than it was read with.
    """
    lines = text.split("\n")
    block_end = 0
    for index, line in enumerate(lines):
        if not META_LINE.match(line):
            break
        block_end = index + 1
    head = lines[:block_end]
    tail = "\n".join(lines[block_end:])
    return head, tail


def upsert_field(text: str, key: str, value: str) -> str:
    """Set `key: value` in the metadata block, appending it when the key is new.

    An update in place keeps the diff to the one line that changed, and a file
    written before `pinned-tag:`/`followed-at:` existed gains the line inside
    the block instead of losing the value. The remainder of the file is echoed
    back byte for byte, so prose that happens to look like markup (a
    `[x](url)` link) is never reflowed or re-escaped.
    """
    head, tail = split_meta(text)
    field = re.compile(rf"^{re.escape(key)}\s*:")
    for index, line in enumerate(head):
        if field.match(line):
            head[index] = f"{key}: {value}"
            break
    else:
        head.append(f"{key}: {value}")
    return "\n".join(head) + "\n" + tail


def set_pin(text: str, sha: str) -> tuple[str, bool]:
    """UPSTREAM.md with pinned: <sha>; the flag says whether it changed."""
    current = re.search(r"^\s*pinned:\s*(\S+)\s*$", text, re.MULTILINE)
    if current is not None and current.group(1).lower() == sha.lower():
        return text, False
    updated = text if current is not None else text
    updated = upsert_field(updated, "pinned", sha.lower())
    return updated, True


def set_tag(text: str, tag: str) -> tuple[str, bool]:
    """UPSTREAM.md with pinned-tag: <tag>; the flag says whether it changed."""
    current = re.search(r"^\s*pinned-tag:\s*(\S+)\s*$", text, re.MULTILINE)
    if current is not None and current.group(1) == tag:
        return text, False
    return upsert_field(text, "pinned-tag", tag), True


def set_followed_at(text: str, day: str) -> tuple[str, bool]:
    """UPSTREAM.md with followed-at: <day>; the flag says whether it changed."""
    current = re.search(r"^\s*followed-at:\s*(\S+)\s*$", text, re.MULTILINE)
    if current is not None and current.group(1) == day:
        return text, False
    return upsert_field(text, "followed-at", day), True


def set_version(text: str, version: str) -> tuple[str, bool]:
    """Directory.Build.props with WorkbenchVersion set, added when missing.

    The element carries a `Condition="'$(WorkbenchVersion)' == ''"` guard in
    this repo, so it is replaced in place: a second unconditional element would
    let MSBuild take whichever it read last.
    """
    found = VERSION_RE_PROPS.search(text)
    if found is not None:
        if found.group(2) == version:
            return text, False
        start, end = found.span()
        return text[:start] + f"{found.group(1)}{version}{found.group(3)}" + text[end:], True
    key = f"<WorkbenchVersion>{version}</WorkbenchVersion>"
    group = re.search(r"<PropertyGroup>", text)
    if group is None:
        return text.rstrip("\n") + f"\n<PropertyGroup>\n    {key}\n</PropertyGroup>\n", True
    indent = "    "
    after = text[group.end() :]
    first = re.search(r"^([ \t]*)<", after, re.MULTILINE)
    if first is not None:
        indent = first.group(1) or indent
    return text[: group.end()] + f"\n{indent}{key}" + text[group.end() :], True


class Args:
    version: str | None = None
    pin: str | None = None
    tag: str | None = None
    day: str | None = None


def parse(argv: list[str]) -> Args:
    """The arguments; raises ValueError on anything unusable."""
    out = Args()
    i = 0
    while i < len(argv):
        arg = argv[i]
        if arg.startswith("--") and "=" in arg:
            arg, value = arg.split("=", 1)
            argv = argv[:i] + [arg, value] + argv[i + 1 :]
        if arg in ("--pin", "--tag", "--version", "--date"):
            i += 1
            if i >= len(argv):
                raise ValueError(f"{arg} needs a value")
            value = argv[i]
            if arg == "--pin":
                out.pin = value
            elif arg == "--tag":
                out.tag = value
            elif arg == "--version":
                out.version = value
            else:
                out.day = value
        elif arg.startswith("-"):
            raise ValueError(f"unknown option {arg}")
        elif out.version is None:
            out.version = arg
        else:
            raise ValueError(f"unexpected argument {arg}")
        i += 1

    if out.pin is None and out.tag is None and out.version is None:
        raise ValueError("nothing to do")
    if out.version is not None and not VERSION_RE.match(out.version):
        raise ValueError(f"{out.version!r} is not a version like 0.1.7 or 0.7.78.2")
    if out.pin is not None and not SHA_RE.match(out.pin):
        raise ValueError(f"{out.pin!r} is not a commit sha")
    if out.tag is not None and not TAG_RE.match(out.tag):
        raise ValueError(f"{out.tag!r} is not a tag like v0.7.78")
    day = out.day or date.today().isoformat()
    try:
        date.fromisoformat(day)
    except ValueError as exc:
        raise ValueError(f"{day!r} is not a YYYY-MM-DD date") from exc
    out.day = day
    return out


def apply(args: Args, root: Path = ROOT) -> list[str]:
    """Write the files; returns the names of those that changed."""
    changed: list[str] = []

    upstream = root / UPSTREAM_MD.name
    try:
        text = upstream.read_text(encoding="utf-8")
    except OSError as exc:
        raise OSError(f"cannot read {upstream.name}: {exc}") from exc
    original = text
    if args.pin is not None or args.tag is not None:
        if args.tag is not None:
            text, _ = set_tag(text, args.tag)
        if args.pin is not None:
            text, _ = set_pin(text, args.pin)
        # followed-at records when this checkout moved, so it moves with the pin
        # (or the tag, which is the only thing a tag-only bump changes).
        text, _ = set_followed_at(text, args.day or date.today().isoformat())
    if text != original:
        # newline="\n" as we read it: UPSTREAM.md is declared text eol=lf in
        # .gitattributes, so a CRLF working tree must not leak back out.
        upstream.write_text(text, encoding="utf-8", newline="\n")
        changed.append(upstream.name)

    if args.version is not None:
        props = root / PROPS.name
        try:
            text = props.read_text(encoding="utf-8")
        except OSError as exc:
            raise OSError(f"cannot read {props.name}: {exc}") from exc
        updated, did = set_version(text, args.version)
        if did:
            props.write_text(updated, encoding="utf-8", newline="\n")
            changed.append(props.name)

    return changed


def main(argv: list[str]) -> int:
    try:
        args = parse(argv)
    except ValueError as exc:
        print(f"bump: {exc}\n{usage()}", file=sys.stderr)
        return 1
    try:
        changed = apply(args)
    except OSError as exc:
        print(f"bump: {exc}", file=sys.stderr)
        return 1
    if not changed:
        # Idempotent on purpose: re-pinning to the same sha and tag is the
        # normal state of a re-run and must succeed, not fail.
        state = f"{args.version}" if args.version else ""
        if args.pin:
            state += f" at {args.pin[:7]}"
        print(f"bump: nothing to change; already {state.strip()}".rstrip())
        print("bump: no commit made")
        return 0
    for name in changed:
        print(f"changed {name}")
    if args.pin is not None:
        print(f"bump: pinned {args.pin[:7]}" + (f" as {args.tag}" if args.tag else "") + f" on {args.day}")
    elif args.tag is not None:
        print(f"bump: pinned-tag {args.tag} on {args.day}")
    print("bump: no commit made")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
