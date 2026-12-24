using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// An assistant's routine work takes turns (lane.go, docs/architecture.md#routines).
// A routine run that hands work to an assistant holds that assistant's lane
// from when it is sent until it ends; a memory update holds it while it runs.
// Work that arrives meanwhile is held, and when the lane frees the oldest held
// run goes next, with the other held runs of the same routine merged into it,
// so three checks that piled up become one conversation. Sessions the user
// starts take no part.
//
// Who holds a lane is read from the runs in the store, so held runs outlast a
// restart; memory updates, which are not runs, are counted here.
internal sealed partial class Manager
{
    private readonly object laneMu = new();
    // Memory updates running now, by assistant folder.
    private readonly Dictionary<string, int> laneIngests = new(StringComparer.Ordinal);
    // Registered by the scheduler: how a held run is delivered once its lane
    // is free.
    public Func<RoutineRun, System.Threading.Tasks.Task>? LaneDeliver { get; set; }

    // LaneHolder says what holds the assistant's lane, other than the run
    // except: a run sent and not ended, or a memory update.
    private (RoutineRun? run, bool busy) LaneHolder(string assistant, string except)
    {
        foreach (var r in Store.LaneRuns(assistant, "sent", "queued"))
        {
            if (r.ID != except) return (r, true);
        }
        lock (laneMu)
        {
            if (laneIngests.TryGetValue(assistant, out var n) && n > 0)
            {
                return (new RoutineRun { Name = "Memory update" }, true);
            }
        }
        return (null, false);
    }

    // LaneHolderPublic says what holds an assistant's lane now (for the page:
    // a held run names the routine and session it waits behind).
    public (RoutineRun? run, bool busy) LaneHolderPublic(string assistant, string except) => LaneHolder(assistant, except);

    // TakeLane lets run (whose Assistant is set) through when its assistant's
    // lane is free and no older run waits for it, recording it as sent;
    // otherwise it records the run as held and reports false.
    public bool TakeLane(RoutineRun run)
    {
        lock (laneMu)
        {
            var (_, busy) = LaneHolder(run.Assistant, run.ID);
            if (!busy)
            {
                var held = Store.LaneRuns(run.Assistant, "held");
                foreach (var h in held)
                {
                    if (h.ID != run.ID && string.CompareOrdinal(h.Started, run.Started) < 0)
                    {
                        busy = true;
                        break;
                    }
                }
            }
            if (busy)
            {
                run.Status = "held";
                run.Notify = false;
                Store.SaveRun(run);
                return false;
            }
            run.Status = "sent";
            run.Sent = NowStamp();
            Store.SaveRun(run);
            return true;
        }
    }

    // LaneFreed is called when a run of the assistant's lane ended.
    public void LaneFreed(string assistant)
    {
        if (assistant.Length == 0) return;
        DispatchLane(assistant);
    }

    // DispatchLane sends the next held run of the assistant when its lane is
    // free, with the other held runs of its routine merged into it.
    public void DispatchLane(string assistant)
    {
        RoutineRun first;
        lock (laneMu)
        {
            var (_, busy) = LaneHolder(assistant, "");
            if (busy) return;
            var held = Store.LaneRuns(assistant, "held");
            if (held.Count == 0) return;
            first = held[0];
            var same = held.Skip(1).Where(h => h.Routine == first.Routine).ToList();
            first = MergeRuns(first, same);
            first.Status = "sent";
            first.Sent = NowStamp();
            Store.SaveRun(first);
        }
        var deliver = LaneDeliver;
        if (deliver != null) _ = deliver(first);
    }

    // StartHeld sends a held run now, without waiting for its assistant's
    // lane: the user chose to let it run beside what holds it.
    public (RoutineRun? run, string? error) StartHeld(string routine, string id)
    {
        var run = Store.GetRun(id);
        if (run == null || run.Routine != routine) return (null, "run not found");
        if (run.Status != "held") return (run, "this run is not waiting for its turn");
        lock (laneMu)
        {
            run.Status = "sent";
            run.Sent = NowStamp();
            Store.SaveRun(run);
        }
        var deliver = LaneDeliver;
        if (deliver != null) _ = deliver(run);
        return (run, null);
    }

