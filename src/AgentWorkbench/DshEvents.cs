using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentWorkbench;

// dsh writes a session as events ({type, seq, time, data}); the same ones go
// to its record and to its clients. DshTranscript turns them into what the
// page shows, for a running engine (DshConn) and for history (DshNative)
// alike, so both show the same rows under the same keys: ACP session/update
// notifications, which the page draws as it does Antigravity's, and notices.
// Port of upstream dsh_events.go (v0.13.0).

// One thing to show: an event kind and its data.
internal sealed class DshShown
{
    public string Kind = ""; // native, notice
    public JsonObject Data = new();
    public string Time = "";
}

internal sealed class DshTranscript
{
    // The native id.
    public readonly string Session;
    // The tool call each subagent was started by, and the subagents' native
    // ids, by the name dsh gave them.
    public readonly Dictionary<string, string> Starts = new();
    public readonly Dictionary<string, string> Children = new();
    // Unfinished subagent calls whose child is not known yet.
    public readonly Dictionary<string, string> Names = new();
    // The tools of calls that have no row unless they fail, by call id.
    public readonly Dictionary<string, string> Hidden = new();
    // Commands shown by their result, by command id.
    public readonly Dictionary<string, bool> Commands = new();
    // Replies already streamed to the page, by key.
    public readonly Dictionary<string, bool> Streamed = new();

    public DshTranscript(string session) => Session = session;

    public JsonObject Update(JsonObject u) => new()
    {
        ["jsonrpc"] = "2.0",
        ["method"] = "session/update",
        ["params"] = new JsonObject { ["sessionId"] = Session, ["update"] = u.DeepClone() },
    };

    // DshBlockKey names a block of a reply: the same while it streams and in
    // the record. "delta:" is what the page expects of streamed blocks.
    public static string BlockKey(string session, double turn, double step, int index) =>
        $"delta:dsh:{session}:{turn:0}:{step:0}:{index}";

    // DshTime is milliseconds since the epoch as RFC3339Nano UTC.
    public static string TimeOf(JsonNode? ms)
    {
        var t = Json.Num(ms);
        if (t <= 0) return "";
        var dt = DateTimeOffset.FromUnixTimeMilliseconds((long)t).UtcDateTime;
        var frac = dt.Ticks % TimeSpan.TicksPerSecond;
        return dt.ToString("yyyy-MM-dd'T'HH:mm:ss") + (frac > 0 ? "." + (frac / 10).ToString("D7").TrimEnd('0') : "") + "Z";
    }

    // DshHiddenCommands change settings the page shows as such.
    private static readonly HashSet<string> HiddenCommands = new() { "permission", "plan" };

