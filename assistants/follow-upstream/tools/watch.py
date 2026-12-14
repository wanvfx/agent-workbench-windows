#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.11"
# dependencies = []
# ///
"""Report new commits and releases of upstream agent-workbench.

Run by the "Check upstream" routine. Asks GitHub for the latest release
(https://api.github.com/repos/winkidney/agent-workbench/releases/latest) and
for the newest tag with `git ls-remote --tags`, and compares both with the
commit and tag last seen in state/seen.json. Prints one line per new release
or main-branch commit, with that commit's subject; prints nothing when
nothing is new, so the routine wakes nobody.

Nothing that cannot be asked is treated as news. A failure (no network, a
rate limit, no git) prints one line on stderr and exits 1; the seen state is
then left as it was, so the next run reports what this one missed.

    uv run tools/watch.py                       # the default repository
    uv run tools/watch.py --repo owner/name --branch next
    uv run tools/watch.py --upstream ../agent-workbench --verbose

With `--upstream DIR`, an existing checkout is compared as well and what moved
in it is printed (`Changed <path>`, `Removed <path>`): that is a hint for the
architecture comparison, not news.

On Windows `uv run` runs this file through `pythonw`, which has no console:
every message is written to stderr as well as stdout.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import subprocess
import sys
import urllib.error
import urllib.request
from pathlib import Path

HERE = Path(__file__).resolve().parent.parent
API = "https://api.github.com"
HERE_GIT = "https://github.com"
DEFAULT_REPO = "winkidney/agent-workbench"
DEFAULT_BRANCH = "main"
TIMEOUT = 20
MAX_LINES = 20
SEEN_VERSION = 1
SHA_RE = re.compile(r"[0-9a-f]{7,40}")
# Files whose movement says a port is due, in the order a port happens.
WATCHED_PATHS = (
    "docs/architecture.md",
    "docs/verification.md",
    "internal/workbench/manager.go",
    "internal/workbench/assistant.go",
    "internal/workbench/catalog.go",
    "internal/workbench/routine.go",
    "internal/workbench/store.go",
    "internal/workbench/server.go",
    "internal/workbench/agents_setup.go",
    "web/src",
)


class NotFound(Exception):
    """Git normally starts a shallow clone at the tip of a branch, which makes
    every ancestor look absent; that answer is "unknown", not "gone"."""


class Unknown(Exception):
    """A question could not be answered (network, rate limit, bad answer)."""


def say(message: str = "") -> None:
    """A line for the routine: stdout, and stderr for the console-less case."""
    print(message)
    print(message, file=sys.stderr, flush=True)


def fail(message: str) -> int:
    print(f"watch: {message}", file=sys.stderr, flush=True)
    return 1


# ---- git ------------------------------------------------------------------


def run_git(args: list[str], git: str | None = None) -> str:
    """One git command's stdout, or Unknown with the reason git gave."""
    argv = [git or "git", *args]
    env = dict(os.environ, GIT_TERMINAL_PROMPT="0")
    try:
        done = subprocess.run(
            argv, capture_output=True, text=True, timeout=TIMEOUT * 3, env=env
        )
    except FileNotFoundError as exc:
        raise Unknown("git is not on PATH") from exc
    except subprocess.TimeoutExpired as exc:
        raise Unknown(f"{' '.join(args)} timed out") from exc
    if done.returncode != 0:
        reason = (done.stderr or done.stdout).strip().splitlines()
        raise Unknown(f"git {' '.join(args)}: {reason[-1] if reason else 'failed'}")
    return done.stdout


def newest_tag(repo: str, git: str | None = None) -> str:
    """The highest version tag on the remote, compared as numbers."""
    out = run_git(["ls-remote", "--tags", "--refs", f"{HERE_GIT}/{repo}.git"], git)
    tags = []
    for line in out.split():
        if line.startswith("refs/tags/"):
            tags.append(line[len("refs/tags/") :])
    tags = list(dict.fromkeys(tags))  # one spelling each, order kept
    if not tags:
        raise Unknown(f"{repo} has no tags")
    return max(tags, key=tag_key)


