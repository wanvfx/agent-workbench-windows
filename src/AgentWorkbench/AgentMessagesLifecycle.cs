using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace AgentWorkbench;

// The life of an agent message after it was sent (agent_messages.go): a turn
// that starts with it or steers it in marks it working; a turn that ends with
// it keeps its last words; a receiver that goes idle without replying has its
// last words forwarded, marked automatic; a queue entry removed, a session
// stopped or deleted ends what its tag stands for; after a restart what was
// queued or on its way is sent again.
internal static partial class AgentMessages
{
    private const string MsgTag = "msg:";
    private const string RepTag = "rep:";
    // How long a receiver that never replied stays idle before its last words
    // go to the sender, and how often that is checked.
    public static TimeSpan IdleWait = TimeSpan.FromMinutes(1);
    public static TimeSpan SweepEvery = TimeSpan.FromSeconds(20);
    private const int IdleWindowDays = 7;

    // The moment each still-working message was first seen idle.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> IdleSince = new(StringComparer.Ordinal);

    private static void Update(Store store, string id, Action<AgentMessage> change)
    {
        var v = Get(store, id);
        if (v == null) return;
        change(v);
        Save(store, v);
    }

    // MessageStarted: a tagged message reached the receiver (a turn began
    // with it, or a steer took it in).
    public static void MessageStarted(Manager m, string tag)
    {
        if (tag.StartsWith(MsgTag, StringComparison.Ordinal))
        {
            Update(m.Store, tag[MsgTag.Length..], v => { if (v.Status == "queued") v.Status = "working"; });
        }
        else if (tag.StartsWith(RepTag, StringComparison.Ordinal))
        {
            Update(m.Store, tag[RepTag.Length..], v => { if (v.ReplyStatus is "queued" or "sending") v.ReplyStatus = "delivered"; });
        }
    }

    // MessageRequeued: a message steered into a turn went back to the queue
    // (the engine cancelled or refused it): it has not reached the receiver.
    public static void MessageRequeued(Manager m, string tag)
    {
        if (!tag.StartsWith(MsgTag, StringComparison.Ordinal)) return;
        Update(m.Store, tag[MsgTag.Length..], v => { if (v.Status == "working" && v.Reply.Length == 0) v.Status = "queued"; });
    }

    // EndTagged ends what a queue's tag stands for when its message never
    // gets a turn (removed, stopped, its session deleted): a message's sender
    // is told, a reply is marked as not delivered. A message the receiver
    // already got is left to the fallback.
    public static void EndTagged(Manager m, string tag, string session, string reason)
    {
        if (tag.StartsWith(MsgTag, StringComparison.Ordinal))
        {
            var id = tag[MsgTag.Length..];
            var v = Get(m.Store, id);
            if (v == null || v.Status != "queued") return;
            var answer = $"(Workbench: not delivered: {reason}. Its session is {Short(session)}; ask again, or tell the user.)";
            SendAnswer(m, new Assistants(m.Store), id, session, answer, "failed", false);
        }
        else if (tag.StartsWith(RepTag, StringComparison.Ordinal))
        {
            Update(m.Store, tag[RepTag.Length..], v => { v.ReplyStatus = "undeliverable"; });
        }
    }

    // NoteLastWords: a turn of the session ended (or its agent stopped) with
    // reply as its last words; end says how when it did not end well. Kept
    // for the fallback with the message ids the turn handled; with all (a
    // turn the engine started itself, a stop) every message the session got
    // and has not replied to. reply "" keeps earlier words.
    public static void NoteLastWords(Manager m, string session, string reply, string end, List<string> ids, bool all)
    {
        if (!all && ids.Count == 0) return;
        var open = m.Store.AllMessages().Where(v => v.ToSession == session && v.Status is "queued" or "working").ToList();
        reply = reply.Trim();
        foreach (var v in open)
        {
            var handled = ids.Contains(v.ID);
            if (!handled && (!all || v.Status != "working")) continue;
            Update(m.Store, v.ID, x =>
            {
                if (x.Status == "queued" && handled) x.Status = "working";
                if (x.Status != "working") return;
                if (reply.Length > 0) x.LastWords = reply;
                x.LastEnd = end;
            });
        }
    }

    // ReceiverIdle: nothing of the session's runs or waits to run: no turn,
    // no engine starting, no message in a queue that goes on by itself, no
    // request waiting for the user. A session not loaded is idle.
    public static bool ReceiverIdle(Manager m, string session)
    {
        lock (m.Lock)
        {
            var r = m.FindRuntime(session);
            if (r == null || r.Proc == null) return true;
            return r.Ready && !r.Turn && (r.Queue.Count == 0 || r.QueuePaused) && r.Pending.Count == 0 && r.Session.Background == 0;
        }
    }

    // ForwardLastWords sends a message's receiver's last words to its sender,
    // marked automatic.
    public static void ForwardLastWords(Manager m, Assistants assistants, AgentMessage v)
    {
        var who = v.ToLabel.Replace("\n", " ");
        var ended = v.LastEnd.Length > 0 ? " Its last turn: " + v.LastEnd + "." : "";
        var answer = $"(Workbench: {who} went idle without replying and said nothing.{ended} Its session is {Short(v.ToSession)}; ask again, or tell the user.)";
        var words = v.LastWords.Trim();
        if (words.Length > 0)
        {
            answer = words + $"\n\n(Workbench: {who} went idle without replying with reply, so this is its last reply, forwarded automatically: it may be incomplete or not written for you.{ended} Its session is {Short(v.ToSession)}; a reply it sends later still comes here.)";
        }
        SendAnswer(m, assistants, v.ID, v.ToSession, answer, "answered", true);
    }