    // Show is what an event adds to the transcript: nothing for most kinds.
    public List<DshShown> Show(JsonNode e)
    {
        var ev = Json.Obj(e);
        var d = Json.Obj(ev["data"]);
        var at = TimeOf(ev["time"]);
        var seq = ((long)Json.Num(ev["seq"])).ToString();
        var res = new List<DshShown>();
        void Add(JsonObject u) => res.Add(new DshShown { Kind = "native", Data = Update(u), Time = at });
        void Notice(string text, string tone)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return;
            var n = new JsonObject { ["id"] = "dsh:" + Session + ":" + seq, ["text"] = text };
            if (tone.Length > 0) n["tone"] = tone;
            res.Add(new DshShown { Kind = "notice", Data = n, Time = at });
        }
        switch (Json.Str(ev["type"]))
        {
            case "user/message":
                {
                    var source = Json.Obj(d["source"]);
                    if (Json.Str(source["kind"]) != "user")
                    {
                        // Context dsh adds for the model, except what it says of
                        // itself in one line, such as a subagent that finished.
                        if (Json.Str(source["form"]) == "notice")
                        {
                            Notice(Json.Str(source["summary"]), "");
                        }
                        return res;
                    }
                    var texts = new List<string>();
                    var images = new JsonArray();
                    foreach (var raw in Json.List(d["content"]))
                    {
                        var c = Json.Obj(raw);
                        switch (Json.Str(c["type"]))
                        {
                            case "text":
                                texts.Add(Json.Str(c["text"]));
                                break;
                            case "image":
                                var a = Json.Obj(c["attachment"]);
                                images.Add(new JsonObject
                                {
                                    ["type"] = "image",
                                    ["mimeType"] = a["mediaType"]?.DeepClone(),
                                    ["attachment"] = a["attachmentId"]?.DeepClone(),
                                });
                                break;
                        }
                    }
                    var u = new JsonObject
                    {
                        ["sessionUpdate"] = "user_message_chunk",
                        ["itemId"] = "dsh:" + Session + ":" + seq,
                        ["content"] = new JsonObject { ["type"] = "text", ["text"] = string.Join("\n", texts) },
                    };
                    if (images.Count > 0) u["images"] = images;
                    Add(u);
                    break;
                }
            case "assistant/message":
                {
                    var content = Json.List(Json.Obj(d["message"])["content"]);
                    for (var i = 0; i < content.Count; i++)
                    {
                        var c = Json.Obj(content[i]);
                        var kind = Json.Str(c["type"]) switch
                        {
                            "text" => "agent_message_chunk",
                            "reasoning" => "agent_thought_chunk",
                            _ => "",
                        };
                        var key = BlockKey(Session, Json.Num(d["turn"]), Json.Num(d["step"]), i);
                        if (kind.Length == 0 || Json.Str(c["text"]).Trim().Length == 0) continue;
                        if (Streamed.Remove(key))
                        {
                            // The whole block, for a page that opened while it was
                            // being written; not one more piece of it.
                            kind = kind[..^"_chunk".Length];
                        }
                        Add(new JsonObject
                        {
                            ["sessionUpdate"] = kind,
                            ["itemId"] = key,
                            ["content"] = new JsonObject { ["type"] = "text", ["text"] = Json.Str(c["text"]) },
                        });
                    }
                    break;
                }
            case "tool/call":
                {
                    var id = Json.Str(d["callId"]);
                    var name = Json.Str(d["name"]);
                    var args = DshEvents.Arguments(d["arguments"]);
                    if (name == "exit_plan_mode" && Json.Str(args["plan"]).Trim().Length > 0)
                    {
                        Hidden[id] = name;
                        Add(new JsonObject
                        {
                            ["sessionUpdate"] = "plan_proposal",
                            ["itemId"] = "dsh:plan:" + id,
                            ["text"] = Json.Str(args["plan"]),
                        });
                        return res;
                    }
                    if (name == "todo_write")
                    {
                        // The list itself is shown (todo/write), its call only if it fails.
                        Hidden[id] = name;
                        return res;
                    }
                    Add(new JsonObject
                    {
                        ["sessionUpdate"] = "tool_call",
                        ["toolCallId"] = id,
                        ["name"] = DshEvents.ToolName(name),
                        ["title"] = name,
                        ["args"] = args.DeepClone(),
                        ["status"] = "in_progress",
                    });
                    break;
                }
            case "todo/write":
                {
                    var entries = new JsonArray();
                    foreach (var raw in Json.List(d["todos"]))
                    {
                        var t = Json.Obj(raw);
                        entries.Add(new JsonObject
                        {
                            ["content"] = t["content"]?.DeepClone(),
                            ["status"] = t["status"]?.DeepClone(),
                        });
                    }
                    Add(new JsonObject
                    {
                        ["sessionUpdate"] = "plan",
                        ["itemId"] = "dsh:" + Session + ":" + seq,
                        ["entries"] = entries,
                    });
                    break;
                }
            case "subagent/catalog":
                {
                    var name = Json.Str(d["name"]);
                    var child = Json.Str(d["childId"]);
                    if (name.Length > 0 && child.Length > 0)
                    {
                        Children[name] = child;
                        if (Names.TryGetValue(name, out var call) && call.Length > 0)
                        {
                            res.AddRange(ChildStarted(call, child, at));
                        }
                    }
                    break;
                }
            case "tool/result":
                res.AddRange(Result(d, at));
                break;
            case "command/run":
                {
                    var name = Json.Str(d["name"]);
                    var id = Json.Str(d["commandId"]);
                    if (HiddenCommands.Contains(name)) return new List<DshShown>();
                    Commands[id] = true;
                    if (name == "goal" && DshEvents.GoalControl(Json.Str(d["args"]).Trim()))
                    {
                        // Not a message; what it did shows.
                        return new List<DshShown>();
                    }
                    Add(new JsonObject
                    {
                        ["sessionUpdate"] = "user_message_chunk",
                        ["itemId"] = "dsh:" + Session + ":" + seq,
                        ["content"] = new JsonObject
                        {
                            ["type"] = "text",
                            ["text"] = ("/" + name + " " + Json.Str(d["args"]).Trim()).Trim(),
                        },
                    });
                    break;
                }
            case "command/done":
                {
                    var id = Json.Str(d["commandId"]);
                    var tone = Json.Str(d["kind"]) != "success" ? "warn" : "";
                    if (Commands.ContainsKey(id) || tone.Length > 0) Notice(Json.Str(d["text"]), tone);
                    Commands.Remove(id);
                    break;
                }
            case "compaction/end":
                // One the user asked for reports its own result (command/done).
                if (Json.Str(d["sourceCommandId"]).Length == 0) Notice("Context compacted.", "");
                break;
            case "turn/end":
                {
                    var reason = Json.Obj(d["reason"]);
                    switch (Json.Str(reason["kind"]))
                    {
                        case "error":
                            Notice(DshEvents.Failure(reason["error"]), "warn");
                            break;
                        case "max-tokens":
                            Notice("The reply reached the model's output limit.", "warn");
                            break;
                        case "blocked":
                            Notice("dsh stopped the turn before it finished.", "warn");
                            break;
                        case "aborted":
                            // The words the page knows a stopped turn by.
                            if (Json.Str(Json.Obj(reason["reason"])["kind"]) == "user") Notice("Interrupted by user", "");
                            break;
                    }
                    break;
                }
        }
        return res;
    }

    // Result is a tool call's outcome.
    public List<DshShown> Result(JsonObject d, string at)
    {
        var msg = Json.Obj(d["message"]);
        var meta = Json.Obj(d["meta"]);
        var id = Json.Str(msg["toolCallId"]);
        var failed = Json.Bool(msg["isError"]);
        var hidden = Hidden.TryGetValue(id, out var h) ? h : "";
        if (hidden.Length > 0)
        {
            Hidden.Remove(id);
            if (!failed || Json.Str(Json.Obj(d["error"])["code"]).Length == 0) return new List<DshShown>();
        }
        var u = new JsonObject
        {
            ["sessionUpdate"] = "tool_call_update",
            ["toolCallId"] = id,
            ["status"] = "completed",
        };
        if (hidden.Length > 0)
        {
            u["name"] = DshEvents.ToolName(hidden);
            u["title"] = hidden;
        }
        if (failed)
        {
            u["status"] = "failed";
            if (Json.Str(Json.Obj(d["error"])["code"]).EndsWith("_REJECTED", StringComparison.Ordinal)) u["status"] = "declined";
        }
        var content = new JsonArray();
        foreach (var raw in Json.List(msg["content"]))
        {
            var c = Json.Obj(raw);
            switch (Json.Str(c["type"]))
            {
                case "text":
                    {
                        var text = DshEvents.Output(Json.Str(c["text"]));
                        var (code, rest, ok) = DshEvents.ExitCode(text);
                        if (ok)
                        {
                            u["exitCode"] = code;
                            text = rest;
                            if (code != 0) u["status"] = "failed";
                        }
                        if (text.Length > 0)
                        {
                            content.Add(new JsonObject
                            {
                                ["type"] = "content",
                                ["content"] = new JsonObject { ["type"] = "text", ["text"] = text },
                            });
                        }
                        break;
                    }
                case "image":
                    {
                        var a = Json.Obj(c["attachment"]);
                        content.Add(new JsonObject
                        {
                            ["type"] = "content",
                            ["content"] = new JsonObject
                            {
                                ["type"] = "image",
                                ["mimeType"] = a["mediaType"]?.DeepClone(),
                                ["attachment"] = a["attachmentId"]?.DeepClone(),
                            },
                        });
                        break;
                    }
            }
        }
        foreach (var raw in Json.List(meta["diffs"]))
        {
            var f = Json.Obj(raw);
            content.Add(new JsonObject
            {
                ["type"] = "diff",
                ["path"] = f["path"]?.DeepClone(),
                ["oldText"] = f["oldText"]?.DeepClone(),
                ["newText"] = f["newText"]?.DeepClone(),
            });
        }
        if (content.Count > 0) u["content"] = content;
        var outList = new List<DshShown> { new() { Kind = "native", Data = Update(u), Time = at } };
        var name = Json.Str(meta["name"]);
        if (Json.Str(meta["kind"]) == "activation" && name.Length > 0)
        {
            if (Children.TryGetValue(name, out var child) && child.Length > 0)
            {
                outList.AddRange(ChildStarted(id, child, at));
            }
            else
            {
                Names[name] = id;
            }
        }
        return outList;
    }

    // ChildStarted ties a subagent to the call that started it, whose row then
    // links to the subagent's session.
    public List<DshShown> ChildStarted(string call, string child, string at)
    {
        if (Starts.TryGetValue(child, out var prev) && prev.Length > 0) return new List<DshShown>();
        Starts[child] = call;
        return new List<DshShown>
        {
            new()
            {
                Kind = "native",
                Data = Update(new JsonObject
                {
                    ["sessionUpdate"] = "tool_call_update",
                    ["toolCallId"] = call,
                    ["status"] = "completed",
                    ["childSession"] = child,
                }),
                Time = at,
            },
        };
    }
}