def tag_key(tag: str) -> tuple[int, ...]:
    """"v0.10.2" sorts above "v0.9.9"; a tag with no digits in it sorts last."""
    numbers = tuple(int(n) for n in re.findall(r"\d+", tag))
    return numbers if numbers else (-1,)


class Remote:
    """The upstream git repository: HEAD and metadata through one `ls-remote`."""

    def __init__(self, repo: str, branch: str, git: str | None = None) -> None:
        self.repo = repo
        self.branch = branch
        self.git = git
        self.url = f"{HERE_GIT}/{repo}.git"
        self.sha = ""
        self.refs: dict[str, str] = {}

    def load(self) -> "Remote":
        out = run_git(["ls-remote", self.url], self.git)
        name = f"refs/heads/{self.branch}"
        for line in out.splitlines():
            sha, _, ref = line.partition("\t")
            if not SHA_RE.fullmatch(sha):
                continue
            self.refs[ref.strip()] = sha
            if ref.strip() == name:
                self.sha = sha
        if not self.sha:
            raise Unknown(f"{self.repo} has no branch {self.branch}")
        return self

    def exists_locally(self, sha: str) -> bool:
        """Whether this clone has the commit, which a shallow one need not."""
        if not self.git:
            return True
        try:
            run_git(["cat-file", "-e", f"{sha}^{{commit}}"], self.git)
        except Unknown:
            raise NotFound(sha) from None
        return True

    def subject(self, sha: str) -> str:
        try:
            return run_git(["show", "-s", "--format=%s", sha], self.git).strip()
        except Unknown as exc:
            raise Unknown(f"cannot read {sha[:7]}: {exc}") from exc

    def is_ancestor(self, older: str, newer: str) -> bool:
        try:
            run_git(["merge-base", "--is-ancestor", older, newer], self.git)
        except Unknown as exc:
            if "128" in str(exc):
                raise NotFound(older) from None
            raise
        return True

    def new_commits(self, seen: str, head: str) -> list[str]:
        """Commits after `seen`, newest first; [] when head is seen or behind."""
        if head.startswith(seen) or seen.startswith(head):
            return []
        try:
            self.exists_locally(seen)
            if not self.is_ancestor(seen, head):
                return []
            out = run_git(
                ["log", "--format=%H", "--max-count", str(MAX_LINES), f"{seen}..{head}"],
                self.git,
            )
            return [line.strip() for line in out.split() if line.strip()]
        except NotFound:
            # A shallow clone holds only the refs; the API answers instead.
            return api_commits(self.repo, self.branch, seen, head)

    def move(self, base: str | None, head: str) -> tuple[list[str], list[str]]:
        """(changed, removed) paths between two commits of this clone."""
        base = (base or "")[:40]
        try:
            if base:
                self.exists_locally(base)
                if base[:7] == head[:7]:
                    return [], []
                kind = ["--diff-filter=AMRT"]
                out = run_git(["diff", "--name-status", *kind, base, head], self.git)
            else:
                out = run_git(
                    ["ls-tree", "-r", "--name-only", head, "--", *WATCHED_PATHS], self.git
                )
                return [], [line for line in out.splitlines() if line]
        except NotFound:
            return [], []
        changed, removed = [], []
        for line in out.splitlines():
            parts = line.split("\t")
            if len(parts) < 2:
                continue
            path = parts[-1].strip()
            if parts[0].startswith("D"):
                removed.append(path)
            elif path_matters(path):
                changed.append(path)
        return changed, removed


# ---- GitHub ---------------------------------------------------------------

FULL_SHA = re.compile(r"[0-9a-f]{40}(?![0-9a-f])")


