using System;
using System.Linq;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// Manager, part four: what the engines say. Every record the CLI writes
// arrives here, and the three protocols are handled in their own branches,
// then reduced to two kinds of output: an event for the page, and a change to
// the session's state (manager.go's receive).
internal sealed partial class Manager
{
    // OnMessage is one line of an engine's stdout (or a stderr line, as
    // {"type":"stderr"}). A record from a process that is no longer the
    // session's engine is dropped: a restarted engine must not hear the old
    // one (manager.go's generation).
    public void OnMessage(Runtime r, JsonObject v)
    {
        lock (mu)
        {
            if (Json.Str(v["type"]) == "stderr")
            {
                Emit(r.Session.ID, "diagnostic", new JsonObject { ["text"] = Json.Str(v["line"]) });
                return;
            }
            r.Last = DateTime.UtcNow;
            switch (r.Session.Agent)
            {
                case "codex":
                    CodexRecord(r, v);
                    break;
                case "agy":
                case "opencode":
                    AgyRecord(r, v);
                    break;
                case "dsh":
                    DshRecord(r, v);
                    break;
                default:
                    ClaudeRecord(r, v);
                    break;
            }
        }
    }

    // ---- DeepSeek: headless --json -----------------------------------------
    //
    // One `dsh headless --json` process per message writes newline-delimited
    // events: session, status (turn_start/step_start/step_end/turn_end),
    // thinking, text, tool_call, tool_result, final. The page's transcript
    // reads Claude's shapes for dsh too, so the committed reply is emitted as
    // an assistant record.

    private void DshRecord(Runtime r, JsonObject v)
    {
        var type = Json.Str(v["type"]);
        switch (type)
        {
            case "session":
                {
                    var sid = Json.Str(v["sessionId"]);
                    if (sid.Length > 0 && sid != r.Session.NativeID)
                    {
                        MoveToNative(r, sid);
                    }
                    return;
                }
            case "text":
                r.Reply += Json.Str(v["text"]);
                return;
            case "thinking":
                return;
            case "final":
                {
                    r.DshFinal = true;
                    var text = Json.Str(v["text"]);
                    if (text.Length > 0)
                    {
                        r.Reply = text;
                        Emit(r.Session.ID, "native", new JsonObject
                        {
                            ["type"] = "assistant",
                            ["uuid"] = "dsh:" + Id.Next(),
                            ["message"] = new JsonObject
                            {
                                ["id"] = "dsh:" + Id.Next(),
                                ["role"] = "assistant",
                                ["content"] = new JsonArray
                                {
                                    new JsonObject { ["type"] = "text", ["text"] = text },
                                },
                            },
                        });
                    }
                    var reason = Json.Obj(v["reason"]);
                    var failed = Json.Str(reason["kind"]) == "error";
                    if (failed)
                    {
                        var message = Json.Str(Json.Obj(reason["error"])["message"]);
                        Emit(r.Session.ID, "error", new JsonObject { ["message"] = message.Length > 0 ? message : "the dsh turn failed" });
                    }
                    EndTurn(r, failed);
                    return;
                }
            default:
                // status / tool_call / tool_result: nothing to add to the
                // transcript yet.
                return;
        }
    }

    // ---- Claude: stream-json ------------------------------------------------

