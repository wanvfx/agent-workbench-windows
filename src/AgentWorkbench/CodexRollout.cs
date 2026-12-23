using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// Codex's own records (native.go's codexTurnEvents / subagents.go's
// codexChildItem): a rollout file's completed items become the item/completed
// events the page renders, each turn ends with turn/completed, and a
// subAgentActivity item that started a subagent thread is followed by that
// thread's latest tool items (workbenchChild records) and a workbench/subagent
// head saying how many earlier ones were left out.
internal static class CodexRollout
{
    public const int Tools = 200;
    public const int PageBudget = 1 << 20;
    public const int OutputLimit = 300;
    public const int InputLimit = 1024;

    // Hidden item types: not shown as a child line (subagents.go's codexChildShown).
    private static readonly HashSet<string> Hidden =
    [
        "", "agentMessage", "reasoning", "userMessage", "plan", "hookPrompt",
        "enteredReviewMode", "exitedReviewMode", "contextCompaction", "subAgentActivity",
    ];

    // Events converts a rollout's lines into native events (method + params).
    public static List<JsonObject> Events(IEnumerable<string> lines, string sessionId, Func<string, string> childRollout)
    {
        var events = new List<JsonObject>();
        string turnId = "";
        foreach (var line in lines)
        {
            if (Json.Parse(line) is not { } rec) continue;
            if (Json.Str(rec["type"]) != "event_msg" || rec["payload"] is not JsonObject payload) continue;
            switch (Json.Str(payload["type"]))
            {
                case "task_started":
                    turnId = Json.Str(payload["turn_id"]);
                    break;
                case "item_completed":
                    {
                        if (payload["item"] is not JsonObject raw) break;
                        var item = Normalize(raw);
                        var tid = Json.Str(payload["turn_id"]);
                        if (tid.Length == 0) tid = turnId;
                        events.Add(Event(sessionId, new JsonObject
                        {
                            ["method"] = "item/completed",
                            ["history"] = true,
                            ["params"] = new JsonObject { ["turnId"] = tid, ["item"] = item },
                        }, Json.Str(rec["timestamp"])));
                        // A subagent started here: its own thread's tool items follow.
                        if (Json.Str(item["type"]) == "subAgentActivity")
                        {
                            var child = Json.Str(item["agentThreadId"]);
                            if (child.Length > 0) AppendChild(events, sessionId, child, childRollout);
                        }
                        break;
                    }
                case "task_complete":
                    {
                        var tid = Json.Str(payload["turn_id"]);
                        if (tid.Length == 0) tid = turnId;
                        var turn = new JsonObject { ["id"] = tid, ["status"] = "completed" };
                        if (payload["duration_ms"] is JsonValue dv && dv.TryGetValue<long>(out var ms)) turn["durationMs"] = ms;
                        events.Add(Event(sessionId, new JsonObject
                        {
                            ["method"] = "turn/completed",
                            ["history"] = true,
                            ["params"] = new JsonObject { ["turn"] = turn },
                        }, Json.Str(rec["timestamp"])));
                        break;
                    }
            }
        }
        return events;
    }

    // Normalize turns a rollout item (PascalCase types, content blocks) into
    // the app-server item the page reads (camelCase, agentMessage.text).
    public static JsonObject Normalize(JsonObject raw)
    {
        var type = Json.Str(raw["type"]);
        var camel = type.Length > 0 ? char.ToLowerInvariant(type[0]) + type[1..] : "";
        var item = raw.DeepClone().AsObject();
        item["type"] = camel;
        if (camel == "agentMessage" || camel == "plan")
        {
            var text = new System.Text.StringBuilder();
            if (raw["content"] is JsonArray content)
            {
                foreach (var c in content)
                {
                    var t = Json.Str(c?["text"]);
                    if (t.Length > 0) text.Append(t);
                }
            }
            if (text.Length > 0) item["text"] = text.ToString();
            if (camel == "agentMessage") item.Remove("content");
        }
        return item;
    }

