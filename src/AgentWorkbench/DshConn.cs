using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace AgentWorkbench;

// DshConn is a dsh engine as the manager drives it: requests in JSON-RPC, as
// to an ACP agent, answered the same way, with the transcript as
// session/update. Beyond ACP it sends
//
//	dsh/turn      {state: started|ended, reason, error, usage}
//	dsh/state     {values, opened}: the session's settings, goal and
//	              context; opened, as its record had them
//	dsh/notice    {id, text, tone}
//	dsh/questions, dsh/plan   requests for the user
//	dsh/resolved  {id}: a request no longer waits
//	dsh/child     {id, name, busy, reason}: a subagent, and how it ended
//	dsh/jobs      {jobs}: the commands in the background, all of them
//
// dsh numbers a turn itself and starts some on its own (a goal's rounds, a
// subagent's report), so turns follow its events, not the prompts sent.
// Port of upstream dsh_conn.go (v0.13.0).
internal sealed class DshConn
{
    private readonly Action<JsonNode?> input;
    private readonly Action<JsonObject> output;

    private readonly object mu = new();
    private bool ready;
    private string? init; // the id of an initialize waiting for ready
    private string client = "";
    private int next;
    private readonly Dictionary<string, Func<JsonNode?, JsonObject?, List<JsonObject>>> calls = new();

    private string session = "";
    // The folder the session works in now, "" while it is unknown or on
    // another computer.
    private string dir = "";
    private string host = "";
    private DshTranscript? view;
    private Dictionary<string, double>? usage;
    // Tool calls of the turn, for the approvals that name them.
    private readonly Dictionary<string, DshCall> tools = new();
    // Requests waiting for the user, by the id the manager knows.
    private readonly Dictionary<string, DshAsk> asks = new();
    // Subagents being followed, by native id.
    private readonly Dictionary<string, DshTranscript> children = new();
    // Side chats, by native id.
    private readonly Dictionary<string, DshSide> sides = new();
    // The replies being streamed, by attempt.
    private readonly Dictionary<string, DshAttempt> attempts = new();
    // The output of commands in the background being read, by stream.
    private readonly Dictionary<string, DshJobOutput> outputs = new();

    // dshAskWait is how long an approval waits for the tool call it is about:
    // they come on two streams.
    public static TimeSpan AskWait = TimeSpan.FromMilliseconds(500);

    public DshConn(Action<JsonNode?> input, Action<JsonObject> output)
    {
        this.input = input;
        this.output = output;
    }

    // Call asks dsh (mu held); then says what to tell the manager.
    private void Call(string method, JsonObject args, Func<JsonNode?, JsonObject?, List<JsonObject>> then)
    {
        next++;
        var id = "c" + next;
        calls[id] = then;
        try
        {
            input(new JsonObject { ["id"] = id, ["call"] = method, ["args"] = args });
        }
        catch
        {
            calls.Remove(id);
            throw;
        }
    }