    private void ClaudeRecord(Runtime r, JsonObject v)
    {
        var type = Json.Str(v["type"]);
        if (type == "control_response")
        {
            var response = Json.Obj(v["response"]);
            if (Json.Str(response["request_id"]) == "init")
            {
                if (Json.Str(response["subtype"]) == "error")
                {
                    r.Session.Status = "error";
                    Emit(r.Session.ID, "error", new JsonObject { ["message"] = Json.Str(Json.Obj(response["response"])["message"]) });
                    return;
                }
                r.Ready = true;
                r.Session.Status = "idle";
                Store.Save(r.Session);
                Emit(r.Session.ID, "status", r.Session.ToJson());
                ApplyOptions(r);
            }
            return;
        }
        // The CLI names its session on the records it writes; the page follows
        // it to the native identity (manager.go's session_id branch).
        var sid = Json.Str(v["session_id"]);
        if (sid.Length > 0 && sid != r.Session.NativeID)
        {
            MoveToNative(r, sid);
        }
        if (Json.Str(v["type"]) == "control_request")
        {
            var key = Json.Str(v["request_id"]);
            r.Pending[key] = v.DeepClone().AsObject();
            Emit(r.Session.ID, "approval", ApprovalData(r, key, v));
            r.Session.Status = "waiting";
            r.Session.Attention = AttentionOf(r);
            Emit(r.Session.ID, "status", r.Session.ToJson());
            return;
        }
        if (type == "control_cancel_request")
        {
            var key = Json.Str(v["request_id"]);
            r.Pending.Remove(key);
            Emit(r.Session.ID, "approval_cancelled", new JsonObject { ["id"] = key });
            return;
        }
        if (type == "stream_event")
        {
            // One token-level delta: it is a delta, not a record, so the page
            // gets it as one and does not keep it (stream.go's liveDelta).
            var ev = Json.Obj(v["event"]);
            if (Json.Str(ev["type"]) is "content_block_delta" or "message_delta")
            {
                Emit(r.Session.ID, "delta", new JsonObject
                {
                    ["item"] = Json.Str(Json.Obj(v["event"])["uuid"]) + ":" + Json.Num(ev["index"]),
                    ["channel"] = Json.Str(ev["delta"]) is { Length: > 0 } ? "text" : "text",
                    ["text"] = DeltaText(ev),
                });
                return;
            }
            Emit(r.Session.ID, "native", v);
            return;
        }
        if (type == "assistant")
        {
            var text = ClaudeText(Json.Obj(v["message"])["content"]);
            if (text.Length > 0)
            {
                r.Reply = text;
            }
            Emit(r.Session.ID, "native", v);
            return;
        }
        if (type == "result")
        {
            Emit(r.Session.ID, "native", v);
            var failed = Json.Bool(v["is_error"]) && !r.Interrupted;
            EndTurn(r, failed);
            return;
        }
        if (type == "system" || type == "user")
        {
            Emit(r.Session.ID, "native", v);
            return;
        }
        // prompt_suggestion and anything newer: the page decides what to keep.
        Emit(r.Session.ID, "native", v);
    }

    private static string DeltaText(JsonObject ev)
    {
        var d = Json.Obj(ev["delta"]);
        return Json.Str(d["text"]) is { Length: > 0 } t ? t : Json.Str(d["thinking"]);
    }

    private static string ClaudeText(JsonNode? content)
    {
        // Content is a string or a list of blocks; only the text blocks are
        // the agent's words.
        if (content is JsonValue)
        {
            return Json.Str(content);
        }
        var parts = Json.List(content);
        var text = "";
        foreach (var block in parts)
        {
            if (Json.Str(Json.Obj(block)["type"]) == "text")
            {
                text += Json.Str(Json.Obj(block)["text"]);
            }
        }
        return text;
    }

    // ---- Codex: app-server --------------------------------------------------

