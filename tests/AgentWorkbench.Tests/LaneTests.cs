using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// LaneTests covers the assistant's lane: one run at a time, the others held,
// and when the lane frees the oldest held run goes next with the other runs
// of its routine merged into it.
public sealed class LaneTests : IDisposable
{
    private readonly string dir;
    private readonly Manager m;

    public LaneTests()
    {
        dir = Path.Combine(Path.GetTempPath(), "aw-lane-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        m = new Manager(new Store(Path.Combine(dir, "workbench.db")));
    }

    private RoutineRun NewRun(string assistant, string started, string routine = "r1") => new()
    {
        ID = Guid.NewGuid().ToString("N")[..16],
        Routine = routine,
        Name = "run",
        Due = started,
        Started = started,
        Status = "running",
        Assistant = assistant,
    };

    [Fact]
    public void The_first_run_takes_the_lane_and_the_second_is_held()
    {
        var a = NewRun("mail", "2026-12-24T08:00:00Z");
        var b = NewRun("mail", "2026-12-24T08:01:00Z");
        Assert.True(m.TakeLane(a));
        Assert.Equal("sent", a.Status);
        Assert.NotEmpty(a.Sent);
        Assert.False(m.TakeLane(b));
        Assert.Equal("held", b.Status);
    }

    [Fact]
    public void A_held_run_goes_when_the_lane_frees_and_siblings_merge()
    {
        var first = NewRun("mail", "2026-12-24T08:00:00Z");
        Assert.True(m.TakeLane(first));
        var a = NewRun("mail", "2026-12-24T08:01:00Z", "r2");
        a.Output = "from a";
        var b = NewRun("mail", "2026-12-24T08:02:00Z", "r2");
        b.Output = "from b";
        Assert.False(m.TakeLane(a));
        Assert.False(m.TakeLane(b));
        // Free the lane: the oldest held (a) goes, b merges into it.
        first.Status = "done";
        first.Finished = "2026-12-24T08:03:00Z";
        m.Store.SaveRun(first);
        var delivered = new List<RoutineRun>();
        m.LaneDeliver = run => { delivered.Add(run); return Task.CompletedTask; };
        m.DispatchLane("mail");
        Assert.Single(delivered);
        Assert.Equal(a.ID, delivered[0].ID);
        Assert.Equal("sent", delivered[0].Status);
        Assert.Equal(1, delivered[0].Merged);
        Assert.Contains("from a", delivered[0].Output, StringComparison.Ordinal);
        Assert.Contains("from b", delivered[0].Output, StringComparison.Ordinal);
        var savedB = m.Store.LaneRuns("mail", "merged");
        Assert.Single(savedB);
        Assert.Equal("merged", savedB[0].Status);
        Assert.Equal(a.ID, savedB[0].MergedInto);
    }

    [Fact]
    public void Join_outputs_puts_each_run_under_its_time()
    {
        var runs = new List<RoutineRun>
        {
            new() { Started = "2026-12-24T08:00:00Z", Output = "one", Merged = 0 },
            new() { Started = "2026-12-24T08:01:00Z", Output = "two", Merged = 0 },
        };
        var joined = Manager.JoinOutputs(runs);
        Assert.Contains("--- run of ", joined, StringComparison.Ordinal);
        Assert.Contains("one", joined, StringComparison.Ordinal);
        Assert.Contains("two", joined, StringComparison.Ordinal);
    }

    [Fact]
    public void A_memory_update_holds_the_lane_and_releases_it()
    {
        var held = m.HoldLane("mail");
        var a = NewRun("mail", "2026-12-24T08:00:00Z");
        Assert.False(m.TakeLane(a));
        Assert.Equal("held", a.Status);
        var delivered = new List<RoutineRun>();
        m.LaneDeliver = run => { delivered.Add(run); return Task.CompletedTask; };
        held.Dispose();
        // The release dispatches the held run.
        Assert.Single(delivered);
        Assert.Equal(a.ID, delivered[0].ID);
    }

    [Fact]
    public void Different_assistants_have_their_own_lanes()
    {
        var mail = NewRun("mail", "2026-12-24T08:00:00Z");
        var calendar = NewRun("calendar", "2026-12-24T08:00:30Z");
        Assert.True(m.TakeLane(mail));
        Assert.True(m.TakeLane(calendar));
    }

    [Fact]
    public void A_held_run_can_be_started_now_and_delivered()
    {
        var first = NewRun("mail", "2026-12-24T08:00:00Z");
        Assert.True(m.TakeLane(first));
        var a = NewRun("mail", "2026-12-24T08:01:00Z", "r2");
        Assert.False(m.TakeLane(a));
        Assert.Equal("held", a.Status);
        var delivered = new List<RoutineRun>();
        m.LaneDeliver = run => { delivered.Add(run); return Task.CompletedTask; };
        var (run, error) = m.StartHeld("r2", a.ID);
        Assert.Null(error);
        Assert.Equal("sent", run!.Status);
        Assert.Single(delivered);
        Assert.Equal(a.ID, delivered[0].ID);
    }

    [Fact]
    public void A_held_run_can_be_dismissed()
    {
        var first = NewRun("mail", "2026-12-24T08:00:00Z");
        Assert.True(m.TakeLane(first));
        var a = NewRun("mail", "2026-12-24T08:01:00Z", "r2");
        Assert.False(m.TakeLane(a));
        var (run, error) = m.DismissHeld("r2", a.ID);
        Assert.Null(error);
        Assert.Equal("skipped", run!.Status);
        Assert.Contains("dismissed", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Starting_or_dismissing_a_non_held_run_is_refused()
    {
        var a = NewRun("mail", "2026-12-24T08:00:00Z");
        Assert.True(m.TakeLane(a)); // now sent
        Assert.NotNull(m.StartHeld("r1", a.ID).error);
        Assert.NotNull(m.DismissHeld("r1", a.ID).error);
    }

    [Fact]
    public void A_routine_message_names_the_routine_and_a_report_note_follows()
    {
        var text = RoutineScheduler.RoutineText("Morning check", "hello");
        Assert.Equal("[Routine: Morning check]\n\nhello", text);
        // A ] in the name is neutralised so it cannot close the tag.
        Assert.Equal("[Routine: a)b]\n\nx", RoutineScheduler.RoutineText("a]b", "x"));
        Assert.Contains("[Nothing for you]", RoutineScheduler.ReportNote, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        m.Dispose();
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }
}