// The helpers of dsh_events.go.
internal static class DshEvents
{
    // DshToolName is the name the page draws a tool under: its own for the
    // tools the other agents have too.
    public static string ToolName(string name) => name switch
    {
        "bash" or "pwsh" => "Shell",
        "read" => "Read",
        "write" => "Write",
        "edit" or "apply_patch" => "Edit",
        "grep" => "Grep",
        "glob" => "Glob",
        "web_search" => "WebSearch",
        "web_fetch" => "WebFetch",
        "subagent" or "subagent_fork" => "Task",
        "ask_user_question" => "AskUserQuestion",
        _ => name,
    };

    // DshArguments are a tool call's arguments, which dsh keeps as the model
    // wrote them: JSON text, not always valid.
    public static JsonObject Arguments(JsonNode? v)
    {
        if (v is JsonObject m) return m;
        var s = Json.Str(v);
        if (s.Length > 0)
        {
            try
            {
                if (JsonNode.Parse(s) is JsonObject o) return o;
            }
            catch (System.Text.Json.JsonException)
            {
                // Not JSON: kept as text.
            }
            return new JsonObject { ["arguments"] = s };
        }
        return new JsonObject();
    }

    // dsh wraps what file tools say for the model:
    // <path>…</path> <type>file</type> <content> … </content>.
    private static readonly Regex Wrapped = new(
        @"^<path>[^\n]*</path>\n<type>[^\n]*</type>\n<content>\n(.*?)\n?</content>\s*$",
        RegexOptions.Singleline | RegexOptions.Compiled);

