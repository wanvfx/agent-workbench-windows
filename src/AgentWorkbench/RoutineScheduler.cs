using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace AgentWorkbench;

// Routines are messages and commands the workbench runs on a schedule
// (routine.go). A routine sends a message to a session, starts a new session
// in a folder, or runs a command and hands what it printed to a session.
// They are not the agents' own timers, which live inside an engine process.
//
// The scheduler is one timer over every enabled routine's next due time; the
// run itself happens off the timer thread so a slow command never blocks the
// next routine.
internal sealed class RoutineScheduler : IDisposable
{
    private const int RecentShown = 5;
    private const int RunsKept = 100;

    private readonly Manager m;
    private readonly object mu = new();
    // Next due time per enabled routine id.
    private readonly Dictionary<string, DateTime> due = [];
    // Routine ids whose command is running now: one run at a time.
    private readonly HashSet<string> running = [];
    private Timer? timer;
    private bool started;
    private bool disposed;

    public RoutineScheduler(Manager m)
    {
        this.m = m;
    }

    private Store Store => m.Store;

    // Start loads the stored routines and arms the timer. Called once when
    // the server starts.
    public void Start()
    {
        lock (mu)
        {
            if (started || disposed) return;
            started = true;
        }
        var now = DateTime.Now;
        foreach (var v in Store.Routines())
        {
            Schedule(v, now);
        }
        // Runs a previous process left open: their commands and messages
        // ended with it.
        foreach (var run in Store.OpenRuns())
        {
            run.Status = "failed";
            run.Error = "the workbench restarted before it ended";
            run.Finished = Stamp(now);
            Store.SaveRun(run);
        }
        // Held runs go out again once their assistant's lane is free: the
        // scheduler delivers them (lane.go's tickLanes).
        m.LaneDeliver = Deliver;
        // Held runs that outlived a restart go out now, lane by lane.
        foreach (var assistant in HeldAssistants())
        {
            m.DispatchLane(assistant);
        }
        timer = new Timer(_ => Tick(), null, 0, Timeout.Infinite);
    }

    private void Tick()
    {
        try
        {
            var now = DateTime.Now;
            var ready = new List<(string id, DateTime at)>();
            var wait = TimeSpan.FromMinutes(1);
            lock (mu)
            {
                foreach (var kv in due)
                {
                    if (kv.Value <= now)
                    {
                        ready.Add((kv.Key, kv.Value));
                    }
                    else if (kv.Value - now < wait)
                    {
                        wait = kv.Value - now;
                    }
                }
            }
            foreach (var (id, at) in ready)
            {
                var v = Store.GetRoutine(id);
                if (v == null)
                {
                    lock (mu) due.Remove(id);
                    continue;
                }
                // A routine whose time was missed by more than a few minutes
                // (the computer slept) is recorded as skipped, not fired late.
                if (now - at > TimeSpan.FromMinutes(10))
                {
                    RecordRun(new RoutineRun
                    {
                        ID = NewId(), Routine = v.ID, Name = v.Name,
                        Due = Stamp(at), Started = Stamp(now), Finished = Stamp(now),
                        Status = "skipped",
                        Error = "missed: the workbench was not running or the computer was asleep",
                    });
                }
                else
                {
                    StartRun(v, at);
                }
                if (v.When.Kind == "once")
                {
                    v.Enabled = false;
                    v.Ran = Stamp(now);
                    Store.SaveRoutine(v);
                }
                Schedule(v, now);
            }
            if (ready.Count > 0) wait = TimeSpan.Zero;
            TickLanes(now);
            if (wait < TimeSpan.FromSeconds(1)) wait = TimeSpan.FromSeconds(1);
            lock (mu)
            {
                if (!disposed) timer?.Change(wait, Timeout.InfiniteTimeSpan);
            }
        }
        catch (Exception)
        {
            // A broken tick must not kill the timer.
            lock (mu)
            {
                if (!disposed) timer?.Change(TimeSpan.FromSeconds(30), Timeout.InfiniteTimeSpan);
            }
        }
    }