    private void CodexRecord(Runtime r, JsonObject v)
    {
        var method = Json.Str(v["method"]);
        if (method.Length == 0)
        {
            // A response to one of the client's requests.
            switch (Json.Str(v["id"]))
            {
                case "thread":
                    if (Json.Obj(v["error"]).Count > 0)
                    {
                        r.Session.Status = "error";
                        Emit(r.Session.ID, "error", new JsonObject { ["message"] = Json.Str(Json.Obj(v["error"])["message"]) });
                        return;
                    }
                    var thread = Json.Obj(Json.Obj(v["result"])["thread"]);
                    var tid = Json.Str(thread["id"]);
                    if (tid.Length > 0)
                    {
                        MoveToNative(r, tid);
                    }
                    r.Ready = true;
                    r.Session.Status = "idle";
                    Store.Save(r.Session);
                    Emit(r.Session.ID, "status", r.Session.ToJson());
                    ApplyOptions(r);
                    break;
                case var id when id.StartsWith("interrupt:", StringComparison.Ordinal):
                    Emit(r.Session.ID, "diagnostic", new JsonObject { ["text"] = "the stop came too late; the turn had ended" });
                    break;
            }
            return;
        }
        if (v["id"] != null && method.StartsWith("item/", StringComparison.Ordinal) && method.EndsWith("requestApproval", StringComparison.Ordinal))
        {
            // Server request (an approval) is answered by the page; it carries
            // an id, and waits.
            r.Pending[Json.Str(v["id"])] = v.DeepClone().AsObject();
            Emit(r.Session.ID, "approval", ApprovalData(r, Json.Str(v["id"]), v));
            r.Session.Status = "waiting";
            r.Session.Attention = AttentionOf(r);
            Emit(r.Session.ID, "status", r.Session.ToJson());
            return;
        }
        switch (method)
        {
            case "turn/started":
                var turn = Json.Obj(Json.Obj(v["params"])["turn"]);
                r.TurnId = Json.Str(turn["id"]);
                if (!r.Turn)
                {
                    // Codex starts turns itself to pursue a goal; they run as
                    // the page's do (manager.go).
                    BeginTurn(r);
                    r.SelfTurn = true;
                }
                if (r.StopAsked)
                {
                    r.StopAsked = false;
                    r.Proc!.Input(Protocols.For("codex").Control(r.Session, "turn/interrupt", new JsonObject { ["threadId"] = r.Session.NativeID, ["turnId"] = r.TurnId }));
                }
                Emit(r.Session.ID, "native", v);
                return;
            case "turn/completed":
                var done = Json.Obj(Json.Obj(v["params"])["turn"]);
                r.Reply = LastAgentText(done) is { Length: > 0 } t ? t : r.Reply;
                Emit(r.Session.ID, "native", v);
                EndTurn(r, Json.Str(done["status"]) is "failed" or "interrupted");
                return;
            case "thread/settings/updated":
                r.Effective = Options.From(Json.Obj(Json.Obj(v["params"])["settings"]));
                Emit(r.Session.ID, "native", v);
                return;
            default:
                if (method.StartsWith("item/", StringComparison.Ordinal))
                {
                    var item = Json.Obj(Json.Obj(v["params"])["item"]);
                    if (method == "item/completed" && Json.Str(item["type"]) == "agentMessage")
                    {
                        r.Reply = Json.Str(Json.List(item["content"]).FirstOrDefault() is { } c ? Json.Obj(c)["text"] : null);
                    }
                }
                Emit(r.Session.ID, "native", v);
                return;
        }
    }

    private static string LastAgentText(JsonObject turn)
    {
        var items = Json.List(turn["items"]);
        var last = "";
        foreach (var it in items)
        {
            if (Json.Str(Json.Obj(it)["type"]) == "agentMessage")
            {
                var content = Json.List(Json.Obj(it)["content"]);
                if (content.Count > 0)
                {
                    last = Json.Str(Json.Obj(content[0])["text"]);
                }
            }
        }
        return last;
    }

    // ---- agy: ACP -----------------------------------------------------------