    // AppendChild adds a subagent thread's latest tool items and the head
    // that counts the earlier ones left out.
    private static void AppendChild(List<JsonObject> events, string sessionId, string child, Func<string, string> childRollout)
    {
        var path = childRollout(child);
        var records = new List<(string turnId, JsonObject item)>();
        if (path.Length > 0)
        {
            var turnId = "";
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var r = new StreamReader(stream);
                for (var line = r.ReadLine(); line != null; line = r.ReadLine())
                {
                    if (Json.Parse(line) is not { } rec) continue;
                    if (Json.Str(rec["type"]) != "event_msg" || rec["payload"] is not JsonObject payload) continue;
                    if (Json.Str(payload["type"]) == "task_started") { turnId = Json.Str(payload["turn_id"]); continue; }
                    if (Json.Str(payload["type"]) != "item_completed" || payload["item"] is not JsonObject raw) continue;
                    var item = Normalize(raw);
                    if (Hidden.Contains(Json.Str(item["type"]))) continue;
                    var tid = Json.Str(payload["turn_id"]);
                    records.Add((tid.Length > 0 ? tid : turnId, Slim(item)));
                }
            }
            catch (Exception)
            {
                // A rollout being written: what was read so far is enough.
            }
        }
        var earlier = Math.Max(0, records.Count - Tools);
        if (earlier > 0) records = records.Skip(earlier).ToList();
        events.Add(Event(sessionId, new JsonObject
        {
            ["method"] = "workbench/subagent",
            ["history"] = true,
            ["params"] = new JsonObject { ["threadId"] = child, ["earlier"] = earlier, ["more"] = false },
        }, ""));
        var budget = PageBudget;
        foreach (var (turnId, item) in records)
        {
            var data = new JsonObject
            {
                ["method"] = "item/completed",
                ["workbenchChild"] = child,
                ["history"] = true,
                ["params"] = new JsonObject { ["threadId"] = child, ["turnId"] = turnId, ["item"] = item.DeepClone() },
            };
            var size = System.Text.Encoding.UTF8.GetByteCount(Json.Dump(data));
            if (size > budget) continue;
            budget -= size;
            events.Add(Event(sessionId, data, ""));
        }
    }

    // Slim bounds a child item: strings clipped, results shortened, diffs left
    // out of file changes (subagents.go's codexChildItem).
    private static JsonObject Slim(JsonObject item)
    {
        var o = new JsonObject();
        foreach (var kv in item)
        {
            switch (kv.Key)
            {
                case "aggregatedOutput":
                case "output":
                case "result":
                case "error":
                    o[kv.Key] = kv.Value is JsonValue v && v.TryGetValue<string>(out var s) ? Clip(s, OutputLimit) : kv.Value == null ? null : Clip(Json.Dump(kv.Value), OutputLimit);
                    break;
                case "changes":
                    {
                        var arr = new JsonArray();
                        if (kv.Value is JsonArray changes)
                        {
                            foreach (var c in changes.Take(20))
                            {
                                arr.Add(new JsonObject { ["path"] = c?["path"]?.DeepClone(), ["kind"] = c?["kind"]?.DeepClone() });
                            }
                        }
                        o[kv.Key] = arr;
                        break;
                    }
                default:
                    o[kv.Key] = SlimValue(kv.Value, 0);
                    break;
            }
        }
        return o;
    }

    private static JsonNode? SlimValue(JsonNode? v, int depth)
    {
        if (v is null) return null;
        if (v is JsonValue val && val.TryGetValue<string>(out var s)) return JsonValue.Create(Clip(s, InputLimit));
        if (v is JsonArray arr)
        {
            if (depth > 3) return null;
            var outArr = new JsonArray();
            foreach (var e in arr.Take(20)) outArr.Add(SlimValue(e, depth + 1));
            return outArr;
        }
        if (v is JsonObject obj)
        {
            if (depth > 3) return null;
            var outObj = new JsonObject();
            foreach (var kv in obj.Take(30)) outObj[kv.Key] = SlimValue(kv.Value, depth + 1);
            return outObj;
        }
        return v.DeepClone();
    }

    private static string Clip(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    private static JsonObject Event(string sessionId, JsonObject data, string time) => new()
    {
        ["seq"] = 0,
        ["session"] = sessionId,
        ["kind"] = "native",
        ["data"] = data,
        ["time"] = time,
    };
}