def http_json(url: str) -> object:
    """One GitHub API GET; GITHUB_TOKEN is used when it is set."""
    request = urllib.request.Request(url)
    request.add_header("User-Agent", "agent-workbench-follow-upstream")
    request.add_header("Accept", "application/vnd.github+json")
    token = os.environ.get("GITHUB_TOKEN", "").strip()
    if token:
        request.add_header("Authorization", f"Bearer {token}")
    try:
        with urllib.request.urlopen(request, timeout=TIMEOUT) as response:
            return json.load(response)
    except urllib.error.HTTPError as exc:
        if exc.code == 404:
            raise NotFound(url) from None
        raise Unknown(f"{url} answered HTTP {exc.code}") from exc
    except (urllib.error.URLError, TimeoutError, OSError) as exc:
        reason = getattr(exc, "reason", exc)
        raise Unknown(f"cannot reach {url}: {reason}") from exc
    except json.JSONDecodeError:
        raise Unknown(f"{url} did not answer JSON") from None


def latest_release(repo: str) -> dict[str, str]:
    """The latest release's tag and name; none published: empty strings."""
    try:
        data = http_json(f"{API}/repos/{repo}/releases/latest")
    except NotFound:
        return {"tag": "", "name": "", "body": ""}
    if not isinstance(data, dict):
        raise Unknown(f"{repo}: unexpected answer for the latest release")
    return {
        "tag": str(data.get("tag_name") or ""),
        "name": str(data.get("name") or ""),
        "body": str(data.get("body") or ""),
    }


def api_commits(repo: str, branch: str, seen: str, head: str) -> list[str]:
    """The commits that changed, asked of the API (a shallow clone's way)."""
    data = http_json(f"{API}/repos/{repo}/compare/{seen}...{head}")
    if not isinstance(data, dict):
        raise Unknown(f"{repo}: unexpected answer for {seen[:7]}...{head[:7]}")
    shas = [str(item["sha"]) for item in data.get("commits", []) if item.get("sha")]
    if data.get("status") == "identical":
        return []
    if not shas and data.get("status") not in ("ahead", "diverged"):
        # "behind" means head has nothing this run has not seen.
        return []
    return shas[::-1]


def notes_excerpt(body: str, limit: int = 400) -> str:
    """The first lines of a release body that say what changed."""
    lines = [line.strip() for line in body.splitlines() if line.strip()]
    kept = [line for line in lines if not line.lower().startswith("full changelog")][
        :3
    ]
    text = " / ".join(kept)
    return text[:limit] + (" ..." if len(text) > limit else "")


def path_matters(path: str) -> bool:
    return any(
        path == watched or path.startswith(watched + "/") for watched in WATCHED_PATHS
    )


# ---- state ----------------------------------------------------------------


def load_seen(path: Path) -> dict:
    """The state as last written; a missing file is a first run."""
    try:
        text = path.read_text(encoding="utf-8")
    except FileNotFoundError:
        return {"version": SEEN_VERSION, "repos": {}}
    except OSError as exc:
        print(f"watch: cannot read {path.name}: {exc}; starting a first look", file=sys.stderr)
        return {"version": SEEN_VERSION, "repos": {}}
    try:
        data = json.loads(text)
    except json.JSONDecodeError:
        print(f"watch: {path.name} is not JSON; starting a first look", file=sys.stderr)
        return {"version": SEEN_VERSION, "repos": {}}
    if not isinstance(data, dict) or not isinstance(data.get("repos"), dict):
        return {"version": SEEN_VERSION, "repos": {}}
    data.setdefault("version", SEEN_VERSION)
    return data


