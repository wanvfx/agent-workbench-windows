using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// WarmTests covers the engine started while a new session is written
// (upstream warm.go): one spare at most, taken over by the session that fits,
// and never started for an agent that does not warm.
[Collection("wiki-home")]
public sealed class WarmTests : IDisposable
{
    private readonly string home;
    private readonly string originalHome;
    private readonly string storePath;

    public WarmTests()
    {
        originalHome = Environment.GetEnvironmentVariable("AGENT_WORKBENCH_HOME") ?? "";
        home = Path.Combine(Path.GetTempPath(), "aw-warm-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(home);
        Environment.SetEnvironmentVariable("AGENT_WORKBENCH_HOME", home);
        storePath = Path.Combine(home, "workbench.db");
    }

    // A fake engine program: the tests run where no CLI is installed, and
    // warming is the bookkeeping around it, not the launch.
    private static AgentRun FakeRun(string agent) => new("codex", null);

    private static Manager NewManager(string path)
    {
        Warm.Resolve = FakeRun;
        var store = new Store(path);
        return new Manager(store);
    }

    [Fact]
    public void Does_not_warm_an_agent_that_never_warms()
    {
        using var m = NewManager(storePath);
        m.Warm.New("claude", home, null);
        Assert.Empty(m.Warm.Starting("claude", home).ToArray());
    }

    [Fact]
    public void Ignores_a_folder_that_does_not_exist()
    {
        using var m = NewManager(storePath);
        m.Warm.New("codex", Path.Combine(home, "nope"), null);
        Assert.Empty(m.Warm.Starting("codex", home).ToArray());
    }

    [Fact]
    public void Reports_starting_for_the_spare()
    {
        using var m = NewManager(storePath);
        m.Warm.New("codex", home, null);
        var starting = m.Warm.Starting("codex", home);
        Assert.Equal("starting", (string)starting["phase"]!);
    }

    [Fact]
    public void Take_hands_the_spare_to_a_matching_session()
    {
        using var m = NewManager(storePath);
        m.Warm.New("codex", home, null);
        var taken = m.Warm.Take("codex", home, null);
        Assert.NotNull(taken);
        Assert.Equal("codex", taken!.Session.Agent);
        Assert.Equal(Path.GetFullPath(home), taken.Session.Cwd);
    }

    [Fact]
    public void Take_refuses_a_different_folder()
    {
        using var m = NewManager(storePath);
        m.Warm.New("codex", home, null);
        var other = Path.Combine(home, "other");
        Directory.CreateDirectory(other);
        Assert.Null(m.Warm.Take("codex", other, null));
    }

    [Fact]
    public void Take_is_one_shot()
    {
        using var m = NewManager(storePath);
        m.Warm.New("codex", home, null);
        Assert.NotNull(m.Warm.Take("codex", home, null));
        Assert.Null(m.Warm.Take("codex", home, null));
    }

    [Fact]
    public void A_second_warm_for_another_folder_replaces_the_first()
    {
        using var m = NewManager(storePath);
        m.Warm.New("codex", home, null);
        var other = Path.Combine(home, "other");
        Directory.CreateDirectory(other);
        m.Warm.New("codex", other, null);
        // The first spare is gone: the second one is the only engine kept.
        Assert.Null(m.Warm.Take("codex", home, null));
    }

    [Fact]
    public void Starting_is_empty_for_another_folder()
    {
        using var m = NewManager(storePath);
        m.Warm.New("codex", home, null);
        Assert.Empty(m.Warm.Starting("codex", Path.Combine(home, "elsewhere")).ToArray());
    }

    public void Dispose()
    {
        Warm.Resolve = Agents.RunFor;
        Environment.SetEnvironmentVariable("AGENT_WORKBENCH_HOME", originalHome);
        try
        {
            Directory.Delete(home, true);
        }
        catch (Exception)
        {
        }
    }
}