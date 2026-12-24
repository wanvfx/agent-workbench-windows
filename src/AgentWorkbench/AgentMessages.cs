using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// Agents asking each other (agent_messages.go): a message has an id and its
// sender's session, and always expects a reply: the receiver sends it with
// `reply`, as often as it needs. The sender's session gets the reply as a
// "[Reply from …]" turn. Messages are kept in the store (agent_messages) and
// read back with `GET /api/local/messages/{id}`.
internal sealed class AgentMessage
{
    public string ID { get; set; } = "";
    public string Kind { get; set; } = "ask";
    public string From { get; set; } = "";
    public string FromLabel { get; set; } = "";
    public string FromDir { get; set; } = "";
    public string To { get; set; } = "";
    public string ToLabel { get; set; } = "";
    public string ToSession { get; set; } = "";
    public string ToDir { get; set; } = "";
    public string Text { get; set; } = "";
    // queued | working | answered | failed | undeliverable
    public string Status { get; set; } = "queued";
    public string Reply { get; set; } = "";
    public string ReplyStatus { get; set; } = "";
    public string ReplyTo { get; set; } = "";
    public int Depth { get; set; }
    public int Rounds { get; set; }
    public string Root { get; set; } = "";
    public string Created { get; set; } = "";
    public string Answered { get; set; } = "";
    public bool Auto { get; set; }
    public string Outgoing { get; set; } = "";
    // Until it replies, the receiver's last reply of its latest turn, and how
    // that turn ended when it did not end well: what the fallback forwards.
    public string LastWords { get; set; } = "";
    public string LastEnd { get; set; } = "";

    public JsonObject ToJson()
    {
        var o = new JsonObject
        {
            ["id"] = ID,
            ["kind"] = Kind,
            ["fromLabel"] = FromLabel,
            ["to"] = To,
            ["toLabel"] = ToLabel,
            ["text"] = Text,
            ["status"] = Status,
            ["depth"] = Depth,
            ["created"] = Created,
        };
        if (From.Length > 0) o["from"] = From;
        if (FromDir.Length > 0) o["fromDir"] = FromDir;
        if (ToSession.Length > 0) o["toSession"] = ToSession;
        if (ToDir.Length > 0) o["toDir"] = ToDir;
        if (Reply.Length > 0) o["reply"] = Reply;
        if (ReplyStatus.Length > 0) o["replyStatus"] = ReplyStatus;
        if (ReplyTo.Length > 0) o["replyTo"] = ReplyTo;
        if (Rounds > 0) o["rounds"] = Rounds;
        if (Root.Length > 0) o["root"] = Root;
        if (Answered.Length > 0) o["answered"] = Answered;
        if (Auto) o["auto"] = true;
        if (LastWords.Length > 0) o["lastWords"] = LastWords;
        if (LastEnd.Length > 0) o["lastEnd"] = LastEnd;
        if (Outgoing.Length > 0) o["outgoing"] = Outgoing;
        return o;
    }

    public static AgentMessage FromJson(JsonObject o) => new()
    {
        ID = Json.Str(o["id"]),
        Kind = Json.Str(o["kind"]),
        From = Json.Str(o["from"]),
        FromLabel = Json.Str(o["fromLabel"]),
        FromDir = Json.Str(o["fromDir"]),
        To = Json.Str(o["to"]),
        ToLabel = Json.Str(o["toLabel"]),
        ToSession = Json.Str(o["toSession"]),
        ToDir = Json.Str(o["toDir"]),
        Text = Json.Str(o["text"]),
        Status = Json.Str(o["status"]),
        Reply = Json.Str(o["reply"]),
        ReplyStatus = Json.Str(o["replyStatus"]),
        ReplyTo = Json.Str(o["replyTo"]),
        Depth = (int)Json.Num(o["depth"]),
        Rounds = (int)Json.Num(o["rounds"]),
        Root = Json.Str(o["root"]),
        Created = Json.Str(o["created"]),
        Answered = Json.Str(o["answered"]),
        Auto = Json.Bool(o["auto"]),
        LastWords = Json.Str(o["lastWords"]),
        LastEnd = Json.Str(o["lastEnd"]),
        Outgoing = Json.Str(o["outgoing"]),
    };
}

