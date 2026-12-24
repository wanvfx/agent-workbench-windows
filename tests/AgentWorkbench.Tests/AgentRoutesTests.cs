using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// AgentRoutesTests covers what an agent may ask the workbench for through the
// local API: the schedule of its routine, the target it sends to, and the
// limits (at most every 15 minutes, at most 20 switched on).
public sealed class AgentRoutesTests : IDisposable
{
    private readonly string dir;
    private readonly Manager m;
    private readonly RoutineScheduler s;
    private readonly Assistants assistants;

    public AgentRoutesTests()
    {
        dir = Path.Combine(Path.GetTempPath(), "aw-agentroutes-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        m = new Manager(new Store(Path.Combine(dir, "workbench.db")));
        s = new RoutineScheduler(m);
        assistants = new Assistants(m.Store);
    }

    private static JsonObject Body(string json) => JsonNode.Parse(json)!.AsObject();

    [Fact]
    public void Reads_a_schedule_of_one_kind_only()
    {
        var (w, e) = AgentRoutes.ParseWhen(Body("{\"every\":\"30m\"}"));
        Assert.Null(e);
        Assert.Equal("interval", w!.Kind);
        Assert.Equal(30, w.Minutes);
        Assert.Equal(120, AgentRoutes.ParseWhen(Body("{\"every\":\"2h\"}")).when!.Minutes);
        Assert.NotNull(AgentRoutes.ParseWhen(Body("{\"every\":\"30m\",\"daily\":\"09:00\"}")).error);
        Assert.NotNull(AgentRoutes.ParseWhen(Body("{}")).error);
        Assert.NotNull(AgentRoutes.ParseWhen(Body("{\"every\":\"nope\"}")).error);
        var (daily, de) = AgentRoutes.ParseWhen(Body("{\"daily\":\"09:00\",\"days\":[\"mon\",\"fri\"]}"));
        Assert.Null(de);
        Assert.Equal("daily", daily!.Kind);
        Assert.Equal([1, 5], daily.Days ?? []);
    }

    [Fact]
    public void A_cron_gap_is_measured()
    {
        var gap = AgentRoutes.CronGap("*/10 * * * *", new DateTime(2026, 12, 24, 9, 0, 0));
        Assert.NotNull(gap);
        Assert.True(gap < TimeSpan.FromMinutes(15));
    }

    [Fact]
    public void An_agent_routine_needs_a_message_and_runs_at_most_every_15_minutes()
    {
        var (_, e1) = AgentRoutes.NewRoutine(s, m, assistants, Body("{\"name\":\"x\",\"every\":\"30m\"}"));
        Assert.Contains("--message is missing", e1!, StringComparison.Ordinal);
        var (_, e2) = AgentRoutes.NewRoutine(s, m, assistants, Body("{\"name\":\"x\",\"message\":\"hi\",\"every\":\"5m\"}"));
        Assert.Contains("at least 15 minutes", e2!, StringComparison.Ordinal);
        var (_, e3) = AgentRoutes.NewRoutine(s, m, assistants, Body("{\"name\":\"x\",\"message\":\"hi\",\"every\":\"30m\",\"to\":\"this\"}"));
        Assert.Contains("--to this works only inside a workbench session", e3!, StringComparison.Ordinal);
    }

    [Fact]
    public void An_agent_makes_a_message_routine_that_never_runs_a_command()
    {
        var (made, error) = AgentRoutes.NewRoutine(s, m, assistants, Body("{\"name\":\"Check mail\",\"message\":\"look at the mail\",\"every\":\"30m\",\"to\":\"main\"}"));
        Assert.Null(error);
        Assert.NotNull(made);
        Assert.Null(made!.Command);
        Assert.Equal("agent:cli", made.CreatedBy);
        Assert.Equal("assistant", made.Target!.Kind);
        Assert.Equal("main", made.Target.Assistant);
        Assert.Contains(s.List(), x => x.ID == made.ID);
    }

    [Fact]
    public void An_agent_removes_only_the_routines_it_made()
    {
        var (mine, _) = AgentRoutes.NewRoutine(s, m, assistants, Body("{\"name\":\"mine\",\"message\":\"hi\",\"every\":\"30m\",\"to\":\"main\"}"));
        var page = s.Save(new Routine { Name = "page", Message = "x", Enabled = true, When = new RoutineWhen { Kind = "interval", Minutes = 30 }, CreatedBy = "page" }, out _);
        Assert.Null(AgentRoutes.RemoveRoutine(s, mine!.ID));
        Assert.NotNull(AgentRoutes.RemoveRoutine(s, page.ID));
        Assert.Contains(s.List(), x => x.ID == page.ID);
    }

    [Fact]
    public void At_most_20_agent_routines_switched_on_per_caller()
    {
        for (var i = 0; i < AgentRoutes.RoutinesMax; i++)
        {
            AgentRoutes.NewRoutine(s, m, assistants, Body($"{{\"name\":\"r{i}\",\"message\":\"hi\",\"every\":\"30m\",\"to\":\"main\"}}"));
        }
        var (_, error) = AgentRoutes.NewRoutine(s, m, assistants, Body("{\"name\":\"one too many\",\"message\":\"hi\",\"every\":\"30m\",\"to\":\"main\"}"));
        Assert.Contains("already", error!, StringComparison.Ordinal);
    }

    [Fact]
    public void A_target_is_an_assistant_or_a_session()
    {
        var (t1, e1) = AgentRoutes.ResolveTarget(m, assistants, "main", "");
        Assert.Null(e1);
        Assert.Equal("assistant", t1!.Kind);
        var (_, e2) = AgentRoutes.ResolveTarget(m, assistants, "no-such-thing", "");
        Assert.NotNull(e2);
    }

    public void Dispose()
    {
        s.Dispose();
        m.Dispose();
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }
}