    // MessageFallback: a message whose receiver has been idle for IdleWait and
    // never replied gets the receiver's last words as its reply, marked
    // automatic, once. A reply sent later still goes back.
    public static void MessageFallback(Manager m, Assistants assistants, DateTime now)
    {
        var since = now.AddDays(-IdleWindowDays);
        var list = m.Store.AllMessages()
            .Where(v => v.Kind == "ask" && v.Status == "working" && DateTime.TryParse(v.Created, out var c) && c.ToUniversalTime() > since.ToUniversalTime())
            .ToList();
        var open = new HashSet<string>(list.Select(v => v.ID), StringComparer.Ordinal);
        foreach (var id in IdleSince.Keys.ToList())
        {
            if (!open.Contains(id)) IdleSince.TryRemove(id, out _);
        }
        var due = new List<AgentMessage>();
        foreach (var v in list)
        {
            if (!ReceiverIdle(m, v.ToSession))
            {
                IdleSince.TryRemove(v.ID, out _);
                continue;
            }
            if (!IdleSince.TryGetValue(v.ID, out var first))
            {
                IdleSince[v.ID] = now;
                continue;
            }
            if (now - first >= IdleWait)
            {
                IdleSince.TryRemove(v.ID, out _);
                due.Add(v);
            }
        }
        foreach (var v in due) ForwardLastWords(m, assistants, v);
    }

    // RunFallbackLoop sweeps until stop is cancelled.
    public static async Task RunFallbackLoop(Manager m, Assistants assistants, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { await Task.Delay(SweepEvery, stop).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            try { MessageFallback(m, assistants, DateTime.UtcNow); }
            catch (Exception) { /* a sweep that fails is tried again next tick */ }
        }
    }

    // RecoverMessages after a start: what was queued is sent again (queues
    // live in memory), and replies not delivered yet. A message the receiver
    // was working on is left to the fallback, which says the workbench
    // restarted.
    public static void RecoverMessages(Manager m, Assistants assistants, DateTime started)
    {
        var since = DateTime.UtcNow.AddDays(-IdleWindowDays);
        var list = m.Store.AllMessages()
            .Where(v => v.Created.Length > 0 && DateTime.TryParse(v.Created, out var c) && c.ToUniversalTime() > since && c.ToUniversalTime() < started.ToUniversalTime()
                && (v.Status is "queued" or "working" || v.ReplyStatus is "queued" or "sending"))
            .OrderBy(v => v.Created, StringComparer.Ordinal)
            .ToList();
        foreach (var v in list)
        {
            if (v.ReplyStatus is "queued" or "sending")
            {
                var text = v.Outgoing.Length > 0 ? v.Outgoing : ReplyText(v, v.ToSession, v.Reply, v.Auto);
                Update(m.Store, v.ID, x => x.ReplyStatus = "sending");
                DeliverReply(m, assistants, v, text);
            }
            else if (v.Status == "queued")
            {
                var target = MessageTarget(m, assistants, v.To, out var terr);
                if (target == null)
                {
                    SendAnswer(m, assistants, v.ID, v.ToSession, $"(Workbench: not delivered after a restart: {terr}).", "failed", false);
                    continue;
                }
                _ = Deliver(m, assistants, v, target, false);
            }
            else if (v.Status == "working" && v.Kind == "ask")
            {
                Update(m.Store, v.ID, x => x.LastEnd = "Agent Workbench restarted while it worked on this");
            }
        }
    }

    // PendingAsks: the asks a session sent that wait for an answer.
    public static List<AgentMessage> PendingAsks(Store store, string session) =>
        store.AllMessages().Where(v => v.From == session && v.Kind == "ask" && v.Status is "queued" or "working").ToList();

    // Targets lists the assistants and the latest sessions (all with all),
    // as agent-workbench sessions shows them.
    public static JsonArray Targets(Manager m, Assistants assistants, bool all)
    {
        var outList = new JsonArray();
        foreach (var a in assistants.All())
        {
            if (!Json.Bool(a["enabled"])) continue;
            var dir = Json.Str(a["dir"]);
            var continuous = Json.Str(a["sessions"]) == "continuous";
            outList.Add(new JsonObject
            {
                ["id"] = dir,
                ["kind"] = "assistant",
                ["name"] = Json.Str(a["name"]),
                ["detail"] = continuous ? "one ongoing conversation" : "a session per request; your later asks continue it (--new for another)",
                ["agent"] = Json.Str(a["agent"]),
            });
        }
        var sessions = m.Saved().OrderByDescending(s => s.Updated, StringComparer.Ordinal).ToList();
        var n = 0;
        foreach (var s in sessions)
        {
            if (s.Archived) continue;
            if (!all && n >= 30) break;
            n++;
            var a = AgentRoutes.AssistantOf(assistants, s.Cwd);
            outList.Add(new JsonObject
            {
                ["id"] = s.ID,
                ["kind"] = "session",
                ["name"] = s.Title,
                ["detail"] = a != null ? Json.Str(a["name"]) : s.Workspace,
                ["agent"] = s.Agent,
                ["status"] = s.Status,
                ["updated"] = s.Updated,
            });
        }
        return outList;
    }
}