internal static partial class AgentMessages
{
    public const int DepthMax = 4;
    public const int RoundsMax = 20;
    public const int TreeMax = 60;
    public const int RateMax = 30;
    public static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(10);

    // The message a session's turn is handling now: what it was delivered, or
    // the answer to one it asked. Set when a message is delivered, read when
    // that session asks another (agent_messages.go's handlingMessages).
    private static readonly ConcurrentDictionary<string, (string id, bool answer, DateTime at)> Handling = new(StringComparer.Ordinal);

    private static string Now() => DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");

    // --- store (in Store.cs: agent_messages) --------------------------------

    public static void Save(Store store, AgentMessage v) => store.SaveMessage(v.ToJson());

    public static AgentMessage? Get(Store store, string id) => store.GetMessage(id);

    // --- targets -------------------------------------------------------------

    private sealed record Target(string dir, string session, string label);

    private static Target? MessageTarget(Manager m, Assistants assistants, string raw, out string? error)
    {
        error = null;
        var to = raw.Trim().Trim('%');
        if (to.Length == 0)
        {
            error = "to whom? an assistant's folder or a session id (agent-workbench sessions lists them)";
            return null;
        }
        foreach (var a in assistants.All())
        {
            var dir = Json.Str(a["dir"]);
            var name = Json.Str(a["name"]);
            if (dir == to || (dir == "main" && string.Equals(to, "Moss", StringComparison.OrdinalIgnoreCase)) || string.Equals(name, to, StringComparison.OrdinalIgnoreCase))
            {
                if (!Json.Bool(a["enabled"]))
                {
                    error = name + " is turned off";
                    return null;
                }
                return new Target(dir, "", name);
            }
        }
        if (to.Length < 6)
        {
            error = $"no assistant \"{to}\" (and a session id needs six characters at least)";
            return null;
        }
        var saved = m.Saved();
        var exact = saved.FirstOrDefault(s => s.ID == to);
        if (exact != null)
        {
            return new Target("", exact.ID, LabelOf(assistants, exact));
        }
        var prefix = saved.Where(s => s.ID.StartsWith(to, StringComparison.OrdinalIgnoreCase) || OwnPart(s.ID).StartsWith(to, StringComparison.OrdinalIgnoreCase)).ToList();
        if (prefix.Count == 0)
        {
            error = $"no assistant or session \"{to}\" (agent-workbench sessions lists them)";
            return null;
        }
        if (prefix.Count > 1)
        {
            error = $"\"{to}\" is the start of {prefix.Count} sessions' ids: give more of it";
            return null;
        }
        return new Target("", prefix[0].ID, LabelOf(assistants, prefix[0]));
    }

    private static string OwnPart(string id)
    {
        var i = id.IndexOf(':');
        return i >= 0 ? id[(i + 1)..] : id;
    }

    private static string LabelOf(Assistants assistants, Session s)
    {
        var a = AgentRoutes.AssistantOf(assistants, s.Cwd);
        return a != null ? Json.Str(a["name"]) + ": " + s.Title : s.Title;
    }

    // --- asking --------------------------------------------------------------

