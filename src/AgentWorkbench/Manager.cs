using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace AgentWorkbench;

// Manager owns every session's runtime: which engine runs, what it is doing,
// what waits for the user, and what the turns produced. One Manager per
// client; everything a page sees comes from here (manager.go).
//
// The lock is one mutex over every runtime, as in the Go workbench, and for
// the same reason: a status change and the event that carries it must reach
// the event log in the same order, or a page reconciles a turn against a
// record that has not been written yet. The consequence is that nothing slow
// may be held under it: an engine process, a file read or an HTTP call happens
// outside, and a caller that leaves the lock takes it again after (manager.go's
// "m.mu held" contract).
internal sealed partial class Manager : IDisposable
{
    private readonly object mu = new();
    private readonly Dictionary<string, Runtime> sessions = [];
    private readonly CancellationTokenSource cancel = new();
    public Store Store { get; }

    // FindNative is how a session id the client holds no row for is looked up
    // among the CLIs' own records (a session the page opened from history
    // after a restart). Set by the server, which owns the catalog.
    public Func<string, Session?>? FindNative { get; set; }

    // DeleteNative removes a session's own record through the agent's reader
    // (a file or folder this client owns the knowledge of). Set by the
    // server, which owns the catalog.
    public Func<string, string, bool>? DeleteNative { get; set; }

    public Manager(Store store)
    {
        Store = store;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown();
    }

    // Changes wakes every waiting event stream; a reader takes the signal
    // before it reads the log, so an event appended during the read is never
    // missed (stream.go's notifier).
    private readonly ConcurrentDictionary<long, TaskCompletionSource> waiters = new();
    private long waiterId;

    public IDisposable Wait()
    {
        var id = Interlocked.Increment(ref waiterId);
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        waiters[id] = tcs;
        return new Waiter(this, id, tcs);
    }

    private sealed class Waiter(Manager m, long id, TaskCompletionSource tcs) : IDisposable
    {
        public Task Task => tcs.Task;

        public void Dispose()
        {
            m.waiters.TryRemove(id, out _);
        }
    }

    private void Broadcast()
    {
        foreach (var kv in waiters)
        {
            if (waiters.TryRemove(kv.Key, out var t))
            {
                t.TrySetResult();
            }
        }
    }

    // Emit records an event and wakes the streams. It is the only place an
    // event reaches the log, so the page and the cursor never disagree.
    public void Emit(string id, string kind, JsonNode? data)
    {
        var seq = Store.Append(id, kind, data);
        Broadcast();
    }

    // Notify sends an event that belongs to no session: the page reads it by
    // its kind alone (a refreshed options roster, for one). It is recorded
    // under a reserved id so a reconnect still finds it.
    public void Notify(string kind, JsonNode? data) => Emit(GlobalId, kind, data);

    // GlobalId is the session a whole-client event is filed under.
    public const string GlobalId = "";

    public void Dispose()
    {
        cancel.Cancel();
        lock (mu)
        {
            foreach (var r in sessions.Values)
            {
                r.Proc?.Stop();
                r.Proc = null;
            }
            sessions.Clear();
        }
    }

    public void Shutdown() => Dispose();

    // Sessions returns the index: every saved session's own row. The native
    // records are read apart (NativeCatalog) and merged by the page's list.
    public List<Session> Saved()
    {
        lock (mu)
        {
            return [.. Store.Saved()];
        }
    }
}