    private void Schedule(Routine v, DateTime now)
    {
        lock (mu)
        {
            due.Remove(v.ID);
            if (!v.Enabled) return;
            var anchor = DateTime.TryParse(v.Anchor, out var a) ? a : default;
            var next = RoutineClock.Next(v.When, now, anchor);
            if (next != null) due[v.ID] = next.Value;
        }
    }

    // TickLanes ends a sent run whose session no longer knows it (deleted, or
    // its engine exited without the run's end), and lets the lane's next held
    // run go (lane.go's tickLanes). It runs on the scheduler's minute, so a
    // lane is never stuck behind a run that will not end.
    private void TickLanes(DateTime now)
    {
        foreach (var run in Store.RunsWithStatus("sent"))
        {
            if (run.Assistant.Length == 0 || run.Session.Length == 0 || run.Sent.Length == 0) continue;
            if (!DateTimeOffset.TryParse(run.Sent, out var sent)) continue;
            if (now - sent.UtcDateTime < TimeSpan.FromMinutes(2)) continue;
            var s = m.Get(run.Session);
            var terminal = s == null || s.Status is "sleeping" or "stopped" or "error" or "idle";
            if (!terminal) continue;
            EndRun(run, "done", "", false);
        }
    }

    // HeldAssistants lists the assistants with runs waiting for their lane.
    private List<string> HeldAssistants()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var run in Store.RunsWithStatus("held"))
        {
            if (run.Assistant.Length > 0) set.Add(run.Assistant);
        }
        return [.. set];
    }

    // --- reading ---------------------------------------------------------

    public List<Routine> List()
    {
        var list = Store.Routines();
        foreach (var v in list)
        {
            lock (mu)
            {
                if (due.TryGetValue(v.ID, out var at) && v.Enabled) v.Next = Stamp(at);
            }
            var runs = Store.Runs(v.ID, RecentShown);
            foreach (var run in runs)
            {
                run.Output = Preview(run.Output);
                run.Report = Preview(run.Report);
            }
            if (runs.Count > 0)
            {
                var last = runs[0];
                last.Output = "";
                last.Report = "";
                v.Last = last;
                v.Recent = runs;
            }
            var reports = Store.Runs(v.ID, 50).Where(r => r.ForYou && r.Seen.Length == 0).ToList();
            if (reports.Count > 0) v.Report = reports[0];
            // Its assistant is turned off: it waits (Next is cleared so the
            // page does not show a time it will not run at).
            var offName = AssistantOffName(v);
            if (offName.Length > 0)
            {
                v.AssistantOff = true;
                v.Next = "";
            }
            if (v.Approve)
            {
                var waiting = Store.RunsByStatus(v.ID, "waiting");
                foreach (var run in waiting)
                {
                    run.Output = Preview(run.Output);
                    run.Report = Preview(run.Report);
                }
                v.Waiting = waiting;
            }
            var held = Store.RunsByStatus(v.ID, "held");
            foreach (var run in held)
            {
                run.Output = Preview(run.Output);
                run.Report = Preview(run.Report);
                if (run.Assistant.Length > 0)
                {
                    var (holder, busy) = m.LaneHolderPublic(run.Assistant, run.ID);
                    if (busy && holder != null)
                    {
                        run.Behind = holder.Name;
                        run.BehindSession = holder.Session;
                    }
                }
            }
            v.Held = held;
        }
        list.Sort((a, b) => string.CompareOrdinal(a.Created, b.Created));
        return list;
    }

    public List<RoutineRun> Runs(string id) => Store.Runs(id, RunsKept);

    private static string Preview(string s)
    {
        foreach (var line in s.Split('\n'))
        {
            var t = line.Trim();
            if (t.Length == 0) continue;
            return t.Length > 160 ? t[..159] + "…" : t;
        }
        return "";
    }

    // --- writing ---------------------------------------------------------

    public Routine Save(Routine v, out string? error)
    {
        error = null;
        if (v.Name.Trim().Length == 0)
        {
            error = "a routine needs a name";
            return v;
        }
        if (v.When.Kind is not ("once" or "daily" or "interval" or "cron"))
        {
            error = "when.kind must be once, daily, interval or cron";
            return v;
        }
        if (v.When.Kind == "daily" && !RoutineClock.ClockTime(v.When.Time).ok)
        {
            error = "when.time must be HH:MM";
            return v;
        }
        if (v.When.Kind == "interval" && v.When.Minutes <= 0)
        {
            error = "when.minutes must be positive";
            return v;
        }
        if (v.When.Kind == "cron" && RoutineClock.CronNext(v.When.Cron, DateTime.Now) == null)
        {
            error = "when.cron is not a valid 5-field cron expression";
            return v;
        }
        var now = DateTime.Now;
        if (v.ID.Length == 0)
        {
            v.ID = NewId();
            v.Created = Stamp(now);
            if (v.CreatedBy.Length == 0) v.CreatedBy = "page";
        }
        else
        {
            var old = Store.GetRoutine(v.ID);
            if (old == null)
            {
                error = "no such routine: " + v.ID;
                return v;
            }
            v.Created = old.Created;
            v.CreatedBy = old.CreatedBy;
            if (old.When.Kind == v.When.Kind && old.When.Minutes == v.When.Minutes)
            {
                v.Anchor = old.Anchor;
            }
        }
        if (v.Anchor.Length == 0 || v.When.Kind != "interval")
        {
            v.Anchor = now.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ");
        }
        v.Ran = "";
        Store.SaveRoutine(v);
        Schedule(v, now);
        Changed(v.ID, null);
        return v;
    }

    public Routine? SetEnabled(string id, bool on, out string? error)
    {
        error = null;
        var v = Store.GetRoutine(id);
        if (v == null)
        {
            error = "no such routine: " + id;
            return null;
        }
        var now = DateTime.Now;
        if (on && v.When.Kind == "once" && RoutineClock.Next(v.When, now, default) == null)
        {
            error = "its time has passed; choose a new one";
            return null;
        }
        v.Enabled = on;
        Store.SaveRoutine(v);
        Schedule(v, now);
        Changed(v.ID, null);
        return v;
    }

    public bool Delete(string id)
    {
        var v = Store.GetRoutine(id);
        if (v == null) return false;
        Store.DeleteRoutine(id);
        lock (mu) due.Remove(id);
        Changed(id, null);
        return true;
    }

    // RunNow runs a routine whatever its schedule.
    public RoutineRun RunNow(string id, out string? error)
    {
        error = null;
        var v = Store.GetRoutine(id);
        if (v == null)
        {
            error = "no such routine: " + id;
            return new RoutineRun();
        }
        return StartRun(v, DateTime.Now);
    }

    // StartHeld sends a held run now, beside what holds the lane.
    public (RoutineRun? run, string? error) StartHeld(string routine, string id) => m.StartHeld(routine, id);

    // DismissHeld ends a held run without sending it.
    public (RoutineRun? run, string? error) DismissHeld(string routine, string id) => m.DismissHeld(routine, id);

    // --- carrying out ----------------------------------------------------

    private RoutineRun StartRun(Routine v, DateTime dueAt)
    {
        var run = new RoutineRun
        {
            ID = NewId(), Routine = v.ID, Name = v.Name,
            Due = Stamp(dueAt), Started = Stamp(DateTime.Now), Status = "running",
        };
        if (v.Command != null)
        {
            lock (mu)
            {
                if (!running.Add(v.ID))
                {
                    run.Status = "skipped";
                    run.Finished = Stamp(DateTime.Now);
                    run.Error = "the previous run is still running";
                    RecordRun(run);
                    return run;
                }
            }
        }
        RecordRun(run);
        _ = Task.Run(() => CarryOut(v, run));
        return run;
    }

    private void CarryOut(Routine v, RoutineRun run)
    {
        try
        {
            var message = v.Message;
            if (v.Command != null)
            {
                var (output, exit, err) = RunCommand(v.Command);
                lock (mu) running.Remove(v.ID);
                run.Output = output;
                run.Exit = exit;
                if (err != null)
                {
                    EndRun(run, "failed", err, true);
                    return;
                }
                if (exit != 0)
                {
                    EndRun(run, "failed", $"exited with {exit}", true);
                    return;
                }
                if (v.Target == null)
                {
                    EndRun(run, "done", "", v.Command.NotifyOnOutput && output.Trim().Length > 0);
                    return;
                }
                if (output.Trim().Length == 0)
                {
                    EndRun(run, "skipped", "nothing printed, so nothing was sent", false);
                    return;
                }
                if (v.Approve && RoutineAutoApproved(v, output))
                {
                    // A standing approval, and the command said so
                    // (approvals.go's routineAutoApproved).
                    output = WithoutAutoApprove(output);
                    run.Output = output;
                }
                else if (v.Approve)
                {
                    // Nothing reaches an agent until the user approves
                    // (ApproveRun). The output stays on the run for the page.
                    run.Status = "waiting";
                    run.Notify = true;
                    run.Finished = "";
                    RecordRun(run);
                    return;
                }
                message = HandOff(message, output);
            }
            SendRun(v, run, message);
        }
        catch (Exception ex)
        {
            lock (mu) running.Remove(v.ID);
            EndRun(run, "failed", ex.Message, true);
        }
    }

    private (string output, int exit, string? error) RunCommand(RoutineCommand c)
    {
        var dir = c.Dir.Trim();
        if (dir.Length == 0)
        {
            return ("", -1, "the command needs a folder");
        }
        if (!Directory.Exists(dir))
        {
            return ("", -1, "the folder does not exist: " + dir);
        }
        var timeout = c.TimeoutMin > 0 ? TimeSpan.FromMinutes(c.TimeoutMin) : TimeSpan.FromMinutes(10);
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                Arguments = "/d /s /c \"" + c.Run + "\"",
                WorkingDirectory = dir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8,
            };
            psi.Environment["TERM"] = "dumb";
            psi.Environment["NO_COLOR"] = "1";
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit((int)timeout.TotalMilliseconds))
            {
                try { p.Kill(true); } catch (Exception) { }
                return ("", -1, "timed out after " + (int)timeout.TotalMinutes + " minutes");
            }
            var text = stdout.GetAwaiter().GetResult();
            var err = stderr.GetAwaiter().GetResult();
            if (err.Trim().Length > 0) text = text + (text.Length > 0 && !text.EndsWith('\n') ? "\n" : "") + err;
            return (text, p.ExitCode, null);
        }
        catch (Exception ex)
        {
            return ("", -1, ex.Message);
        }
    }

    // HandOff is the message a command's output is handed to a session as:
    // the routine's own message, then what the command printed.
    private static string HandOff(string message, string output)
    {
        var head = message.Trim();
        var body = output.Trim();
        if (head.Length == 0) return body;
        if (body.Length == 0) return head;
        return head + "\n\n" + body;
    }

    // RoutineText is the message as the agent and the transcript see it: its
    // first line names the routine, so a reader knows nobody typed it now.
    internal static string RoutineText(string name, string message) =>
        "[Routine: " + name.Replace("]", ")") + "]\n\n" + message;

    private const string QuietMark = "[Nothing for you]";

    internal const string ReportNote =
        "\n\n(Workbench: your last reply is shown to the user as this routine's report. If nothing in it needs them to look or act, end it with the line " + QuietMark + " and they are not told.)";

    private void SendRun(Routine v, RoutineRun run, string message)
    {
        try
        {
            var target = v.Target;
            if (target == null)
            {
                EndRun(run, "done", "", false);
                return;
            }
            var text = RoutineText(v.Name, message);
            if (!target.Background) text += ReportNote;
            // One piece of routine work at a time per assistant (lane.go): a
            // run the lane already let through has Sent.
            if (target.Kind == "assistant" && run.Sent.Length == 0)
            {
                run.Assistant = target.Assistant;
                if (!m.TakeLane(run)) return; // recorded as held
            }
            if (target.Kind == "assistant" && target.Background)
            {
                RunInBackground(v, run, text, target);
                return;
            }
            if (target.Kind == "assistant")
            {
                // An assistant's message: its ongoing topic (queued behind the
                // turn, so a routine never breaks into a conversation) or a new
                // session (assistant.go's AssistantMessage).
                var (s, _, err) = AssistantTopics.AssistantMessage(m, m.Store, new Assistants(m.Store), target.Assistant, text, "routine:" + run.ID);
                if (s == null)
                {
                    EndRun(run, "failed", err ?? "the assistant did not take the message", true);
                    return;
                }
                run.Session = s.ID;
                EndRun(run, "sent", "", false);
                return;
            }
            string sessionId;
            if (target.Kind == "session")
            {
                sessionId = target.Session;
                if (sessionId.Length == 0 || m.Get(sessionId) == null)
                {
                    EndRun(run, "failed", "the session does not exist: " + target.Session, true);
                    return;
                }
            }
            else if (target.Kind == "new" || target.Kind == "assistant")
            {
                var agent = target.Agent;
                var cwd = target.Cwd;
                if (target.Kind == "assistant")
                {
                    var a = m.Store.Get("assistant." + target.Assistant);
                    var dir = Path.Combine(Agents.Home("assistants"), target.Assistant);
                    if (a != null && Json.Parse(a) is { } ao)
                    {
                        if (agent.Length == 0) agent = Json.Str(ao["agent"]);
                    }
                    if (cwd.Length == 0) cwd = dir;
                }
                if (agent.Length == 0)
                {
                    EndRun(run, "failed", "the routine names no agent to start", true);
                    return;
                }
                if (cwd.Length == 0 || !Directory.Exists(cwd))
                {
                    EndRun(run, "failed", "the folder does not exist: " + cwd, true);
                    return;
                }
                var options = target.Options != null ? Options.From(target.Options) : null;
                var s = m.Create(agent, cwd, v.Name, text, options);
                sessionId = s.ID;
            }
            else
            {
                EndRun(run, "failed", "unknown target kind: " + target.Kind, true);
                return;
            }
            run.Session = sessionId;
            _ = m.Send(sessionId, text, null, false, false);
            EndRun(run, "sent", "", false);
        }
        catch (Exception ex)
        {
            EndRun(run, "failed", ex.Message, true);
        }
    }

    // RunInBackground hands a routine's message to its assistant as a
    // background run (assistant_background.go's backgroundRoutine): the
    // change is committed, and the run says what it did.
    private void RunInBackground(Routine v, RoutineRun run, string message, RoutineTarget target)
    {
        var raw = m.Store.Get("assistant." + target.Assistant);
        if (raw == null || Json.Parse(raw) is not { } a)
        {
            EndRun(run, "failed", "no such assistant: " + target.Assistant, true);
            return;
        }
        var agent = Json.Str(a["agent"]);
        if (agent.Length == 0)
        {
            EndRun(run, "failed", "the routine names no agent to start", true);
            return;
        }
        var root = Agents.Home("assistants");
        var assistantDir = Path.Combine(root, target.Assistant);
        if (!Directory.Exists(assistantDir))
        {
            EndRun(run, "failed", "the assistant's folder is missing: " + assistantDir, true);
            return;
        }
        var change = new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString("N")[..16],
            ["assistant"] = target.Assistant,
            ["kind"] = "routine",
            ["title"] = v.Name,
            ["run"] = run.ID,
            ["started"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            ["status"] = "running",
        };
        var (model, effort) = Background.OptionsOf(a, agent);
        _ = Task.Run(() => Background.Run(m.Store, root, change, agent, assistantDir, Background.Preamble + message,
            new Options { Model = model, Effort = effort }, () =>
        {
            run.Output = Json.Str(change["summary"]);
            if (Json.Str(change["status"]) != "done")
            {
                EndRun(run, "failed", Json.Str(change["error"]), true);
                return;
            }
            var files = change["files"] as JsonArray;
            // A run that changed nothing has nothing to tell.
            EndRun(run, "done", "", files is { Count: > 0 });
        }));
    }

    // Deliver sends a run the lane let through, as CarryOut would have
    // (lane.go's deliver). The run's Sent is set, so SendRun does not take
    // the lane again.
    private async System.Threading.Tasks.Task Deliver(RoutineRun run)
    {
        var v = Store.GetRoutine(run.Routine);
        if (v == null)
        {
            EndRun(run, "failed", "the routine was removed", true);
            return;
        }
        if (v.Target == null)
        {
            EndRun(run, "failed", "the routine no longer sends a message", true);
            return;
        }
        var message = v.Message;
        if (v.Command != null && run.Output.Trim().Length > 0)
        {
            message = HandOff(v.Message, run.Output);
        }
        SendRun(v, run, message);
        await System.Threading.Tasks.Task.CompletedTask;
    }

    // AssistantOffName names the turned-off assistant a routine belongs to or
    // sends to ("" when it is on or has none).
    private string AssistantOffName(Routine v)
    {
        var dir = v.CreatedBy.StartsWith("file:", StringComparison.Ordinal) ? v.CreatedBy["file:".Length..] : "";
        if (dir.Length == 0 && v.Target != null && v.Target.Kind == "assistant") dir = v.Target.Assistant;
        if (dir.Length == 0) return "";
        var raw = Store.Get("assistant." + dir);
        if (raw == null || Json.Parse(raw) is not { } a) return "";
        if (Json.Bool(a["enabled"])) return "";
        var name = Json.Str(a["name"]);
        return name.Length > 0 ? name : dir;
    }

    // RoutineAutoApproved: a rule lets this file routine's run go on, and its
    // command said so (its first line "auto-approve").
    private static bool RoutineAutoApproved(Routine v, string output) =>
        Approvals.RoutineAutoApproved(Agents.Home("assistants"), v, output);

    private static string WithoutAutoApprove(string output) => Approvals.WithoutAutoApprove(output);

    // ApproveRun hands a waiting run's output to its routine's message
    // (approve), or ends the run without sending anything (routine.go's
    // ApproveRun). One answer per run: a second click finds it no longer
    // waiting.
    public (RoutineRun? run, string? error) ApproveRun(string routine, string id, bool approve)
    {
        var v = Store.GetRoutine(routine);
        if (v == null) return (null, "no such routine: " + routine);
        if (approve)
        {
            var off = AssistantOffName(v);
            if (off.Length > 0) return (null, off + " is turned off");
        }
        var run = Store.GetRun(id);
        if (run == null || run.Routine != routine) return (null, "run not found");
        if (run.Status == "held" && !approve)
        {
            return m.DismissHeld(routine, id);
        }
        if (run.Status != "waiting") return (run, "this run no longer waits for approval");
        if (approve)
        {
            run.Status = "sent";
            run.Notify = false;
        }
        else
        {
            run.Status = "skipped";
            run.Error = "dismissed: nothing was sent";
            run.Finished = Stamp(DateTime.Now);
            run.Notify = false;
        }
        RecordRun(run);
        if (approve)
        {
            if (v.Target == null)
            {
                EndRun(run, "failed", "the routine no longer sends a message", true);
                return (run, null);
            }
            // Approved: the message takes the output to its target now.
            var text = HandOff(v.Message, run.Output);
            _ = Task.Run(() => SendRun(v, run, text));
        }
        return (run, null);
    }

    // ApproveWaiting answers every waiting run of the routine at once
    // (lane.go's ApproveWaiting): approved, they become one hand-off (the
    // oldest run, with the others merged into it); dismissed, nothing is sent.
    public (RoutineRun? run, string? error) ApproveWaiting(string routine, bool approve)
    {
        var v = Store.GetRoutine(routine);
        if (v == null) return (null, "no such routine: " + routine);
        if (approve)
        {
            var off = AssistantOffName(v);
            if (off.Length > 0) return (null, off + " is turned off");
        }
        var waiting = Store.RunsByStatus(routine, "waiting");
        if (waiting.Count == 0) return (null, "no run waits for approval");
        var first = waiting[0];
        var changed = new List<RoutineRun>();
        if (!approve)
        {
            foreach (var w in waiting)
            {
                w.Status = "skipped";
                w.Error = "dismissed: nothing was sent";
                w.Finished = Stamp(DateTime.Now);
                w.Notify = false;
                changed.Add(w);
            }
        }
        else
        {
            if (waiting.Count > 1)
            {
                first.Output = Manager.JoinOutputs(waiting);
                foreach (var o in waiting.Skip(1))
                {
                    first.Merged += 1 + o.Merged;
                    o.Status = "merged";
                    o.MergedInto = first.ID;
                    o.Finished = Stamp(DateTime.Now);
                    o.Notify = false;
                    o.Output = "";
                    changed.Add(o);
                }
            }
            first.Status = "sent";
            first.Notify = false;
            changed.Add(first);
        }
        foreach (var c in changed)
        {
            Store.SaveRun(c);
            Changed(routine, c);
        }
        if (!approve) return (changed[0], null);
        if (v.Target == null)
        {
            EndRun(first, "failed", "the routine no longer sends a message", true);
            return (first, null);
        }
        var text = HandOff(v.Message, first.Output);
        _ = Task.Run(() => SendRun(v, first, text));
        return (first, null);
    }

    // Preview reads the file a routine's preview names: what the command wrote
    // for the user to look at before approving, only inside the command's
    // folder (routine.go's routinePreviewPath / readPreviewText).
    public (string? text, string? error) Preview(string routine, string file = "")
    {
        var v = Store.GetRoutine(routine);
        if (v == null) return (null, "no such routine: " + routine);
        if (v.Preview.Length == 0 || v.Command == null) return (null, "this routine has no preview");
        var dir = v.Command.Dir;
        if (dir.Length == 0 || !Directory.Exists(dir)) return (null, "the command's folder is not there");
        string full;
        try
        {
            if (file.Length == 0)
            {
                full = Path.GetFullPath(v.Preview);
            }
            else
            {
                var rel = file.Replace('/', Path.DirectorySeparatorChar);
                if (Path.IsPathRooted(rel) || rel.Split(Path.DirectorySeparatorChar).Contains("..") || !rel.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                {
                    return (null, "a preview opens only .md files in its own folder");
                }
                full = Path.GetFullPath(Path.Combine(dir, rel));
            }
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
        var dirFull = Path.GetFullPath(dir);
        var relPath = Path.GetRelativePath(dirFull, full);
        if (relPath == "." || relPath.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relPath))
        {
            return (null, "the preview is outside the assistant's folder");
        }
        if (!File.Exists(full)) return (null, "the file is not there (any more)");
        try
        {
            var info = new FileInfo(full);
            if (info.Length > 1 << 20)
            {
                using var fs = File.OpenRead(full);
                var buf = new byte[1 << 20];
                var n = fs.Read(buf, 0, buf.Length);
                return (System.Text.Encoding.UTF8.GetString(buf, 0, n) + "\n\n… (cut at 1 MB)\n", null);
            }
            return (File.ReadAllText(full), null);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    // SeeReports marks a routine's reports for the user as seen: the page
    // opened the run's session or dismissed the notice (routine.go's
    // SeeReports).
    public void SeeReports(string routine)
    {
        foreach (var run in Store.Runs(routine, 50))
        {
            if (!run.ForYou || run.Seen.Length > 0) continue;
            run.Seen = Stamp(DateTime.Now);
            run.Notify = false;
            RecordRun(run);
        }
    }

    private void EndRun(RoutineRun run, string status, string error, bool notify)
    {
        run.Status = status;
        run.Error = error;
        run.Notify = notify;
        run.Finished = Stamp(DateTime.Now);
        RecordRun(run);
        // A run that ended (not one just sent) frees its assistant's lane.
        if (run.Assistant.Length > 0 && status is "done" or "failed" or "skipped")
        {
            m.LaneFreed(run.Assistant);
        }
    }

    private void RecordRun(RoutineRun run)
    {
        Store.SaveRun(run);
        Changed(run.Routine, run);
    }

    private void Changed(string id, RoutineRun? run)
    {
        var data = new JsonObject { ["routine"] = id };
        if (run != null)
        {
            var r = run.ToJson();
            r.Remove("output");
            r["report"] = Preview(run.Report);
            data["run"] = r;
        }
        m.Notify("routine", data);
    }

    private static string NewId() => Guid.NewGuid().ToString("N")[..16];

    // Stamp writes a time as the page reads it (RFC 3339).
    private static string Stamp(DateTime t) =>
        t.Kind == DateTimeKind.Utc
            ? t.ToString("yyyy-MM-ddTHH:mm:ssZ")
            : t.ToString("yyyy-MM-ddTHH:mm:sszzz");

    public void Dispose()
    {
        lock (mu)
        {
            disposed = true;
            timer?.Dispose();
            timer = null;
        }
    }
}