    // DismissHeld ends a held run without sending it.
    public (RoutineRun? run, string? error) DismissHeld(string routine, string id)
    {
        var run = Store.GetRun(id);
        if (run == null || run.Routine != routine) return (null, "run not found");
        if (run.Status != "held") return (run, "this run is not waiting for its turn");
        run.Status = "skipped";
        run.Error = "dismissed: nothing was sent";
        run.Finished = NowStamp();
        run.Notify = false;
        Store.SaveRun(run);
        LaneFreed(run.Assistant);
        return (run, null);
    }

    // HoldLane waits until the assistant's lane is free and holds it for a
    // memory update until the returned function is called. Ingests are not
    // runs: one waiting here is lost if the workbench restarts.
    public IDisposable HoldLane(string assistant)
    {
        lock (laneMu)
        {
            for (;;)
            {
                var (_, busy) = LaneHolder(assistant, "");
                if (!busy) break;
                System.Threading.Monitor.Wait(laneMu, TimeSpan.FromSeconds(5));
            }
            laneIngests[assistant] = laneIngests.TryGetValue(assistant, out var n) ? n + 1 : 1;
        }
        var released = false;
        return new ActionDisposable(() =>
        {
            if (released) return;
            released = true;
            lock (laneMu)
            {
                laneIngests[assistant] = Math.Max(0, laneIngests.TryGetValue(assistant, out var n) ? n - 1 : 0);
                System.Threading.Monitor.PulseAll(laneMu);
            }
            LaneFreed(assistant);
        });
    }

    // MergeRuns makes first carry the outputs of the others, which end as
    // merged into it. Each run's output keeps its own share of the hand-off.
    public RoutineRun MergeRuns(RoutineRun first, List<RoutineRun> others)
    {
        if (others.Count == 0) return first;
        var all = new List<RoutineRun> { first };
        all.AddRange(others);
        first.Output = JoinOutputs(all);
        foreach (var o in others)
        {
            first.Merged += 1 + o.Merged;
            o.Status = "merged";
            o.MergedInto = first.ID;
            o.Finished = NowStamp();
            o.Notify = false;
            o.Output = "";
            Store.SaveRun(o);
        }
        return first;
    }

    // JoinOutputs puts the outputs of runs of one routine together, oldest
    // first, each under the time it ran and cut to its share of the hand-off.
    public static string JoinOutputs(List<RoutineRun> runs)
    {
        const int max = 4 << 10; // routineHandOffMax
        var count = 0;
        foreach (var r in runs) count += 1 + r.Merged;
        var share = max / count - 48;
        if (share < 40) share = 40;
        var parts = new List<string>();
        foreach (var r in runs)
        {
            var output = r.Output.Trim();
            var cap = share * (1 + r.Merged);
            if (output.Length > cap)
            {
                var tail = output.Length > cap ? output[^cap..] : output;
                output = "…" + tail;
            }
            if (r.Merged > 0)
            {
                parts.Add(output);
                continue;
            }
            var when = r.Started;
            if (DateTimeOffset.TryParse(r.Started, out var t)) when = t.LocalDateTime.ToString("yyyy-MM-dd HH:mm");
            parts.Add("--- run of " + when + " ---\n" + output);
        }
        return string.Join("\n\n", parts);
    }

    // For the agent-message lifecycle: whether a receiver is idle, under the
    // same lock every runtime field is read under.
    public object Lock => mu;
    public Runtime? FindRuntime(string id) => Find(id);

    private static string NowStamp() => DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
}

// ActionDisposable turns an action into an IDisposable called once.
internal sealed class ActionDisposable(Action release) : IDisposable
{
    private bool disposed;

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        release();
    }
}