    public static string Output(string text)
    {
        var m = Wrapped.Match(text);
        return m.Success ? m.Groups[1].Value : text;
    }

    private static readonly Regex Exit = new(@"\n?\[exit code: (-?\d+)\]\s*$", RegexOptions.Compiled);

    // ExitCode takes the marker dsh ends a failed command's output with.
    public static (int Code, string Remainder, bool Ok) ExitCode(string text)
    {
        var m = Exit.Match(text);
        if (!m.Success) return (0, text, false);
        return int.TryParse(m.Groups[1].Value, out var code) ? (code, text[..m.Index], true) : (0, text[..m.Index], false);
    }

    // DshFailure is a dsh error as one line.
    public static string Failure(JsonNode? v)
    {
        var e = Json.Obj(v);
        var msg = Json.Str(e["message"]);
        var code = Json.Str(e["code"]);
        if (msg.Length == 0 && code.Length == 0) return "dsh reported an error.";
        if (msg.Length == 0) return code;
        return msg;
    }

    // DshGoalControl: a goal command that is a control, not a message.
    public static bool GoalControl(string args)
    {
        var words = args.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || words[0] == "edit") return true;
        if (words.Length == 1) return words[0] is "clear" or "pause" or "resume";
        return false;
    }

    // DshStateKeys are the projections the workbench shows.
    private static readonly string[] StateKeys =
        ["modelSelection", "permissions", "plan", "goal", "title", "contextPressure", "tokenUsage"];

    public static List<JsonObject> State(JsonObject values)
    {
        var kept = new JsonObject();
        foreach (var k in StateKeys)
        {
            if (values.TryGetPropertyValue(k, out var v)) kept[k] = v?.DeepClone();
        }
        if (kept.Count == 0) return new List<JsonObject>();
        return [new JsonObject { ["method"] = "dsh/state", ["params"] = new JsonObject { ["values"] = kept } }];
    }

    // DshLive is transcript rows as messages for the manager, which has shown
    // the user's own already.
    public static List<JsonObject> Live(List<DshShown> rows)
    {
        var outList = new List<JsonObject>();
        foreach (var s in rows)
        {
            if (Json.Str(Json.Obj(Json.Obj(Json.Obj(s.Data["params"])["update"])["sessionUpdate"])) == "user_message_chunk") continue;
            if (s.Kind == "notice")
            {
                outList.Add(new JsonObject { ["method"] = "dsh/notice", ["params"] = s.Data.DeepClone() });
            }
            else
            {
                outList.Add((JsonObject)s.Data.DeepClone());
            }
        }
        return outList;
    }

    // Slim bounds a value for a child line: short strings, few items, and no
    // deep nesting (subagents.go's slimValue).
    public static JsonNode? Slim(JsonNode? v, int depth)
    {
        if (v is null) return null;
        if (v is JsonValue val && val.TryGetValue<string>(out var s))
        {
            return JsonValue.Create(s.Length > 200 ? s[..200] + "…" : s);
        }
        if (v is JsonArray arr)
        {
            if (depth > 3) return null;
            var outArr = new JsonArray();
            var n = Math.Min(arr.Count, 20);
            for (var i = 0; i < n; i++) outArr.Add(Slim(arr[i], depth + 1));
            return outArr;
        }
        if (v is JsonObject obj)
        {
            if (depth > 3) return null;
            var outObj = new JsonObject();
            var count = 0;
            foreach (var kv in obj)
            {
                if (count >= 30) break;
                outObj[kv.Key] = Slim(kv.Value, depth + 1);
                count++;
            }
            return outObj;
        }
        return v.DeepClone();
    }
}