    // Ask sends a message that expects a reply, to an assistant or a session
    // (agent_messages.go's AgentAsk). The reply comes back to the sender's
    // session as a "[Reply from …]" turn.
    public static (JsonObject? result, string? error) Ask(Manager m, Assistants assistants, string caller, string to, string text, bool fresh = false)
    {
        text = text.Trim();
        if (text.Length == 0) return (null, "the message is empty");
        if (Encoding.UTF8.GetByteCount(text) > AgentRoutes.MessageMax) return (null, $"the message: at most {AgentRoutes.MessageMax} bytes");
        var from = AgentRoutes.CallerSession(m, caller);
        var v = new AgentMessage { ID = "m-" + Guid.NewGuid().ToString("N")[..8], Kind = "ask", Text = text, Created = Now() };
        v.FromLabel = "a terminal";
        if (from != null)
        {
            v.From = from.ID;
            v.FromLabel = from.Title;
            var a = AgentRoutes.AssistantOf(assistants, from.Cwd);
            if (a != null) { v.FromDir = Json.Str(a["dir"]); v.FromLabel = Json.Str(a["name"]) + ": " + from.Title; }
            v.Root = v.ID;
            if (Handling.TryGetValue(from.ID, out var h) && (DateTime.UtcNow - h.at) < TimeSpan.FromMinutes(30) && Get(m.Store, h.id) is { } parent)
            {
                var depth = h.answer ? parent.Depth : parent.Depth + 1;
                var rounds = h.answer ? parent.Rounds + 1 : 0;
                v.Depth = depth;
                v.Rounds = rounds;
                v.Root = parent.Root.Length > 0 ? parent.Root : parent.ID;
            }
            if (v.Depth > DepthMax)
            {
                return (null, $"refused: {v.Depth} agents in a row asked each other; answer with what you have (the user can tell you to go on)");
            }
            if (v.Rounds > RoundsMax)
            {
                return (null, $"refused: {v.Rounds} asks in a row, each after an answer, without the user; report what you have to the user, who can tell you to go on");
            }
            if (v.Root != v.ID && m.Store.MessagesByRoot(v.Root).Count >= TreeMax)
            {
                return (null, $"refused: {TreeMax} messages between agents already came of one message, without the user; report what you have to the user, who can tell you to go on");
            }
            var since = DateTime.UtcNow.Subtract(RateWindow).ToString("yyyy-MM-ddTHH:mm:ssZ");
            if (m.Store.MessagesFrom(from.ID, since).Count >= RateMax)
            {
                return (null, $"refused: at most {RateMax} messages in {RateWindow.TotalMinutes:0} minutes from one session");
            }
        }
        var target = MessageTarget(m, assistants, to, out var terr);
        if (target == null) return (null, terr);
        if (from != null && (target.session == from.ID || (target.dir.Length > 0 && target.dir == v.FromDir)))
        {
            return (null, "that is this session (or its assistant's conversation)");
        }
        v.ToDir = target.dir;
        v.To = to.Trim();
        v.ToLabel = target.label;
        v.Status = "queued";
        // To an assistant with a session per request, a sender that already
        // talks with one of its sessions carries on there, so one piece of
        // work stays in one conversation; --new starts another
        // (agent_messages.go's followUp / conversationWith).
        var continued = false;
        if (from != null && target.dir.Length > 0 && !fresh)
        {
            var a = assistants.All().FirstOrDefault(x => Json.Str(x["dir"]) == target.dir);
            if (a != null && Json.Str(a["sessions"]) != "continuous")
            {
                var sent = m.Store.AllMessages()
                    .Where(x => x.From == from.ID && x.ToDir == target.dir && x.ToSession.Length > 0)
                    .OrderBy(x => x.Created, StringComparer.Ordinal).ToList();
                for (var i = sent.Count - 1; i >= 0; i--)
                {
                    var s = m.Get(sent[i].ToSession);
                    if (s == null || s.Archived) continue;
                    var at = AgentRoutes.AssistantOf(assistants, s.Cwd);
                    if (at == null || Json.Str(at["dir"]) != target.dir) continue;
                    target = new Target("", s.ID, target.label);
                    continued = true;
                    break;
                }
            }
        }
        Save(m.Store, v);
        var (state, ahead, err) = Deliver(m, assistants, v, target, fresh).GetAwaiter().GetResult();
        if (err != null)
        {
            v.Status = "undeliverable";
            Save(m.Store, v);
            return (null, err);
        }
        var res = new JsonObject
        {
            ["message"] = v.ToJson(),
            ["state"] = state,
        };
        if (ahead > 0) res["ahead"] = ahead;
        res["continued"] = continued;
        res["started"] = from != null && target.dir.Length > 0 && !continued;
        return (res, null);
    }

