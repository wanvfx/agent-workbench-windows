using System;
using System.IO;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// RoutineTests covers the schedule arithmetic and the routine store: a
// routine is saved, listed, toggled and deleted, and the clock says when it
// is next due. The command/message run itself is exercised by the browser
// smoke, since it starts a real engine or shell.
public sealed class RoutineTests : IDisposable
{
    private readonly string dir;
    private readonly Manager m;
    private readonly RoutineScheduler s;

    public RoutineTests()
    {
        dir = Path.Combine(Path.GetTempPath(), "aw-routine-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        m = new Manager(new Store(Path.Combine(dir, "workbench.db")));
        s = new RoutineScheduler(m);
    }

    private Routine Daily(string time, int[]? days = null) => new()
    {
        Name = "Daily",
        Enabled = true,
        When = new RoutineWhen { Kind = "daily", Time = time, Days = days },
    };

    [Fact]
    public void Saves_lists_and_deletes_a_routine()
    {
        var saved = s.Save(Daily("09:00"), out var error);
        Assert.Null(error);
        Assert.NotEmpty(saved.ID);
        Assert.Single(s.List());
        Assert.True(s.Delete(saved.ID));
        Assert.Empty(s.List());
    }

    [Fact]
    public void Rejects_a_routine_without_a_name()
    {
        var v = new Routine { Enabled = true, When = new RoutineWhen { Kind = "interval", Minutes = 5 } };
        s.Save(v, out var error);
        Assert.NotNull(error);
    }

    [Fact]
    public void Rejects_a_bad_time_or_cron()
    {
        s.Save(Daily("nope"), out var e1);
        Assert.NotNull(e1);
        var c = new Routine { Name = "c", Enabled = true, When = new RoutineWhen { Kind = "cron", Cron = "not a cron" } };
        s.Save(c, out var e2);
        Assert.NotNull(e2);
    }

    [Fact]
    public void Toggles_enabled()
    {
        var saved = s.Save(Daily("09:00"), out _);
        var off = s.SetEnabled(saved.ID, false, out var e1);
        Assert.Null(e1);
        Assert.False(off!.Enabled);
        var on = s.SetEnabled(saved.ID, true, out var e2);
        Assert.Null(e2);
        Assert.True(on!.Enabled);
    }

    [Fact]
    public void Next_daily_is_today_or_tomorrow_at_the_time()
    {
        var w = new RoutineWhen { Kind = "daily", Time = "09:00" };
        var at = new DateTime(2026, 12, 23, 8, 0, 0);
        var next = RoutineClock.Next(w, at, default);
        Assert.Equal(new DateTime(2026, 12, 23, 9, 0, 0), next);
        var later = new DateTime(2026, 12, 23, 10, 0, 0);
        Assert.Equal(new DateTime(2026, 12, 24, 9, 0, 0), RoutineClock.Next(w, later, default));
    }

    [Fact]
    public void Next_daily_respects_days()
    {
        // 2026-12-23 is a Wednesday (3). Monday only: next is 2026-12-28.
        var w = new RoutineWhen { Kind = "daily", Time = "09:00", Days = [1] };
        var at = new DateTime(2026, 12, 23, 10, 0, 0);
        var next = RoutineClock.Next(w, at, default);
        Assert.Equal(new DateTime(2026, 12, 28, 9, 0, 0), next);
    }

    [Fact]
    public void Next_interval_counts_from_the_anchor()
    {
        var w = new RoutineWhen { Kind = "interval", Minutes = 30 };
        var anchor = new DateTime(2026, 12, 23, 9, 0, 0);
        var at = new DateTime(2026, 12, 23, 9, 10, 0);
        Assert.Equal(new DateTime(2026, 12, 23, 9, 30, 0), RoutineClock.Next(w, at, anchor));
        var at2 = new DateTime(2026, 12, 23, 9, 30, 0);
        Assert.Equal(new DateTime(2026, 12, 23, 10, 0, 0), RoutineClock.Next(w, at2, anchor));
    }

    [Fact]
    public void Next_once_is_the_time_while_it_is_ahead()
    {
        var w = new RoutineWhen { Kind = "once", At = "2026-12-23T10:00:00Z" };
        var at = new DateTime(2026, 12, 23, 8, 0, 0).ToUniversalTime();
        Assert.NotNull(RoutineClock.Next(w, at, default));
        var after = new DateTime(2026, 12, 24, 0, 0, 0).ToUniversalTime();
        Assert.Null(RoutineClock.Next(w, after, default));
    }

    [Fact]
    public void Next_cron_reads_the_expression()
    {
        // Every day at 09:30.
        var w = new RoutineWhen { Kind = "cron", Cron = "30 9 * * *" };
        var at = new DateTime(2026, 12, 23, 8, 0, 0);
        Assert.Equal(new DateTime(2026, 12, 23, 9, 30, 0), RoutineClock.Next(w, at, default));
        var later = new DateTime(2026, 12, 23, 10, 0, 0);
        Assert.Equal(new DateTime(2026, 12, 24, 9, 30, 0), RoutineClock.Next(w, later, default));
    }

    [Fact]
    public void Next_cron_step_and_weekday()
    {
        // Every 15 minutes.
        var w = new RoutineWhen { Kind = "cron", Cron = "*/15 * * * *" };
        var at = new DateTime(2026, 12, 23, 9, 1, 0);
        Assert.Equal(new DateTime(2026, 12, 23, 9, 15, 0), RoutineClock.Next(w, at, default));
        // Weekdays at 08:00 (1-5): Saturday 2026-12-26 10:00 -> Monday 08:00.
        var wd = new RoutineWhen { Kind = "cron", Cron = "0 8 * * 1-5" };
        var sat = new DateTime(2026, 12, 26, 10, 0, 0);
        Assert.Equal(new DateTime(2026, 12, 28, 8, 0, 0), RoutineClock.Next(wd, sat, default));
    }

    [Fact]
    public void A_run_is_recorded_and_read_back()
    {
        var saved = s.Save(Daily("09:00"), out _);
        var run = s.RunNow(saved.ID, out var error);
        Assert.Null(error);
        Assert.Equal("running", run.Status);
        Assert.Equal(saved.ID, run.Routine);
        var runs = s.Runs(saved.ID);
        Assert.Contains(runs, r => r.ID == run.ID);
    }

    public void Dispose()
    {
        s.Dispose();
        m.Dispose();
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }
}