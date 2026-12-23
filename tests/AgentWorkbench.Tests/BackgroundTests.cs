using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// BackgroundTests covers what a background run leaves behind: its own state/
// and log.md are committed, anything it changed outside them is put back and
// named in blocked, and the commit can be reverted.
public sealed class BackgroundTests : IDisposable
{
    private readonly string dir;
    private readonly string repo;
    private readonly Store store;

    public BackgroundTests()
    {
        dir = Path.Combine(Path.GetTempPath(), "aw-bg-test-" + Guid.NewGuid().ToString("N"));
        repo = Path.Combine(dir, "assistants");
        Directory.CreateDirectory(Path.Combine(repo, "mail", "state"));
        Directory.CreateDirectory(Path.Combine(repo, "shared", "wiki"));
        store = new Store(Path.Combine(dir, "workbench.db"));
        File.WriteAllText(Path.Combine(repo, "mail", "AGENTS.md"), "rules v1\n");
        File.WriteAllText(Path.Combine(repo, "mail", "state", "loops.md"), "loops v1\n");
        Git("init", "-q", "-b", "main");
        Git("add", "-A");
        Git("-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "seed");
    }

    private System.Diagnostics.ProcessStartInfo GitStart(params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("git")
        {
            WorkingDirectory = repo,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    private void Git(params string[] args)
    {
        using var p = System.Diagnostics.Process.Start(GitStart(args))!;
        p.WaitForExit();
    }

    private string GitOut(params string[] args)
    {
        using var p = System.Diagnostics.Process.Start(GitStart(args))!;
        var text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return text.Trim();
    }

    private JsonObject NewChange() => new()
    {
        ["id"] = "c1",
        ["assistant"] = "mail",
        ["kind"] = "ingest",
        ["title"] = "Mail chat",
        ["status"] = "running",
        ["started"] = "2026-12-23T10:00:00Z",
    };

    [Fact]
    public void Its_own_files_are_committed()
    {
        File.WriteAllText(Path.Combine(repo, "mail", "state", "loops.md"), "loops v2\n");
        File.WriteAllText(Path.Combine(repo, "mail", "log.md"), "## entry\n");
        File.WriteAllText(Path.Combine(repo, "shared", "wiki", "index.md"), "wiki\n");
        var change = NewChange();
        store.SaveChange(change);
        Background.Finish(store, change, repo);
        Assert.Equal("done", (string)change["status"]!);
        var commit = (string)change["commit"]!;
        Assert.NotEmpty(commit);
        var files = ((JsonArray)change["files"]!).Select(f => (string)f!).ToArray();
        Assert.Contains("mail/state/loops.md", files);
        Assert.Contains("mail/log.md", files);
        Assert.Contains("shared/wiki/index.md", files);
        Assert.Equal(commit, GitOut("rev-parse", "HEAD"));
        Assert.Null(change["blocked"]);
    }

    [Fact]
    public void Changes_outside_its_own_places_are_undone_and_named()
    {
        File.WriteAllText(Path.Combine(repo, "mail", "AGENTS.md"), "edited by the run\n");
        File.WriteAllText(Path.Combine(repo, "new-file.txt"), "new\n");
        File.WriteAllText(Path.Combine(repo, "mail", "state", "loops.md"), "loops v2\n");
        var change = NewChange();
        store.SaveChange(change);
        Background.Finish(store, change, repo);
        Assert.Equal("failed", (string)change["status"]!);
        var blocked = ((JsonArray)change["blocked"]!).Select(f => (string)f!).ToArray();
        Assert.Contains("mail/AGENTS.md", blocked);
        Assert.Contains("new-file.txt", blocked);
        Assert.Equal("rules v1", File.ReadAllText(Path.Combine(repo, "mail", "AGENTS.md")).Trim());
        Assert.False(File.Exists(Path.Combine(repo, "new-file.txt")));
        Assert.Equal("loops v2", File.ReadAllText(Path.Combine(repo, "mail", "state", "loops.md")).Trim());
    }

    [Fact]
    public void Undo_reverts_the_commit_and_marks_it()
    {
        File.WriteAllText(Path.Combine(repo, "mail", "state", "loops.md"), "loops v2\n");
        var change = NewChange();
        store.SaveChange(change);
        Background.Finish(store, change, repo);
        Assert.Equal("done", (string)change["status"]!);
        var (undone, error) = Background.Undo(store, "c1", repo);
        Assert.Null(error);
        Assert.Equal("undone", (string)undone!["status"]!);
        Assert.NotEmpty((string)undone["reverted"]!);
        Assert.Equal("loops v1", File.ReadAllText(Path.Combine(repo, "mail", "state", "loops.md")).Trim());
    }

    [Fact]
    public void Undo_without_a_commit_is_refused()
    {
        var change = NewChange();
        change["status"] = "failed";
        store.SaveChange(change);
        var (_, error) = Background.Undo(store, "c1", repo);
        Assert.NotNull(error);
    }

    [Fact]
    public void The_summary_is_the_last_line_starting_Summary_or_the_last_line()
    {
        Assert.Equal("changed two files", Background.SummaryOf("did things\nSummary: changed two files\n"));
        Assert.Equal("last words", Background.SummaryOf("a\nlast words\n"));
    }

    [Fact]
    public void A_run_cut_short_by_a_restart_is_failed_on_start()
    {
        var change = NewChange();
        store.SaveChange(change);
        Background.EndOpen(store);
        Assert.Equal("failed", (string)store.GetChange("c1")!["status"]!);
        Assert.Contains("stopped", (string)store.GetChange("c1")!["error"]!, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        store.Dispose();
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }
}