    private static async System.Threading.Tasks.Task<(string state, int ahead, string? error)> Deliver(Manager m, Assistants assistants, AgentMessage v, Target target, bool fresh)
    {
        var text = Header(v);
        string sid;
        try
        {
            if (target.dir.Length > 0)
            {
                var a = assistants.All().FirstOrDefault(x => Json.Str(x["dir"]) == target.dir);
                if (a == null) return ("", 0, "no such assistant: " + target.dir);
                var agent = Json.Str(a["agent"]);
                if (agent.Length == 0) return ("", 0, "the assistant names no agent");
                var dir = Path.Combine(Agents.Home("assistants"), target.dir);
                if (!Directory.Exists(dir)) return ("", 0, "the assistant's folder is missing: " + dir);
                var title = "Message: " + (v.Text.Length > 40 ? v.Text[..40] : v.Text);
                var s = m.Create(agent, dir, title, "", null);
                sid = s.ID;
                v.ToSession = sid;
                v.Status = "working";
                Save(m.Store, v);
                var res = await m.Send(sid, text, null, false, false, tag: "msg:" + v.ID).ConfigureAwait(false);
                Handling[sid] = (v.ID, false, DateTime.UtcNow);
                return (StateOf(res), 0, null);
            }
            sid = target.session;
            if (m.Get(sid) == null) return ("", 0, "the session does not exist: " + sid);
            v.ToSession = sid;
            v.Status = "working";
            Save(m.Store, v);
            var res2 = await m.Send(sid, text, null, false, false, tag: "msg:" + v.ID).ConfigureAwait(false);
            Handling[sid] = (v.ID, false, DateTime.UtcNow);
            return (StateOf(res2), 0, null);
        }
        catch (Exception ex)
        {
            return ("", 0, ex.Message);
        }
    }

    // StateOf maps a steer result to the message state: steered into the
    // running turn, queued behind it, or sent as a new turn.
    private static string StateOf(SteerResult r) =>
        r.Steered ? "steered" : r.Queued ? "queued" : "sent";

    // Header starts what the receiver gets: who sent it, its id, and how to
    // reply (agent_messages.go's messageHeader).
    public static string Header(AgentMessage v)
    {
        var label = v.FromLabel.Replace("]", ")").Replace("\n", " ");
        var head = AgentRoutes.MessagePrefix + label + " · message " + v.ID;
        var note = "(Workbench: the sender is waiting for your reply. This may reach you in the middle of other work: take it into account, reply with agent-workbench reply " + v.ID + " \"…\" (the text of your turn does not reach the sender), and carry on with what you were doing. Reply as often as you need (for example progress first, then the result), and always send the final result when you are done. If you finish without ever replying, your last reply is forwarded to the sender, marked as automatic.)";
        return head + "]\n\n" + v.Text + "\n\n" + note;
    }

    // --- replying ------------------------------------------------------------

    // Reply answers a message back to where it came from (agent_messages.go's
    // AgentReply): the sender's session, or its assistant when the session is
    // gone. A later reply adds to the earlier ones.
    public static (JsonObject? message, string? error) Reply(Manager m, Assistants assistants, string caller, string id, string text)
    {
        text = text.Trim();
        if (text.Length == 0) return (null, "the reply is empty");
        if (Encoding.UTF8.GetByteCount(text) > AgentRoutes.MessageMax) return (null, $"the reply: at most {AgentRoutes.MessageMax} bytes");
        var v = Get(m.Store, id.Trim());
        if (v == null) return (null, "no such message: " + id);
        var session = v.ToSession;
        var s = AgentRoutes.CallerSession(m, caller);
        if (s != null)
        {
            if (s.ID == v.From && v.From.Length > 0) return (null, "this session sent that message: reply answers messages sent to you");
            session = s.ID;
        }
        var (answer, err) = SendAnswer(m, assistants, v.ID, session, text, "answered", false);
        return err != null ? (null, err) : (answer!.ToJson(), null);
    }

