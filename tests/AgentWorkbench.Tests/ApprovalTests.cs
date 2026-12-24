using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// ApprovalTests covers a routine whose command output waits for the user's
// approval before it reaches an agent: the run goes to waiting, approve hands
// the output on, dismiss ends it without sending, and a batch approve merges.
public sealed class ApprovalTests : IDisposable
{
    private readonly string dir;
    private readonly string work;
    private readonly Manager m;
    private readonly RoutineScheduler s;

    public ApprovalTests()
    {
        dir = Path.Combine(Path.GetTempPath(), "aw-approval-test-" + Guid.NewGuid().ToString("N"));
        work = Path.Combine(dir, "work");
        Directory.CreateDirectory(work);
        m = new Manager(new Store(Path.Combine(dir, "workbench.db")));
        s = new RoutineScheduler(m);
    }

    private Routine Waiting(string name = "Check mail")
    {
        var v = new Routine
        {
            Name = name,
            Enabled = true,
            Approve = true,
            When = new RoutineWhen { Kind = "interval", Minutes = 60 },
            Target = new RoutineTarget { Kind = "assistant", Assistant = "mail" },
            Command = new RoutineCommand { Run = "echo new mail", Dir = work, TimeoutMin = 1 },
        };
        return s.Save(v, out var error);
    }

    private RoutineRun WaitFor(Routine r, string status, int tries = 60)
    {
        for (var i = 0; i < tries; i++)
        {
            var runs = s.Runs(r.ID);
            var hit = runs.FirstOrDefault(x => x.Status == status);
            if (hit != null) return hit;
            Thread.Sleep(150);
        }
        throw new InvalidOperationException("no run reached " + status + ": " + string.Join(",", s.Runs(r.ID).Select(x => x.Status)));
    }

    [Fact]
    public void A_command_with_output_waits_for_approval_and_is_not_sent()
    {
        var r = Waiting();
        var run = s.RunNow(r.ID, out var error);
        Assert.Null(error);
        var waiting = WaitFor(r, "waiting");
        Assert.Contains("new mail", waiting.Output, StringComparison.Ordinal);
        Assert.True(waiting.Notify);
        var listed = s.List().Single(x => x.ID == r.ID);
        Assert.True(listed.Approve);
        Assert.Single(listed.Waiting);
        Assert.Equal(waiting.ID, listed.Waiting[0].ID);
        // Nothing was sent: no session.
        Assert.Empty(waiting.Session);
    }

    [Fact]
    public void Approve_hands_the_output_on_and_dismiss_ends_it()
    {
        var r = Waiting();
        s.RunNow(r.ID, out _);
        var w1 = WaitFor(r, "waiting");
        var (dismissed, derr) = s.ApproveRun(r.ID, w1.ID, false);
        Assert.Null(derr);
        Assert.Equal("skipped", dismissed!.Status);
        Assert.Contains("dismissed", dismissed.Error, StringComparison.Ordinal);

        s.RunNow(r.ID, out _);
        var w2 = WaitFor(r, "waiting");
        var (decided, aerr) = s.ApproveRun(r.ID, w2.ID, true);
        Assert.Null(aerr);
        Assert.Equal("sent", decided!.Status);
        // The assistant record does not exist, so the hand-off fails at once;
        // the point is that it left waiting and tried to send.
        Thread.Sleep(500);
        var after = s.Runs(r.ID).First(x => x.ID == w2.ID);
        Assert.NotEqual("waiting", after.Status);
        Assert.True(after.Status is "failed" or "sent" or "held" or "done", after.Status);
    }

    [Fact]
    public void A_run_that_is_not_waiting_is_refused()
    {
        var r = Waiting();
        s.RunNow(r.ID, out _);
        var w = WaitFor(r, "waiting");
        s.ApproveRun(r.ID, w.ID, false);
        var (_, error) = s.ApproveRun(r.ID, w.ID, false);
        Assert.NotNull(error);
        Assert.Contains("no longer waits", error!, StringComparison.Ordinal);
    }

    [Fact]
    public void A_batch_approve_merges_the_waiting_runs_into_the_oldest()
    {
        var r = Waiting();
        s.RunNow(r.ID, out _);
        WaitFor(r, "waiting");
        // A distinct Started second for the second run, so "oldest" is clear.
        Thread.Sleep(1100);
        s.RunNow(r.ID, out _);
        for (var i = 0; i < 60 && s.Runs(r.ID).Count(x => x.Status == "waiting") < 2; i++) Thread.Sleep(150);
        var waiting = s.Runs(r.ID).Where(x => x.Status == "waiting").OrderBy(x => x.Started).ToList();
        Assert.Equal(2, waiting.Count);
        var (first, error) = s.ApproveWaiting(r.ID, true);
        Assert.Null(error);
        Assert.Equal(waiting[0].ID, first!.ID);
        Assert.Equal(1, first.Merged);
        var runs = s.Runs(r.ID);
        Assert.Contains(runs, x => x.ID == waiting[1].ID && x.Status == "merged" && x.MergedInto == waiting[0].ID);
    }

    [Fact]
    public void A_batch_dismiss_ends_every_waiting_run()
    {
        var r = Waiting();
        s.RunNow(r.ID, out _);
        WaitFor(r, "waiting");
        var (first, error) = s.ApproveWaiting(r.ID, false);
        Assert.Null(error);
        Assert.Equal("skipped", first!.Status);
        Assert.All(s.Runs(r.ID), x => Assert.Equal("skipped", x.Status));
    }

    [Fact]
    public void A_batch_decision_with_nothing_waiting_is_refused()
    {
        var r = Waiting();
        var (_, error) = s.ApproveWaiting(r.ID, true);
        Assert.NotNull(error);
        Assert.Contains("no run waits", error!, StringComparison.Ordinal);
    }

    [Fact]
    public void The_preview_reads_a_file_inside_the_commands_folder_only()
    {
        File.WriteAllText(Path.Combine(work, "preview.md"), "# new mail\n");
        File.WriteAllText(Path.Combine(dir, "outside.md"), "secret\n");
        var v = Waiting();
        v.Preview = Path.Combine(work, "preview.md");
        s.Save(v, out _);
        var (text, error) = s.Preview(v.ID);
        Assert.Null(error);
        Assert.Contains("new mail", text, StringComparison.Ordinal);
        // A file beside it is fine, one outside the folder is not.
        File.WriteAllText(Path.Combine(work, "more.md"), "more\n");
        var (more, merr) = s.Preview(v.ID, "more.md");
        Assert.Null(merr);
        Assert.Contains("more", more, StringComparison.Ordinal);
        Assert.NotNull(s.Preview(v.ID, "../outside.md").error);
        Assert.NotNull(s.Preview(v.ID, "more.txt").error);
        // A preview pointing outside the command's folder is refused.
        v.Preview = Path.Combine(dir, "outside.md");
        s.Save(v, out _);
        Assert.NotNull(s.Preview(v.ID).error);
    }

    [Fact]
    public void A_command_with_nothing_to_show_is_not_waiting()
    {
        var v = Waiting();
        v.Command = new RoutineCommand { Run = "rem nothing", Dir = work, TimeoutMin = 1 };
        s.Save(v, out _);
        s.RunNow(v.ID, out _);
        var run = WaitFor(v, "skipped");
        Assert.Contains("nothing printed", run.Error, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        s.Dispose();
        m.Dispose();
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }
}
