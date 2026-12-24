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
            case "thinking":
                {
                    var text = Json.Str(v["text"]);
                    if (text.Length > 0)
                    {
                        // A whole block at a time: the headless run writes one
                        // event per block, not tokens.
                        DshShow(r, "assistant", new JsonObject
                        {
                            ["type"] = "thinking",
                            ["thinking"] = text,
                        });
                    }
                    return;
                }
            case "text":
                {
                    var text = Json.Str(v["text"]);
                    if (text.Length > 0)
                    {
                        r.Reply += text;
                        r.DshSawText = true;
                        DshShow(r, "assistant", new JsonObject
                        {
                            ["type"] = "text",
                            ["text"] = text,
                        });
                    }
                    return;
                }
            case "tool_call":
                {
                    var callId = Json.Str(v["callId"]);
                    if (callId.Length == 0)
                    {
                        return;
                    }
                    DshShow(r, "assistant", new JsonObject
                    {
                        ["type"] = "tool_use",
                        ["id"] = callId,
                        ["name"] = Json.Str(v["tool"]),
                        ["input"] = v["input"]?.DeepClone() ?? new JsonObject(),
                    });
                    return;
                }
            case "tool_result":
                {
                    var callId = Json.Str(v["callId"]);
                    if (callId.Length == 0)
                    {
                        return;
                    }
                    DshShow(r, "user", new JsonObject
                    {
                        ["type"] = "tool_result",
                        ["tool_use_id"] = callId,
                        ["content"] = Json.Str(v["result"]),
                        ["is_error"] = Json.Str(v["status"]) == "error",
                    });
                    return;
                }
            case "final":
                {
                    r.DshFinal = true;
                    var text = Json.Str(v["text"]);
                    if (text.Length > 0)
                    {
                        r.Reply = text;
                        if (!r.DshSawText)
                        {
                            // Only when the run showed no text of its own: the
                            // final text is the last message already shown, and
                            // showing it again would duplicate the reply.
                            DshShow(r, "assistant", new JsonObject
                            {
                                ["type"] = "text",
                                ["text"] = text,
                            });
                        }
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
                // status / session details: nothing to add to the transcript.
                return;
        }
    }

    // DshShow writes one block of a headless message in the Claude shapes the
    // page already reads (web/src/transcript/claude.ts): a thinking or text
    // block, a tool use, or its result. The headless projection writes a whole
    // block at a time, so each event becomes a native record of its own.
    private void DshShow(Runtime r, string type, JsonObject block)
    {
        var message = new JsonObject
        {
            ["role"] = type == "user" ? "user" : "assistant",
            ["content"] = new JsonArray { block },
        };
        if (type != "user")
        {
            message["id"] = "dsh:" + Id.Next();
        }
        Emit(r.Session.ID, "native", new JsonObject
        {
            ["type"] = type,
            ["uuid"] = "dsh:" + Id.Next(),
            ["message"] = message,
        });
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
            // gets it as one (stream.go's classifyLive). Only text and thinking
            // carry text; the other deltas (a tool's input JSON, a signature)
            // do not.
            var ev = Json.Obj(v["event"]);
            if (Json.Str(ev["type"]) is "content_block_delta" or "message_delta")
            {
                var d = Json.Obj(ev["delta"]);
                var channel = Json.Str(d["type"]) switch
                {
                    "text_delta" => "text",
                    "thinking_delta" => "thinking",
                    _ => "",
                };
                var text = channel == "thinking" ? Json.Str(d["thinking"]) : Json.Str(d["text"]);
                if (channel.Length == 0 || text.Length == 0)
                {
                    return;
                }
                // The same name the completed message's content block will use,
                // so the finished assistant record replaces this streaming
                // block rather than adding a second one.
                var mid = Json.Str(v["api_message_id"]);
                if (mid.Length == 0)
                {
                    mid = Json.Str(Json.Obj(ev["message"])["id"]);
                }
                var d2 = new JsonObject
                {
                    ["item"] = mid + ":" + Json.Str(ev["index"]),
                    ["channel"] = channel,
                    ["text"] = text,
                };
                var parent = Json.Str(v["parent_tool_use_id"]);
                if (parent.Length > 0)
                {
                    d2["parent"] = parent;
                }
                Emit(r.Session.ID, "delta", d2);
                return;
            }
            Emit(r.Session.ID, "native", v);
            return;
        }
        if (type == "assistant")
        {
            // Each reply of the main conversation says how much context it
            // was given (telemetry.go's track): a subagent's replies have
            // their own context.
            if (v["parent_tool_use_id"] == null) ClaudeContext(r, Json.Obj(v["message"]));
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
            ClaudeResult(r, v);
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

    // ClaudeContext: a reply's input tokens (plus cache read and write) are
    // the context it was given; the model in use is kept for the result's
    // window (telemetry.go's claudeContextUsed).
    private void ClaudeContext(Runtime r, JsonObject msg)
    {
        var model = Json.Str(msg["model"]);
        if (model == "<synthetic>") return;
        if (model.Length > 0) r.Effective.Model = model;
        var u = Json.Obj(msg["usage"]);
        if (u["input_tokens"] == null) return;
        var used = Json.Num(u["input_tokens"]) + Json.Num(u["cache_read_input_tokens"]) + Json.Num(u["cache_creation_input_tokens"]);
        if (used <= 0) return;
        r.ContextUsed = used;
        if (r.ContextWindow <= 0 && model.Length > 0)
        {
            // A window learned from an earlier turn of this model.
            if (double.TryParse(Store.Get("context-window:" + model), out var w) && w > 0) r.ContextWindow = w;
        }
    }

    // ClaudeResult: a result's modelUsage names the context window of the
    // model in use, or the largest one named (telemetry.go's claudeWindow).
    private void ClaudeResult(Runtime r, JsonObject v)
    {
        var models = Json.Obj(v["modelUsage"]);
        if (models.Count == 0) return;
        var w = 0.0;
        if (r.Effective.Model.Length > 0 && models[r.Effective.Model] is { } mine) w = Json.Num(Json.Obj(mine)["contextWindow"]);
        if (w <= 0)
        {
            foreach (var kv in models)
            {
                var x = Json.Num(Json.Obj(kv.Value)["contextWindow"]);
                if (x > w) w = x;
            }
        }
        if (w > 0)
        {
            r.ContextWindow = w;
            if (r.Effective.Model.Length > 0)
            {
                Store.Set("context-window:" + r.Effective.Model, w.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            }
        }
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
        // Live deltas: a notification per token, shown as it comes and replaced
        // by the completed item's own record (stream.go's classifyLive). Without
        // this the reply and its reasoning only appeared when each item completed.
        if (method is "item/agentMessage/delta" or "item/reasoning/summaryTextDelta" or "item/reasoning/textDelta")
        {
            var p = Json.Obj(v["params"]);
            var text = Json.Str(p["delta"]);
            if (text.Length > 0)
            {
                Emit(r.Session.ID, "delta", new JsonObject
                {
                    ["item"] = Json.Str(p["itemId"]),
                    ["channel"] = method == "item/agentMessage/delta" ? "text" : "thinking",
                    ["text"] = text,
                });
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
            case "thread/tokenUsage/updated":
                {
                    // Codex says how much context the thread was given and
                    // its window (telemetry.go's track).
                    var p = Json.Obj(v["params"]);
                    var u = Json.Obj(p["tokenUsage"]);
                    r.ContextUsed = Json.Num(Json.Obj(u["last"])["inputTokens"]);
                    var w = Json.Num(u["modelContextWindow"]);
                    if (w > 0) r.ContextWindow = w;
                    Emit(r.Session.ID, "native", v);
                    return;
                }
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
        // A change of channel (a thought then a reply), or any other record,
        // starts a new streaming block. Thought and reply must not share one
        // key: the page keeps the first kind, and both texts would merge.
        var updateKind = method == "session/update"
            ? Json.Str(Json.Obj(Json.Obj(v["params"])["update"])["sessionUpdate"])
            : "";
        if (updateKind != "agent_message_chunk" && updateKind != "agent_thought_chunk")
        {
            r.AgyDeltaChan = "";
        }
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
            var kind = updateKind;
            switch (kind)
            {
                case "agent_message_chunk":
                    var text = Json.Str(Json.Obj(update["content"])["text"]);
                    if (text.Length > 0)
                    {
                        r.Reply += text;
                        Emit(r.Session.ID, "delta", AgyDelta(r, "text", text));
                    }
                    return;
                case "agent_thought_chunk":
                    var thought = Json.Str(Json.Obj(update["content"])["text"]);
                    if (thought.Length > 0)
                    {
                        Emit(r.Session.ID, "delta", AgyDelta(r, "thinking", thought));
                    }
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

    // AgyDelta names a streaming block: the same channel keeps one block, and
    // a change of channel (a thought then a reply) starts the next. Upstream's
    // agyDeltaItem (agy.go) numbers them the same way.
    private static JsonObject AgyDelta(Runtime r, string channel, string text)
    {
        if (r.AgyDeltaChan != channel)
        {
            r.AgyDeltaSeg++;
            r.AgyDeltaChan = channel;
        }
        return new JsonObject { ["item"] = "delta:agy:" + r.AgyDeltaSeg, ["channel"] = channel, ["text"] = text };
    }

    // ---- shared -------------------------------------------------------------

    // MoveToNative follows a session from the token it was made with to the id
    // its CLI gave it: the page keys everything by the native identity, so it
    // is told at once, not at the end of the first turn (manager.go).
    private void MoveToNative(Runtime r, string native)
    {
        var before = r.Session.ID;
        r.Session.NativeID = native;
        // A side chat keeps the id it was opened with: the side panel is
        // holding it, and the CLI naming the session must not move it out
        // from under the page. Its native key is recorded so the catalog's
        // own row for the same conversation is recognised as this side chat.
        var side = SideChats.IsSide(Store, before);
        if (side)
        {
            var nativeKey = Session.NativeKey(r.Session.Agent, native);
            if (Store.Get(SideChats.ParentKey(before)) is { } sideParent)
            {
                Store.Set(SideChats.ParentKey(nativeKey), sideParent);
            }
        }
        else
        {
            r.Session.ID = Session.NativeKey(r.Session.Agent, native);
        }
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
            // The message and turn_started were filed under the token before
            // the engine named the session: they move with it, or the page
            // reading the new id would show no question and no thinking, only
            // the answer.
            Store.MoveEvents(before, r.Session.ID);
            Store.Remove(before);
            // A side chat keeps its link to the parent under the session id,
            // and the id just changed: the link moves with it.
            SideChats.Moved(Store, before, r.Session.ID);
            // A continuous assistant's topic that named the session by its
            // token follows it to the native id.
            AssistantTopics.TopicMoved(Store, before, r.Session.ID);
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