    // Answer passes dsh's answer to the manager's request id.
    private Func<JsonNode?, JsonObject?, List<JsonObject>> Answer(string id, Func<JsonNode?, JsonObject?>? result) =>
        (value, err) =>
        {
            if (err != null)
            {
                return
                [
                    new JsonObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["id"] = id,
                        ["error"] = new JsonObject { ["code"] = err["code"]?.DeepClone(), ["message"] = ErrorText(err) },
                    },
                ];
            }
            var res = result != null ? result(value) ?? new JsonObject() : new JsonObject();
            return [new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = res }];
        };

    private static string ErrorText(JsonObject err)
    {
        switch (Json.Str(err["code"]))
        {
            case "session/writer-held":
                return "another program is using this session";
            case "session/migration-required":
                return "this session is in an older dsh format; open it in dsh once to convert it";
        }
        return DshEvents.Failure(err);
    }

    private static readonly List<JsonObject> None = new();

    // Input takes a message from the manager. Messages told back are emitted
    // after the lock is released.
    public void Input(JsonNode v)
    {
        if (v is not JsonObject msg)
        {
            throw new InvalidOperationException("unsupported message");
        }
        List<JsonObject> outs;
        lock (mu)
        {
            outs = Handle(msg);
        }
        foreach (var m in outs)
        {
            output(m);
        }
    }

    private List<JsonObject> Handle(JsonObject msg)
    {
        var id = Json.Str(msg["id"]);
        var p = Json.Obj(msg["params"]);
        JsonObject Request(JsonObject more)
        {
            var r = new JsonObject { ["sessionId"] = session };
            foreach (var kv in more)
            {
                r[kv.Key] = kv.Value?.DeepClone();
            }
            return new JsonObject { ["request"] = r };
        }
        switch (Json.Str(msg["method"]))
        {
            case "":
                Reply(id, msg);
                return None;
            case "initialize":
                if (!ready || client.Length == 0)
                {
                    init = id;
                    return None;
                }
                return [new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = new JsonObject() }];
            case "session/new":
                Call("session/create", new JsonObject { ["request"] = new JsonObject { ["cwd"] = p["cwd"]?.DeepClone() } }, Opened(id));
                return None;
            case "session/resume":
                // session/create would make another session of one with a turn.
                // Asking for its commands makes dsh load the one there is, so a
                // session that cannot be opened says so now, not with a message.
                Call("commands/list", new JsonObject { ["agentId"] = p["sessionId"]?.DeepClone() }, (_, err) => Opened(id)(p, err));
                return None;
            case "session/fork":
                Call("session/fork", new JsonObject { ["request"] = new JsonObject { ["sessionId"] = p["sessionId"]?.DeepClone() } }, Opened(id));
                return None;
            case "session/prompt":
                {
                    var mode = Json.Bool(p["steer"]) ? "steer" : "queue";
                    Call("session/prompt", Request(new JsonObject { ["requestId"] = id, ["mode"] = mode, ["content"] = p["prompt"]?.DeepClone() }), Answer(id, null));
                    return None;
                }
            case "side/open":
                Call("session/fork", new JsonObject { ["request"] = new JsonObject { ["sessionId"] = session, ["origin"] = "side" } }, SideOpened(id));
                return None;
            case "side/prompt":
                SidePrompt(id, p);
                return None;
            case "side/cancel":
                Call("session/cancel", new JsonObject { ["request"] = new JsonObject { ["sessionId"] = p["sessionId"]?.DeepClone() } }, (_, _) => None);
                return None;
            case "side/close":
                {
                    var side = Json.Str(p["sessionId"]);
                    sides.Remove(side);
                    input(new JsonObject { ["cancel"] = "side:" + side });
                    Call("session/cancel", new JsonObject { ["request"] = new JsonObject { ["sessionId"] = side } }, Answer(id, null));
                    return None;
                }
            case "job/kill":
                Call("job/kill", Request(new JsonObject { ["jobId"] = p["jobId"]?.DeepClone() }), Answer(id, null));
                return None;
            case "subagent/stop":
                Call("subagents/interruptByUser", new JsonObject { ["childSessionId"] = p["sessionId"]?.DeepClone() }, Answer(id, null));
                return None;
            case "job/output":
                {
                    var stream = "output:" + id;
                    outputs[stream] = new DshJobOutput { Id = id };
                    input(new JsonObject { ["id"] = stream, ["open"] = "job/follow", ["args"] = Request(new JsonObject { ["jobId"] = p["jobId"]?.DeepClone() }) });
                    return None;
                }
            case "session/cancel":
                Call("session/cancel", Request(new JsonObject()), (_, _) => None);
                return None;
            case "session/command":
                Command(id, p, Request);
                return None;
            case "session/set_model":
                {
                    var model = Json.Str(p["model"]);
                    var slash = model.IndexOf('/');
                    var provider = slash < 0 ? model : model[..slash];
                    var name = slash < 0 ? "" : model[(slash + 1)..];
                    var sel = new JsonObject { ["provider"] = provider, ["model"] = name };
                    var effort = Json.Str(p["effort"]);
                    if (effort.Length > 0) sel["reasoningEffort"] = effort;
                    Call("session/selectModel", Request(sel), Answer(id, null));
                    return None;
                }
            case "session/set_permissions":
                Call("permissionPresets/set", Request(new JsonObject { ["preset"] = p["preset"]?.DeepClone() }), Answer(id, null));
                return None;
            case "session/rename":
                Call("session/rename", Request(new JsonObject { ["title"] = p["title"]?.DeepClone() }), Answer(id, null));
                return None;
            case "models/catalog":
            case "permissionPresets/catalog":
            case "account/getState":
                Call(Json.Str(msg["method"]), new JsonObject(), Answer(id, v => Json.Obj(v)));
                return None;
            case "account/getBalance":
                {
                    // What dsh tells DeepSeek of the asking page.
                    var cl = new JsonObject { ["version"] = "0.3", ["locale"] = "en", ["timezoneOffsetSeconds"] = 0 };
                    Call("account/getBalance", new JsonObject { ["client"] = cl }, Answer(id, v => Json.Obj(v)));
                    return None;
                }
            case "commands/list":
                Call("commands/list", new JsonObject { ["agentId"] = session }, Answer(id, v => new JsonObject { ["commands"] = v?.DeepClone() }));
                return None;
            case "skills/list":
                Call("skills/list", new JsonObject { ["request"] = new JsonObject { ["sessionId"] = session } }, Answer(id, v => Json.Obj(v)));
                return None;
        }
        throw new InvalidOperationException("unsupported request: " + Json.Str(msg["method"]));
    }

    // Command runs a "/" line. dsh answers null to one it has no command for:
    // with a prompt given, the line is sent to the model instead, where dsh
    // reads "/name" as a skill to use.
    private void Command(string id, JsonObject p, Func<JsonObject, JsonObject> request)
    {
        var args = new JsonObject { ["agentId"] = session, ["line"] = p["line"]?.DeepClone(), ["submittedAttachments"] = new JsonArray() };
        var done = Answer(id, v => Json.Obj(Json.Obj(v)["result"]));
        Call("commands/execute", args, (value, err) =>
        {
            if (err != null || value != null || p["prompt"] == null)
            {
                return done(value, err);
            }
            var sent = Answer(id, _ => new JsonObject { ["prompted"] = true });
            try
            {
                Call("session/prompt", request(new JsonObject { ["requestId"] = id, ["mode"] = "queue", ["content"] = p["prompt"]?.DeepClone() }), sent);
            }
            catch (Exception ex)
            {
                return sent(null, new JsonObject { ["message"] = ex.Message });
            }
            return None;
        });
    }

    // Opened follows the session a create or fork answered with; its first
    // snapshot answers the manager.
    private Func<JsonNode?, JsonObject?, List<JsonObject>> Opened(string id) =>
        (value, err) =>
        {
            if (err != null)
            {
                return Answer(id, null)(null, err);
            }
            session = Json.Str(Json.Obj(value)["sessionId"]);
            view = new DshTranscript(session);
            init = id;
            input(new JsonObject { ["id"] = "control", ["open"] = "session/control", ["args"] = new JsonObject() });
            Follow("session", new JsonObject { ["kind"] = "session", ["sessionId"] = session });
            input(new JsonObject
            {
                ["id"] = "jobs",
                ["open"] = "job/list",
                ["args"] = new JsonObject { ["request"] = new JsonObject { ["sessionId"] = session } },
            });
            return None;
        };

    private Func<JsonNode?, JsonObject?, List<JsonObject>> SideOpened(string id) =>
        Answer(id, value =>
        {
            var side = Json.Str(Json.Obj(value)["sessionId"]);
            sides[side] = new DshSide { View = new DshTranscript(side) };
            Follow("side:" + side, new JsonObject { ["kind"] = "session", ["sessionId"] = side });
            return new JsonObject { ["sessionId"] = side };
        });

    // SidePrompt asks in a side chat; the answer to it comes when dsh has
    // finished. With steer, the text goes into the answer being given.
    private void SidePrompt(string id, JsonObject p)
    {
        var side = Json.Str(p["sessionId"]);
        if (!sides.TryGetValue(side, out var s))
        {
            throw new InvalidOperationException("the side chat is closed");
        }
        if (s.Lost)
        {
            s.Lost = false;
            Follow("side:" + side, new JsonObject { ["kind"] = "session", ["sessionId"] = side });
        }
        var mode = "queue";
        if (Json.Bool(p["steer"]))
        {
            mode = "steer";
        }
        else
        {
            s.Waiting = id;
        }
        var req = new JsonObject
        {
            ["sessionId"] = side,
            ["requestId"] = id,
            ["mode"] = mode,
            ["content"] = p["prompt"]?.DeepClone(),
        };
        Call("session/prompt", new JsonObject { ["request"] = req }, (value, err) =>
        {
            if (err == null && mode == "queue")
            {
                return None;
            }
            if (s.Waiting == id)
            {
                s.Waiting = null;
            }
            return Answer(id, null)(value, err);
        });
    }

    // SideFollowed takes an item of a side chat's stream.
    private List<JsonObject> SideFollowed(string side, JsonObject item)
    {
        if (!sides.TryGetValue(side, out var s))
        {
            return None;
        }
        if (Json.Str(item["type"]) == "assistant-stream")
        {
            return Stream(s.View, Json.Obj(item["frame"]));
        }
        if (Json.Str(item["type"]) != "event")
        {
            return None;
        }
        var e = Json.Obj(item["event"]);
        var res = DshEvents.Live(s.View.Show(e));
        foreach (var msg in res)
        {
            // The manager tells side chats apart by their session.
            Json.Obj(msg["params"])["sessionId"] = side;
        }
        switch (Json.Str(e["type"]))
        {
            case "turn/start":
                s.Unseen = false;
                break;
            case "tool/call":
                res.AddRange(ToolCalled(Json.Obj(e["data"])));
                break;
            case "tool/result":
                ToolDone(Json.Obj(e["data"]));
                break;
            case "turn/end":
                s.View.Streamed.Clear();
                if (s.Unseen)
                {
                    // Of the answer before.
                    s.Unseen = false;
                }
                else if (s.Waiting is { } waiting)
                {
                    s.Waiting = null;
                    res.Add(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = waiting, ["result"] = new JsonObject() });
                }
                break;
        }
        return res;
    }

    // OutputRead gathers what a command in the background has written so far;
    // dsh would go on with what it writes next.
    private List<JsonObject> OutputRead(string stream, JsonObject item)
    {
        if (!outputs.TryGetValue(stream, out var o))
        {
            return None;
        }
        var done = false;
        switch (Json.Str(item["type"]))
        {
            case "opened":
                o.Total = Json.Num(Json.Obj(Json.Obj(item["job"])["output"])["total"]);
                done = Json.Num(item["from"]) >= o.Total;
                break;
            case "output":
                foreach (var chunk in Json.List(item["chunks"]))
                {
                    o.Text.Append(Json.Str(Json.Obj(chunk)["text"]));
                }
                done = Json.Num(item["next"]) >= o.Total;
                break;
            case "status":
                done = true;
                break;
        }
        if (!done)
        {
            return None;
        }
        outputs.Remove(stream);
        input(new JsonObject { ["cancel"] = stream });
        return [new JsonObject { ["jsonrpc"] = "2.0", ["id"] = o.Id, ["result"] = new JsonObject { ["text"] = o.Text.ToString() } }];
    }

    private void Follow(string id, JsonObject address)
    {
        input(new JsonObject
        {
            ["id"] = id,
            ["open"] = "session/follow",
            ["args"] = new JsonObject
            {
                ["request"] = new JsonObject
                {
                    ["address"] = address.DeepClone(),
                    ["assistantStream"] = true,
                    ["maxMessages"] = 1,
                },
            },
        });
    }

    // Receive takes a frame from dsh. Frames come one at a time.
    public void Receive(JsonObject v)
    {
        List<JsonObject> res;
        lock (mu)
        {
            res = Frame(v);
        }
        foreach (var msg in res)
        {
            output(msg);
        }
    }

    private List<JsonObject> Frame(JsonObject v)
    {
        if (Json.Str(v["type"]) == "stderr")
        {
            return [v];
        }
        if (Json.Bool(v["ready"]))
        {
            ready = true;
            input(new JsonObject { ["id"] = "events", ["open"] = "$events", ["args"] = new JsonObject() });
            return None;
        }
        var id = Json.Str(v["id"]);
        if (calls.TryGetValue(id, out var then))
        {
            calls.Remove(id);
            var failed = v["error"] != null ? Json.Obj(v["error"]) : null;
            return then(v["value"], failed);
        }
        if (Json.Bool(v["end"]))
        {
            if (outputs.TryGetValue(id, out var o))
            {
                outputs.Remove(id);
                if (v["error"] == null)
                {
                    return [new JsonObject { ["jsonrpc"] = "2.0", ["id"] = o.Id, ["result"] = new JsonObject { ["text"] = o.Text.ToString() } }];
                }
                return Answer(o.Id, null)(null, Json.Obj(v["error"]));
            }
            // Nothing more is heard of a subagent or a side chat whose stream
            // ended: they must not look at work for good.
            if (id.StartsWith("child:", StringComparison.Ordinal))
            {
                var child = id["child:".Length..];
                if (children.Remove(child))
                {
                    return [Child(child, "", false)];
                }
            }
            if (id.StartsWith("side:", StringComparison.Ordinal) && sides.TryGetValue(id["side:".Length..], out var s))
            {
                var waiting = s.Waiting;
                s.Waiting = null;
                s.Lost = true;
                if (waiting != null)
                {
                    // Nobody would see the rest of the answer.
                    s.Unseen = true;
                    var sideId = id["side:".Length..];
                    Call("session/cancel", new JsonObject { ["request"] = new JsonObject { ["sessionId"] = sideId } }, (_, _) => None);
                    return Answer(waiting, null)(null, new JsonObject { ["message"] = "dsh ended the answer" });
                }
            }
            if (v["error"] != null && id == "session" && init != null)
            {
                var waitingInit = init;
                init = null;
                return Answer(waitingInit, null)(null, Json.Obj(v["error"]));
            }
            else if (v["error"] != null && (id == "session" || id == "events"))
            {
                // Without its stream the session would look stuck.
                return [new JsonObject { ["method"] = "dsh/lost", ["params"] = new JsonObject { ["message"] = ErrorText(Json.Obj(v["error"])) } }];
            }
            return None;
        }
        var item = Json.Obj(v["item"]);
        if (id == "events")
        {
            return Event(item);
        }
        if (id == "control")
        {
            if (Json.Str(item["type"]) != "projection" || Json.Str(item["sessionId"]) != session)
            {
                return None;
            }
            var values = new JsonObject();
            foreach (var raw in Json.List(item["changes"]))
            {
                values[Json.Str(Json.Obj(raw)["key"])] = Json.Obj(raw)["val"]?.DeepClone();
            }
            return DshEvents.State(values);
        }
        if (id == "session")
        {
            return Followed(item);
        }
        if (id == "jobs")
        {
            return [new JsonObject { ["method"] = "dsh/jobs", ["params"] = new JsonObject { ["jobs"] = item["jobs"]?.DeepClone() } }];
        }
        if (id.StartsWith("output:", StringComparison.Ordinal))
        {
            return OutputRead(id, item);
        }
        if (id.StartsWith("child:", StringComparison.Ordinal))
        {
            return ChildFollowed(id["child:".Length..], item);
        }
        if (id.StartsWith("side:", StringComparison.Ordinal))
        {
            return SideFollowed(id["side:".Length..], item);
        }
        return None;
    }

    // Followed takes an item of the session's own stream.
    private List<JsonObject> Followed(JsonObject item)
    {
        switch (Json.Str(item["type"]))
        {
            case "snapshot":
                {
                    if (init == null)
                    {
                        return None;
                    }
                    var id = init;
                    init = null;
                    var values = Json.Obj(Json.Obj(item["projections"])["values"]);
                    dir = Json.Str(values["workingDirectory"]);
                    host = Json.Str(Json.Obj(values["workingDirectoryHost"])["id"]);
                    var res = new List<JsonObject>
                    {
                        new()
                        {
                            ["jsonrpc"] = "2.0",
                            ["id"] = id,
                            ["result"] = new JsonObject { ["sessionId"] = session, ["values"] = values.DeepClone() },
                        },
                    };
                    var state = DshEvents.State(values);
                    foreach (var s in state)
                    {
                        Json.Obj(s["params"])["opened"] = true;
                    }
                    res.AddRange(state);
                    return res;
                }
            case "assistant-stream":
                return Stream(view!, Json.Obj(item["frame"]));
            case "event":
                return Happened(Json.Obj(item["event"]));
        }
        return None;
    }

    private List<JsonObject> Stream(DshTranscript view, JsonObject f)
    {
        var id = Json.Str(f["attemptId"]);
        attempts.TryGetValue(id, out var at);
        switch (Json.Str(f["type"]))
        {
            case "start":
                attempts[id] = new DshAttempt { Turn = Json.Num(f["turn"]), Step = Json.Num(f["step"]) };
                break;
            case "end":
                attempts.Remove(id);
                // An attempt that failed is not part of the session: dsh tries
                // the step again, and its history has no trace of the text.
                if (at == null || at.Keys.Count == 0 || Json.Str(Json.Obj(f["outcome"])["eventType"]) == "assistant/message")
                {
                    return None;
                }
                foreach (var k in at.Keys)
                {
                    view.Streamed.Remove(k);
                }
                var ids = new JsonArray();
                foreach (var k in at.Keys)
                {
                    ids.Add(k);
                }
                return [view.Update(new JsonObject { ["sessionUpdate"] = "reply_dropped", ["itemIds"] = ids, ["text"] = at.Text })];
            case "chunk":
                {
                    var chunk = Json.Obj(f["chunk"]);
                    var kind = Json.Str(chunk["type"]) switch
                    {
                        "text-delta" => "agent_message_chunk",
                        "reasoning-delta" => "agent_thought_chunk",
                        _ => "",
                    };
                    var text = Json.Str(chunk["text"]);
                    if (at == null || kind.Length == 0 || text.Length == 0)
                    {
                        return None;
                    }
                    var key = DshTranscript.BlockKey(view.Session, at.Turn, at.Step, (int)Json.Num(chunk["index"]));
                    view.Streamed[key] = true;
                    if (!at.Keys.Contains(key))
                    {
                        at.Keys.Add(key);
                    }
                    if (kind == "agent_message_chunk")
                    {
                        at.Text += text;
                    }
                    return
                    [
                        view.Update(new JsonObject
                        {
                            ["sessionUpdate"] = kind,
                            ["itemId"] = key,
                            ["content"] = new JsonObject { ["type"] = "text", ["text"] = text },
                        }),
                    ];
                }
        }
        return None;
    }

    // Happened takes one event of the session.
    private List<JsonObject> Happened(JsonObject e)
    {
        var d = Json.Obj(e["data"]);
        var before = new List<JsonObject>();
        var after = new List<JsonObject>();
        switch (Json.Str(e["type"]))
        {
            case "workspace-root/change":
                dir = Json.Str(d["cwd"]);
                host = Json.Str(Json.Obj(d["host"])["id"]);
                break;
            case "turn/start":
                usage = null;
                before.Add(new JsonObject { ["method"] = "dsh/turn", ["params"] = new JsonObject { ["state"] = "started" } });
                break;
            case "turn/end":
                {
                    var reason = Json.Obj(d["reason"]);
                    var par = new JsonObject
                    {
                        ["state"] = "ended",
                        ["reason"] = reason["kind"]?.DeepClone(),
                        ["usage"] = Usage(usage),
                    };
                    if (Json.Str(reason["kind"]) == "error")
                    {
                        par["error"] = DshEvents.Failure(reason["error"]);
                    }
                    usage = null;
                    view!.Streamed.Clear();
                    after.Add(new JsonObject { ["method"] = "dsh/turn", ["params"] = par });
                    break;
                }
            case "assistant/message":
                {
                    usage ??= new Dictionary<string, double>();
                    foreach (var kv in Json.Obj(d["usage"]))
                    {
                        var cur = usage.TryGetValue(kv.Key, out var c) ? c : 0;
                        usage[kv.Key] = cur + Json.Num(kv.Value);
                    }
                    break;
                }
            case "tool/call":
                after.AddRange(ToolCalled(d));
                break;
            case "tool/result":
                ToolDone(d);
                break;
            case "subagent/catalog":
                {
                    var child = Json.Str(d["childId"]);
                    if (child.Length > 0 && !children.ContainsKey(child))
                    {
                        children[child] = new DshTranscript(child);
                        Follow("child:" + child, new JsonObject
                        {
                            ["kind"] = "subagent",
                            ["parentSessionId"] = session,
                            ["childSessionId"] = child,
                            ["mode"] = d["mode"]?.DeepClone(),
                        });
                        var name = Json.Str(d["label"]);
                        if (name.Length == 0)
                        {
                            name = Json.Str(d["name"]);
                        }
                        after.Add(Child(child, name, true));
                    }
                    break;
                }
        }
        var res = new List<JsonObject>();
        res.AddRange(before);
        res.AddRange(DshEvents.Live(view!.Show(e)));
        res.AddRange(after);
        return res;
    }

    // ToolCalled remembers a call's arguments and lets an approval waiting for
    // them go on.
    private List<JsonObject> ToolCalled(JsonObject d)
    {
        var id = Json.Str(d["callId"]);
        tools[id] = new DshCall { Name = Json.Str(d["name"]), Args = DshEvents.Arguments(d["arguments"]) };
        foreach (var kv in asks)
        {
            if (kv.Value.Held != null && kv.Value.Call == id)
            {
                return Release(kv.Key);
            }
        }
        return None;
    }

    private void ToolDone(JsonObject d)
    {
        tools.Remove(Json.Str(Json.Obj(d["message"])["toolCallId"]));
    }

    // Child says whether a subagent is at work.
    private static JsonObject Child(string child, string name, bool busy) =>
        new() { ["method"] = "dsh/child", ["params"] = new JsonObject { ["id"] = child, ["name"] = name, ["busy"] = busy } };

    private static JsonObject? Usage(Dictionary<string, double>? u)
    {
        if (u == null)
        {
            return null;
        }
        // inputTokens leaves out what the cache served.
        double Get(string k) => u.TryGetValue(k, out var v) ? v : 0;
        return new JsonObject
        {
            ["inputTokens"] = Get("inputTokens"),
            ["outputTokens"] = Get("outputTokens"),
            ["cachedReadTokens"] = Get("cacheReadTokens"),
            ["cachedWriteTokens"] = Get("cacheWriteTokens"),
        };
    }

    // ChildFollowed shows a subagent's tool calls as lines under the row that
    // started it. Its replies stay in its own session.
    private List<JsonObject> ChildFollowed(string child, JsonObject item)
    {
        if (!children.TryGetValue(child, out var childView))
        {
            return None;
        }
        var events = new List<JsonNode>();
        switch (Json.Str(item["type"]))
        {
            case "snapshot":
                foreach (var r in Json.List(item["records"]))
                {
                    if (r != null) events.Add(r);
                }
                break;
            case "event":
                events.Add(item);
                break;
        }
        var res = new List<JsonObject>();
        foreach (var raw in events)
        {
            var e = Json.Obj(Json.Obj(raw)["event"]);
            var after = new List<JsonObject>();
            switch (Json.Str(e["type"]))
            {
                case "tool/call":
                    after.AddRange(ToolCalled(Json.Obj(e["data"])));
                    break;
                case "tool/result":
                    ToolDone(Json.Obj(e["data"]));
                    break;
                case "turn/start":
                    after.Add(Child(child, "", true));
                    break;
                case "turn/end":
                    {
                        var ended = Child(child, "", false);
                        Json.Obj(ended["params"])["reason"] = Json.Obj(Json.Obj(e["data"])["reason"])["kind"]?.DeepClone();
                        after.Add(ended);
                        break;
                    }
            }
            foreach (var s in childView.Show(e))
            {
                if (ChildLine(s, view!.Starts.TryGetValue(child, out var c) ? c : "") is { } u)
                {
                    res.Add(u);
                }
            }
            res.AddRange(after);
        }
        return res;
    }

    // ChildLine is a subagent's row as a line under its call, null for rows
    // that have no line.
    private static JsonObject? ChildLine(DshShown s, string call)
    {
        var u = Json.Obj(Json.Obj(s.Data["params"])["update"]);
        if (s.Kind != "native" || call.Length == 0 || !Json.Str(u["sessionUpdate"]).StartsWith("tool_call", StringComparison.Ordinal))
        {
            return null;
        }
        var line = new JsonObject { ["parentToolCallId"] = call };
        foreach (var k in new[] { "sessionUpdate", "toolCallId", "name", "title", "status", "exitCode" })
        {
            if (u[k] != null)
            {
                line[k] = u[k]!.DeepClone();
            }
        }
        if (u["args"] != null)
        {
            line["args"] = DshEvents.Slim(u["args"], 0);
        }
        return new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = "session/update",
            ["params"] = new JsonObject
            {
                ["sessionId"] = Json.Obj(s.Data["params"])["sessionId"]?.DeepClone(),
                ["update"] = line,
            },
        };
    }

    // Event takes an item of dsh's client events: what it asks the user.
    private List<JsonObject> Event(JsonObject item)
    {
        switch (Json.Str(item["type"]))
        {
            case "ready":
                client = Json.Str(item["clientId"]);
                if (init != null && session.Length == 0)
                {
                    var id = init;
                    init = null;
                    return [new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = new JsonObject() }];
                }
                break;
            case "waterfall":
                return Asked(item);
            case "cancel":
                {
                    var key = "ask:" + Json.Str(item["eventId"]);
                    if (asks.TryGetValue(key, out var a))
                    {
                        asks.Remove(key);
                        return
                        [
                            new JsonObject
                            {
                                ["method"] = "dsh/resolved",
                                ["params"] = new JsonObject { ["id"] = key, ["sessionId"] = a.Agent },
                            },
                        ];
                    }
                    break;
                }
        }
        return None;
    }

    private List<JsonObject> Asked(JsonObject item)
    {
        var req = Json.Obj(item["request"]);
        var agent = Json.Str(item["agentId"]);
        var ev = Json.Str(item["eventId"]);
        var key = "ask:" + ev;
        JsonObject Ask(DshAsk a, string method, JsonObject par)
        {
            a.Event = ev;
            a.Agent = agent;
            asks[key] = a;
            par["sessionId"] = agent;
            return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = key, ["method"] = method, ["params"] = par };
        }
        switch (Json.Str(item["event"]))
        {
            case "approval/request":
                {
                    var call = Json.Str(req["callId"]);
                    var reason = Json.Str(Json.Obj(req["displayReason"])["en"]);
                    if (reason.Length == 0)
                    {
                        reason = Json.Str(req["reason"]);
                    }
                    var msg = Ask(new DshAsk { Kind = "approval", Call = call }, "session/request_permission", new JsonObject
                    {
                        ["reason"] = reason,
                        ["toolCall"] = new JsonObject
                        {
                            ["toolCallId"] = call,
                            ["name"] = req["toolName"]?.DeepClone(),
                            ["title"] = req["toolName"]?.DeepClone(),
                        },
                        ["options"] = new JsonArray
                        {
                            new JsonObject { ["optionId"] = "allowed-once", ["kind"] = "allow_once", ["name"] = "Allow once" },
                            new JsonObject { ["optionId"] = "rejected", ["kind"] = "reject_once", ["name"] = "Reject" },
                        },
                    });
                    asks[key].Held = msg;
                    if (tools.ContainsKey(call) || call.Length == 0)
                    {
                        return Release(key);
                    }
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(AskWait).ConfigureAwait(false);
                        List<JsonObject> res;
                        lock (mu)
                        {
                            res = Release(key);
                        }
                        foreach (var m in res)
                        {
                            output(m);
                        }
                    });
                    return None;
                }
            case "user-questions/request":
                {
                    var questions = Json.List(req["questions"]);
                    if (questions.Count == 1)
                    {
                        var q = Json.Obj(questions[0]);
                        if (Json.Str(Json.Obj(q["intent"])["kind"]) == "plan-review")
                        {
                            return
                            [
                                Ask(
                                    new DshAsk { Kind = "plan", Questions = (JsonArray)questions.DeepClone() },
                                    "dsh/plan",
                                    new JsonObject { ["plan"] = q["detail"]?.DeepClone() }),
                            ];
                        }
                    }
                    return
                    [
                        Ask(
                            new DshAsk { Kind = "questions", Questions = (JsonArray)questions.DeepClone() },
                            "dsh/questions",
                            new JsonObject { ["questions"] = questions.DeepClone() }),
                    ];
                }
        }
        return None;
    }

    // Release sends an approval that was held back, with what is known of its
    // tool call.
    private List<JsonObject> Release(string key)
    {
        if (!asks.TryGetValue(key, out var a) || a.Held == null)
        {
            return None;
        }
        var msg = a.Held;
        a.Held = null;
        if (tools.TryGetValue(a.Call, out var t))
        {
            var tc = Json.Obj(Json.Obj(msg["params"])["toolCall"]);
            tc["name"] = DshEvents.ToolName(t.Name);
            tc["title"] = t.Name;
            tc["rawInput"] = t.Args.DeepClone();
            tc["kind"] = ToolKind(t.Name);
        }
        if (a.Agent == session && host.Length == 0 && dir.Length > 0)
        {
            Json.Obj(msg["params"])["cwd"] = dir;
        }
        return [msg];
    }

    private static string ToolKind(string name) => DshEvents.ToolName(name) switch
    {
        "Shell" => "execute",
        "Edit" or "Write" => "edit",
        "Read" => "read",
        _ => "",
    };

    // Reply answers a request of dsh's with the manager's response to it.
    private void Reply(string key, JsonObject msg)
    {
        if (!asks.TryGetValue(key, out var a))
        {
            throw new InvalidOperationException("the request is no longer waiting");
        }
        var result = Json.Obj(msg["result"]);
        JsonNode? value;
        switch (a.Kind)
        {
            case "approval":
                {
                    value = "cancelled";
                    var o = Json.Str(Json.Obj(result["outcome"])["optionId"]);
                    if (o.Length > 0)
                    {
                        value = o;
                    }
                    break;
                }
            default:
                value = new JsonObject { ["answers"] = result["answers"]?.DeepClone() };
                break;
        }
        var outcome = new JsonObject { ["kind"] = "result", ["value"] = value };
        Call("$events/result", new JsonObject { ["clientId"] = client, ["eventId"] = a.Event, ["outcome"] = outcome }, (_, _) => None);
        asks.Remove(key);
    }
}

internal sealed class DshSide
{
    public DshTranscript View = null!;
    // The manager's request that ends with the running answer.
    public string? Waiting;
    // dsh ended its stream: followed again with the next question.
    // unseen: the answer it was lost in has not ended, as far as is known.
    public bool Lost;
    public bool Unseen;
}

internal sealed class DshCall
{
    public string Name = "";
    public JsonObject Args = new();
}

internal sealed class DshJobOutput
{
    public string Id = "";
    public double Total;
    public readonly StringBuilder Text = new();
}

internal sealed class DshAttempt
{
    public double Turn;
    public double Step;
    // The blocks streamed.
    public readonly List<string> Keys = new();
    // The reply's text, without the thinking.
    public string Text = "";
}

internal sealed class DshAsk
{
    // dsh's id for the request.
    public string Event = "";
    public string Agent = "";
    // approval, questions, plan
    public string Kind = "";
    // An approval held back until its tool call is known.
    public JsonObject? Held;
    public string Call = "";
    public JsonArray? Questions;
}
