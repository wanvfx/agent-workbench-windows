#!/usr/bin/env python3
"""Compare UPSTREAM.md's pinned commit with upstream's main head and release.

Reads `repo:` and `pinned:` from UPSTREAM.md at the repository root, asks
GitHub for the repository's main head commit and its latest release tag, and
says whether this client has something to follow.

Output, one line:
  upstream <sha> <tag> (pinned <sha>)   main moved, or a release came after the pin
  upstream current <sha>                nothing new since the pin (tag not shown)
  (current with the tag: upstream current <sha> <tag>)

`--json` prints the same facts as one JSON object instead, for a script.
The public API allows 60 requests an hour without a token, far more than this
needs; GITHUB_TOKEN is used when it is set, only to raise that limit. Exit
status: 0 when it could compare, 1 when UPSTREAM.md cannot be read or GitHub
cannot be reached.
"""

from __future__ import annotations

import json
import os
import re
import sys
import urllib.error
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
UPSTREAM_MD = ROOT / "UPSTREAM.md"
API = "https://api.github.com"
TIMEOUT = 20

REPO_RE = re.compile(r"^\s*repo:\s*(\S+)\s*$", re.MULTILINE)
PINNED_RE = re.compile(r"^\s*pinned:\s*([0-9a-fA-F]{7,40})\s*$", re.MULTILINE)


class UpstreamError(Exception):
    """UPSTREAM.md is unreadable or GitHub cannot be asked."""


def read_pin(path: Path = UPSTREAM_MD) -> tuple[str, str]:
    """The (repo, pinned sha) named in UPSTREAM.md."""
    try:
        text = path.read_text(encoding="utf-8")
    except OSError as exc:
        raise UpstreamError(f"cannot read {path.name}: {exc}") from exc
    repo = REPO_RE.search(text)
    pinned = PINNED_RE.search(text)
    if repo is None:
        raise UpstreamError(f"{path.name} has no 'repo:' line")
    if pinned is None:
        raise UpstreamError(f"{path.name} has no 'pinned:' line")
    return repo.group(1), pinned.group(1).lower()


def get_json(url: str) -> object:
    """One GitHub API GET, anonymous unless GITHUB_TOKEN is set."""
    request = urllib.request.Request(url)
    request.add_header("User-Agent", "agent-workbench-windows-check-upstream")
    request.add_header("Accept", "application/vnd.github+json")
    token = os.environ.get("GITHUB_TOKEN", "").strip()
    if token:
        request.add_header("Authorization", f"Bearer {token}")
    try:
        with urllib.request.urlopen(request, timeout=TIMEOUT) as response:
            return json.load(response)
    except urllib.error.HTTPError as exc:
        raise UpstreamError(f"{url} answered HTTP {exc.code}") from exc
    except (urllib.error.URLError, TimeoutError, OSError) as exc:
        reason = getattr(exc, "reason", exc)
        raise UpstreamError(f"cannot reach {url}: {reason}") from exc
    except json.JSONDecodeError as exc:
        raise UpstreamError(f"{url} did not answer JSON") from exc


def head_sha(repo: str) -> str:
    """The commit main points at now."""
    data = get_json(f"{API}/repos/{repo}/commits/main")
    sha = data.get("sha") if isinstance(data, dict) else None
    if not isinstance(sha, str):
        raise UpstreamError(f"{repo}: main head has no sha")
    return sha


def latest_release(repo: str) -> str:
    """The latest release's tag, or "" when the repository has none."""
    try:
        data = get_json(f"{API}/repos/{repo}/releases/latest")
    except UpstreamError as exc:
        # 404 is how GitHub answers a repository with no published release.
        if "HTTP 404" in str(exc):
            return ""
        raise
    tag = data.get("tag_name") if isinstance(data, dict) else None
    return tag if isinstance(tag, str) else ""


def compare(repo: str, pinned: str) -> dict[str, object]:
    """What upstream has now, against the pin."""
    head = head_sha(repo)
    tag = latest_release(repo)
    behind = not head.startswith(pinned) and not pinned.startswith(head)
    return {
        "repo": repo,
        "pinned": pinned,
        "head": head,
        "tag": tag,
        "current": not behind,
    }


def line(result: dict[str, object]) -> str:
    """The one line a person reads."""
    head, tag, pinned = result["head"], result["tag"], result["pinned"]
    if result["current"]:
        return f"upstream current {head}"
    return f"upstream {head} {tag} (pinned {pinned})"


def main(argv: list[str]) -> int:
    as_json = "--json" in argv
    try:
        repo, pinned = read_pin()
        result = compare(repo, pinned)
    except UpstreamError as exc:
        print(f"check_upstream: {exc}", file=sys.stderr)
        return 1
    print(json.dumps(result, indent=2) if as_json else line(result))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