    private void AgyRecord(Runtime r, JsonObject v)
    {
        var method = Json.Str(v["method"]);
        if (method.Length == 0)
        {
            // A response: initialize, session/new, session/prompt answers.
            var id = Json.Str(v["id"]);
            if (id == "init")
            {
                // OpenCode's session/new takes only the folder and the servers;
                // a resume names the session. agy takes the session id either
                // way, which is what it has always been sent.
                var param = r.Session.Agent == "opencode"
                    ? new JsonObject { ["cwd"] = r.Session.Cwd, ["mcpServers"] = new JsonArray() }
                    : new JsonObject { ["cwd"] = r.Session.Cwd, ["mcpServers"] = new JsonArray(), ["sessionId"] = r.Session.NativeID };
                if (r.Session.Agent == "opencode" && !string.IsNullOrEmpty(r.Session.NativeID))
                {
                    param["sessionId"] = r.Session.NativeID;
                }
                r.Proc!.Input(new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = "session",
                    ["method"] = string.IsNullOrEmpty(r.Session.NativeID) ? "session/new" : "session/resume",
                    ["params"] = param,
                });
                return;
            }
            if (id == "session")
            {
                if (v["error"] != null)
                {
                    r.Session.Status = "error";
                    Emit(r.Session.ID, "error", new JsonObject { ["message"] = Json.Str(Json.Obj(v["error"])["message"]) });
                    return;
                }
                var result = Json.Obj(v["result"]);
                var sid = Json.Str(result["sessionId"]);
                if (sid.Length > 0)
                {
                    MoveToNative(r, sid);
                }
                r.Ready = true;
                r.Session.Status = "idle";
                Store.Save(r.Session);
                Emit(r.Session.ID, "status", r.Session.ToJson());
                ApplyOptions(r);
                return;
            }
            if (id.StartsWith("turn:", StringComparison.Ordinal))
            {
                // Only the last prompt of the turn ends it; an earlier one
                // (a steer) only reports its usage (steer.go
                // agyPromptSettled).
                var index = r.AgyPrompts.IndexOf(id);
                if (index < 0)
                {
                    return;
                }
                if (index == r.AgyPrompts.Count - 1)
                {
                    r.AgyPrompts.Clear();
                    Emit(r.Session.ID, "native", v);
                    EndTurn(r, Json.Str(Json.Obj(v["error"])["message"]).Length > 0 && !r.Interrupted);
                }
            }
            return;
        }
        if (v["id"] != null)
        {
            r.Pending[Json.Str(v["id"])] = v.DeepClone().AsObject();
            Emit(r.Session.ID, "approval", ApprovalData(r, Json.Str(v["id"]), v));
            r.Session.Status = "waiting";
            r.Session.Attention = AttentionOf(r);
            Emit(r.Session.ID, "status", r.Session.ToJson());
            return;
        }
        if (method == "session/update")
        {
            var update = Json.Obj(Json.Obj(v["params"])["update"]);
            var kind = Json.Str(update["sessionUpdate"]);
            switch (kind)
            {
                case "agent_message_chunk":
                    var text = Json.Str(Json.Obj(update["content"])["text"]);
                    if (text.Length > 0)
                    {
                        r.Reply += text;
                        Emit(r.Session.ID, "delta", new JsonObject { ["item"] = "delta:agy:" + r.Generation, ["channel"] = "text", ["text"] = text });
                    }
                    return;
                case "agent_thought_chunk":
                    Emit(r.Session.ID, "delta", new JsonObject { ["item"] = "delta:agy:" + r.Generation, ["channel"] = "thinking", ["text"] = Json.Str(Json.Obj(update["content"])["text"]) });
                    return;
                case "current_mode_update":
                    r.Effective.Mode = Json.Str(update["currentModeId"]);
                    Emit(r.Session.ID, "native", v);
                    return;
                case "available_commands_update":
                    Emit(r.Session.ID, "native", v);
                    return;
                default:
                    Emit(r.Session.ID, "native", v);
                    return;
            }
        }
        Emit(r.Session.ID, "native", v);
    }

    // ---- shared -------------------------------------------------------------

    // MoveToNative follows a session from the token it was made with to the id
    // its CLI gave it: the page keys everything by the native identity, so it
    // is told at once, not at the end of the first turn (manager.go).
    private void MoveToNative(Runtime r, string native)
    {
        var before = r.Session.ID;
        r.Session.NativeID = native;
        r.Session.ID = Session.NativeKey(r.Session.Agent, native);
        if (r.Session.Updated.Length == 0)
        {
            r.Session.Updated = LastUpdated();
        }
        if (sessions.Remove(before))
        {
            sessions[r.Session.ID] = r;
        }
        // The store row the token made is gone: the session's own id is the
        // native one now, and a second row under the old token would list the
        // same session twice (manager.go's moveSessionRows).
        if (before != r.Session.ID)
        {
            Store.Remove(before);
            // The settings were filed under the token the session had before
            // the engine named it; they move with it, and the token's own
            // entry goes: every new session starts under the same empty
            // native id, so leaving it would hand one session's settings to
            // the next.
            var tokenKey = "options:" + Session.NativeKey(r.Session.Agent, "");
            if (Store.Get(tokenKey) is { Length: > 0 } json)
            {
                Store.Set("options:" + r.Session.ID, json);
                Store.Unset(tokenKey);
            }
        }
        Store.Save(r.Session);
        // The row is the session's own settings now, whether they came with
        // the token or from the engine's answer.
        Store.Set("options:" + r.Session.Key, r.Options.ToJson().ToJsonString());
        Emit(r.Session.ID, "status", r.Session.ToJson().DeepClone().AsObject().Also(o => o["previousId"] = before));
    }

    // ApprovalData is what a card shows: the request as the agent wrote it,
    // and what it waits for. The page renders each agent's own shape, so the
    // client does not reduce a request to an IR (manager.go approvalData).
    public static JsonObject ApprovalData(Runtime r, string id, JsonObject request) => new()
    {
        ["id"] = id,
        ["kind"] = Protocols.For(r.Session.Agent).Kind(request),
        ["request"] = request.DeepClone(),
        ["agent"] = r.Session.Agent,
    };
}

// Also keeps a fluent chain readable where an object has to be finished in
// one expression (the native identity's notice).
internal static class Fluent
{
    public static T Also<T>(this T v, Action<T> f)
    {
        f(v);
        return v;
    }
}
