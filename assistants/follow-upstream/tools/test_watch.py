# /// script
# requires-python = ">=3.11"
# dependencies = []
# ///
"""Tests for watch.py: no network, no git, no real state file.

The two seams watch.watch() takes stand in for the outside world: a fake
remote (an `ls-remote`) and a fake latest-release answer. Every test runs on a
temporary folder, so a test never touches this assistant's own state.

    uv run tools/test_watch.py          (or: python tools/test_watch.py)
"""

from __future__ import annotations

import io
import json
import sys
import tempfile
import unittest
from contextlib import redirect_stderr, redirect_stdout
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))
import watch  # noqa: E402

OLD = "1a2b3c4d5e6f7a8b9c0d1e2f3a4b5c6d7e8f9012"
NEW = "301f9bba93e23b00fe4ac1501849c2486eb25f68"


class FakeRemote:
    """What `Remote(...).load()` and its commit questions answer: the commits
    a run would see are those made after the commit it asks about."""

    def __init__(self, sha: str, after: dict[str, list[str]] | None = None) -> None:
        self.sha = sha
        self.after = after or {}

    def load(self) -> "FakeRemote":
        return self

    def subject(self, sha: str) -> str:
        return SUBJECTS.get(sha, "a commit")

    def new_commits(self, seen: str, head: str) -> list[str]:
        if head.startswith(seen) or seen.startswith(head):
            return []
        return self.after.get(seen, [])[:]


SUBJECTS = {NEW: "fix(codex): keep a stop after the turn ended", OLD: "an older commit"}


def release(tag: str = "", name: str = "", body: str = ""):
    return lambda repo: {"tag": tag, "name": name, "body": body}