def save_seen(path: Path, state: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_name(path.name + ".tmp")
    temporary.write_text(
        json.dumps(state, indent=2, sort_keys=True) + "\n", encoding="utf-8"
    )
    temporary.replace(path)


def entry_of(state: dict, repo: str) -> dict:
    """This repository's entry in the state, made and attached when missing."""
    repos = state.setdefault("repos", {})
    entry = repos.get(repo)
    if not isinstance(entry, dict):
        entry = {}
    entry.setdefault("commit", "")
    entry.setdefault("tag", "")
    repos[repo] = entry
    return entry


# ---- the run --------------------------------------------------------------


def watch(
    repo: str = DEFAULT_REPO,
    branch: str = DEFAULT_BRANCH,
    state_path: Path | None = None,
    git: str | None = None,
    remote_factory=None,
    release_factory=None,
) -> list[str]:
    """The lines to report; writes the seen state; raises Unknown on failure.

    `state_path`, `git`, `remote_factory` and `release_factory` are the seams
    the tests use: no network, no real state file.
    """
    path = state_path or (HERE / "state" / "seen.json")
    remote = (remote_factory or Remote)(repo, branch, git).load()
    release = (release_factory or latest_release)(repo)
    state = load_seen(path)
    entry = entry_of(state, repo)
    seen_commit = str(entry.get("commit") or "").strip().lower()
    seen_tag = str(entry.get("tag") or "")

    if not sha_of(seen_commit):
        lines = [first_look(repo, branch, remote.sha[:7], release)]
    else:
        lines = []
        tag = release.get("tag") or ""
        if tag and tag != seen_tag:
            name = (release.get("name") or "").strip()
            lines.append(f"Tag {tag}" + (f" {name}" if name and name != tag else ""))
            excerpt = notes_excerpt(release.get("body") or "")
            if excerpt:
                lines.append(f"  {excerpt}")
        commits = remote.new_commits(seen_commit, remote.sha)
        for number, sha in enumerate(commits):
            subject = remote.subject(sha) if sha_of(sha, 40) else sha
            lines.append(f"Commit {sha[:7]} {subject}")
            if number == MAX_LINES - 1 and len(commits) == MAX_LINES:
                lines.append("  ... more; the next run reports the rest")

    # Everything asked was answered: remember it, so the next run is a delta.
    entry["commit"] = remote.sha
    entry["tag"] = release.get("tag") or seen_tag
    save_seen(path, state)
    return lines


def sha_of(value: str, length: int = 40) -> bool:
    """Whether value could be a commit sha of at least `length` digits."""
    return bool(value) and bool(re.fullmatch(rf"[0-9a-fA-F]{{{length},40}}", value))


def first_look(repo: str, branch: str, commit: str, release: dict[str, str]) -> str:
    tag = release.get("tag") or "no release tag"
    return f"First look {repo} {branch} {commit} {tag}: seen from here on"


def report_move(directory: Path, base: str | None, git: str | None = None) -> list[str]:
    """What moved in a checkout, within the paths a port touches."""
    head = run_git(["rev-parse", "HEAD"], git).strip()
    remote = Remote("", "", git)
    changed, removed = remote.move(base, head)
    lines = [f"Changed {path}" for path in changed]
    lines += [f"Removed {path}" for path in removed]
    return lines


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        prog="watch.py", description="Report new upstream agent-workbench commits and releases."
    )
    parser.add_argument("--repo", default=DEFAULT_REPO, help="owner/name to watch")
    parser.add_argument("--branch", default=DEFAULT_BRANCH, help="branch to follow")
    parser.add_argument(
        "--state", default=None, help="the seen state (default: state/seen.json)"
    )
    parser.add_argument(
        "--upstream", default=None, help="a checkout to compare against the seen commit"
    )
    parser.add_argument("--verbose", action="store_true", help="also report a quiet run")
    args = parser.parse_args(argv)
    path = Path(args.state) if args.state else None
    try:
        lines = watch(args.repo, args.branch, path)
        if args.upstream:
            state = load_seen(path or (HERE / "state" / "seen.json"))
            base = entry_of(state, args.repo).get("commit")
            lines += report_move(Path(args.upstream), base)
    except Unknown as exc:
        return fail(f"{exc}; nothing was marked as seen")
    if not lines:
        if args.verbose:
            say("Nothing new upstream")
        return 0
    print("\n".join(lines), flush=True)
    print("\n".join(lines), file=sys.stderr, flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