    // SendAnswer sends a reply back to where the message came from: the
    // sender's session; when that is gone, its assistant's new session. auto:
    // the receiver's last words, forwarded because it went idle without
    // replying; dropped when a reply came meanwhile (agent_messages.go's
    // sendAnswer).
    public static (AgentMessage? message, string? error) SendAnswer(Manager m, Assistants assistants, string id, string from, string answer, string status, bool auto)
    {
        var v = Get(m.Store, id);
        if (v == null) return (null, "no such message: " + id);
        if (auto && v.Status != "working") return (v, null);
        var text = ReplyText(v, from, answer, auto);
        // Kept before it is sent: the sender's turn may start (and say it was
        // delivered) before this returns.
        if (v.Status == "answered" && v.Reply.Length > 0)
        {
            // A later reply adds to the earlier ones.
            answer = v.Reply + "\n\n" + answer;
        }
        v.Status = status;
        v.Reply = answer;
        v.ReplyStatus = "sending";
        v.Outgoing = text;
        v.Auto = v.Auto || auto;
        v.Answered = Now();
        if (v.ToSession.Length == 0) v.ToSession = from;
        Save(m.Store, v);
        DeliverReply(m, assistants, v, text);
        return (v, null);
    }

    // DeliverReply hands one reply (as replyText made it) to the sender: its
    // session, or its assistant when the session is gone (agent_messages.go's
    // deliverReply).
    private static void DeliverReply(Manager m, Assistants assistants, AgentMessage v, string text)
    {
        var replyTo = "";
        var replyStatus = "undeliverable";
        try
        {
            var dest = AnswerDestination(m, assistants, v);
            if (dest.session.Length > 0)
            {
                _ = m.Send(dest.session, text, null, false, false, tag: "rep:" + v.ID);
                replyTo = dest.session;
                replyStatus = "queued";
            }
            else if (dest.dir.Length > 0)
            {
                var a = assistants.All().FirstOrDefault(x => Json.Str(x["dir"]) == dest.dir);
                if (a != null)
                {
                    var dir = Path.Combine(Agents.Home("assistants"), dest.dir);
                    if (Directory.Exists(dir))
                    {
                        var title = "Reply: " + (v.Text.Length > 40 ? v.Text[..40] : v.Text);
                        var ns = m.Create(Json.Str(a["agent"]), dir, title, "", null);
                        var q = v.Text.Length > 300 ? v.Text[..300] + "…" : v.Text;
                        _ = m.Send(ns.ID, text + "\n\n(Workbench: it answers what " + Short(v.From) + " asked: \"" + q + "\")", null, false, false, tag: "rep:" + v.ID);
                        replyTo = ns.ID;
                        replyStatus = "queued";
                    }
                }
            }
        }
        catch (Exception)
        {
            replyStatus = "undeliverable";
        }
        Update(m.Store, v.ID, x =>
        {
            x.ReplyTo = replyTo;
            if (x.ReplyStatus == "sending") x.ReplyStatus = replyStatus;
        });
    }

    private static (string session, string dir) AnswerDestination(Manager m, Assistants assistants, AgentMessage v)
    {
        var s = m.Get(v.From);
        if (s != null && !s.Archived) return (s.ID, "");
        if (v.FromDir.Length > 0)
        {
            var a = assistants.All().FirstOrDefault(x => Json.Str(x["dir"]) == v.FromDir);
            if (a != null && Json.Bool(a["enabled"])) return ("", v.FromDir);
        }
        return ("", "");
    }

    // ReplyText is a reply as its sender gets it.
    public static string ReplyText(AgentMessage v, string from, string answer, bool auto)
    {
        var label = v.ToLabel.Replace("]", ")").Replace("\n", " ");
        var head = "[Reply from " + label + " · session " + Short(from) + " · to your message " + v.ID;
        if (auto) head += " · automatic";
        return head + "]\n\n" + answer;
    }

    public static string Short(string id)
    {
        if (id.Length <= 12) return id;
        var colon = id.IndexOf(':');
        if (colon >= 0) return id[..(colon + 1)] + id[(colon + 1)..Math.Min(id.Length, colon + 9)];
        return id[..12];
    }

    // Now reads a message as it stands (agent_messages.go's AgentMessageNow).
    public static JsonObject? Now(Store store, string id) => Get(store, id)?.ToJson();
}