class WatchTest(unittest.TestCase):
    def setUp(self) -> None:
        self.tmp = tempfile.TemporaryDirectory()
        self.state = Path(self.tmp.name) / "seen.json"

    def tearDown(self) -> None:
        self.tmp.cleanup()

    def run_watch(self, remote: FakeRemote, release_factory, repo: str = "o/r") -> list[str]:
        return watch.watch(
            repo=repo,
            branch="main",
            state_path=self.state,
            git="git-not-needed",
            remote_factory=lambda *args: remote,
            release_factory=release_factory,
        )

    def seen(self) -> dict:
        return json.loads(self.state.read_text(encoding="utf-8"))

    def test_first_run_reports_where_it_starts_and_remembers(self) -> None:
        lines = self.run_watch(FakeRemote(NEW), release("v0.7.78"))
        self.assertEqual(lines, ["First look o/r main 301f9bb v0.7.78: seen from here on"])
        self.assertEqual(self.seen()["repos"]["o/r"], {"commit": NEW, "tag": "v0.7.78"})

    def test_nothing_new_prints_nothing(self) -> None:
        self.run_watch(FakeRemote(NEW), release("v0.7.78"))
        lines = self.run_watch(FakeRemote(NEW), release("v0.7.78"))
        self.assertEqual(lines, [])

    def test_new_release_tag_is_reported_with_its_notes(self) -> None:
        self.run_watch(FakeRemote(NEW), release("v0.7.78"))
        lines = self.run_watch(
            FakeRemote(NEW),
            release("v0.7.79", "v0.7.79", "### Added\n- a preview tab list\n\nFull Changelog: v0.7.78...v0.7.79"),
        )
        self.assertEqual(lines, ["Tag v0.7.79", "  ### Added / - a preview tab list"])
        self.assertEqual(self.seen()["repos"]["o/r"]["tag"], "v0.7.79")

    def test_new_commit_without_a_new_tag_is_reported_once(self) -> None:
        self.run_watch(FakeRemote(OLD), release("v0.7.78"))
        remote = FakeRemote(NEW, after={OLD: [NEW]})
        lines = self.run_watch(remote, release("v0.7.78"))
        self.assertEqual(
            lines, ["Commit 301f9bb fix(codex): keep a stop after the turn ended"]
        )
        # The same commit is not news twice, and the tag has not moved.
        self.assertEqual(self.run_watch(remote, release("v0.7.78")), [])
        self.assertEqual(self.seen()["repos"]["o/r"]["tag"], "v0.7.78")

    def test_several_new_commits_are_newest_first(self) -> None:
        third = "9f8e7d6c5b4a39281706f5e4d3c2b1a09f8e7d6c"
        self.run_watch(FakeRemote(OLD), release("v0.7.78"))
        remote = FakeRemote(NEW, after={OLD: [NEW, third]})
        lines = self.run_watch(remote, release("v0.7.78"))
        self.assertEqual(lines, [
            "Commit 301f9bb fix(codex): keep a stop after the turn ended",
            "Commit 9f8e7d6 a commit",
        ])
        self.assertEqual(self.seen()["repos"]["o/r"]["commit"], NEW)

    def test_offline_reports_one_error_and_marks_nothing_seen(self) -> None:
        self.run_watch(FakeRemote(NEW), release("v0.7.78"))
        before = self.seen()

        def offline(*args):
            raise watch.Unknown("cannot reach https://api.github.com: offline")

        with self.assertRaises(watch.Unknown):
            watch.watch(
                repo="o/r",
                state_path=self.state,
                remote_factory=offline,
                release_factory=release("v0.7.79"),
            )
        self.assertEqual(self.seen(), before)

    def test_main_reports_failure_on_stderr_and_exits_1(self) -> None:
        argv = ["--repo", "o/r", "--state", str(self.state)]
        original = watch.Remote
        watch.Remote = lambda *args: (_ for _ in ()).throw(watch.Unknown("offline"))
        out, err = io.StringIO(), io.StringIO()
        try:
            with redirect_stdout(out), redirect_stderr(err):
                code = watch.main(argv)
        finally:
            watch.Remote = original
        self.assertEqual(code, 1)
        self.assertEqual(out.getvalue(), "")
        self.assertIn("watch: offline; nothing was marked as seen", err.getvalue())

    def test_main_prints_nothing_new_to_stdout_on_a_quiet_run(self) -> None:
        self.run_watch(FakeRemote(NEW), release("v0.7.78"))
        original_remote, original_release = watch.Remote, watch.latest_release
        watch.Remote = lambda *args: FakeRemote(NEW)
        watch.latest_release = release("v0.7.78")
        argv = ["--repo", "o/r", "--state", str(self.state)]
        out = io.StringIO()
        try:
            with redirect_stdout(out), redirect_stderr(io.StringIO()):
                code = watch.main(argv)
        finally:
            watch.Remote, watch.latest_release = original_remote, original_release
        self.assertEqual(code, 0)
        self.assertEqual(out.getvalue(), "")

    def test_newest_tag_is_compared_as_numbers(self) -> None:
        self.assertEqual(
            max(["v0.7.9", "v0.7.10", "v0.7.78"], key=watch.tag_key), "v0.7.78"
        )
        self.assertEqual(max(["v0.9.9", "v0.10.0"], key=watch.tag_key), "v0.10.0")
        self.assertEqual(max(["nightly", "v1.0.0"], key=watch.tag_key), "v1.0.0")

    def test_missing_state_file_is_a_first_run_not_a_failure(self) -> None:
        self.assertFalse(self.state.exists())
        lines = self.run_watch(FakeRemote(NEW), release())
        self.assertIn("no release tag", lines[0])
        self.assertTrue(self.state.exists())

    def test_unreadable_state_file_starts_a_first_look(self) -> None:
        self.state.write_text("{not json", encoding="utf-8")
        lines = self.run_watch(FakeRemote(NEW), release("v0.7.78"))
        self.assertTrue(lines[0].startswith("First look"))

    def test_paths_that_matter_are_the_ones_a_port_follows(self) -> None:
        self.assertTrue(watch.path_matters("docs/architecture.md"))
        self.assertTrue(watch.path_matters("web/src/transcript/records.test.ts"))
        self.assertFalse(watch.path_matters("packaging/deb/control"))
        self.assertTrue(watch.path_matters("internal/workbench/manager.go"))


if __name__ == "__main__":
    unittest.main(verbosity=2)
