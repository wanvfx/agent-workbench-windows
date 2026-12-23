using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// Subagents in the parent's conversation (subagents.go): the steps a
// subagent takes show as lines under the row that started it, live and in
// history alike. Claude writes a subagent's records to
// <session>/subagents/agent-<id>.jsonl (with agent-<id>.meta.json naming the
// Agent call, toolUseId) rather than to the session's transcript. Only what
// those lines show is kept: the tool's name, a bounded input and its result.
internal static class ClaudeSubagent
{
    // Tool calls kept per subagent, here and in the page (reducer.ts).
    public const int Tools = 200;
    // Bytes of subagent lines one history page carries at most.
    public const int PageBudget = 1 << 20;
    // A string in a child line's input, and a result's text.
    public const int InputLimit = 1024;
    public const int OutputLimit = 300;

    // ByTool maps the Agent calls of a session to the subagents they started:
    // the toolUseId in each agent-*.meta.json.
    public static Dictionary<string, string> ByTool(string subagentsDir)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(subagentsDir)) return map;
        foreach (var f in Directory.EnumerateFiles(subagentsDir, "agent-*.meta.json"))
        {
            var baseName = Path.GetFileName(f);
            var id = baseName.StartsWith("agent-", StringComparison.Ordinal) ? baseName[6..] : baseName;
            if (id.EndsWith(".meta.json", StringComparison.Ordinal)) id = id[..^".meta.json".Length];
            if (id.Length == 0 || id.Contains('/') || id.Contains('\\')) continue;
            try
            {
                if (Json.Parse(File.ReadAllText(f)) is { } meta)
                {
                    var tool = Json.Str(meta["toolUseId"]);
                    if (tool.Length > 0) map[tool] = id;
                }
            }
            catch (Exception)
            {
                // A meta file being written; the next read sees it.
            }
        }
        return map;
    }

    // Tail reads a subagent's own records: the latest Tools tool calls (and
    // the results that belong to them) as native events under the parent's
    // Agent call.
    public static List<JsonObject> Tail(string subagentsDir, string agentId, string toolUseId, ref int budget)
    {
        var events = new List<JsonObject>();
        var path = Path.Combine(subagentsDir, "agent-" + agentId + ".jsonl");
        if (!File.Exists(path)) return events;
        var lines = new List<(JsonObject rec, int calls, string uuid, string time)>();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(stream);
            for (var line = r.ReadLine(); line != null; line = r.ReadLine())
            {
                if (line.Length == 0) continue;
                if (Json.Parse(line) is not { } rec) continue;
                var type = Json.Str(rec["type"]);
                if (type is not ("assistant" or "user")) continue;
                var calls = 0;
                if (rec["message"]?["content"] is JsonArray content)
                {
                    foreach (var item in content)
                    {
                        if (Json.Str(item?["type"]) == "tool_use") calls++;
                    }
                }
                if (calls == 0 && !(rec["message"]?["content"] is JsonArray c2 && c2.Any(x => Json.Str(x?["type"]) == "tool_result"))) continue;
                lines.Add((rec, calls, Json.Str(rec["uuid"]), Json.Str(rec["timestamp"])));
            }
        }
        catch (Exception)
        {
            return events;
        }
        // The last Tools calls: walk back from the end, keeping whole lines.
        var start = lines.Count;
        var kept = 0;
        while (start > 0 && kept + lines[start - 1].calls <= Tools)
        {
            start--;
            kept += lines[start].calls;
        }
        var shown = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (rec, _, uuid, time) in lines.Skip(start))
        {
            if (rec["message"]?["content"] is not JsonArray content) continue;
            var outContent = new JsonArray();
            foreach (var item in content)
            {
                var type = Json.Str(item?["type"]);
                if (type == "tool_use")
                {
                    var id = Json.Str(item?["id"]);
                    outContent.Add(new JsonObject
                    {
                        ["type"] = "tool_use",
                        ["id"] = id,
                        ["name"] = Json.Str(item?["name"]),
                        ["input"] = Slim(item?["input"], 0),
                    });
                }
                else if (type == "tool_result")
                {
                    var tid = Json.Str(item?["tool_use_id"]);
                    if (!shown.Contains(tid)) continue;
                    outContent.Add(new JsonObject
                    {
                        ["type"] = "tool_result",
                        ["tool_use_id"] = tid,
                        ["is_error"] = Json.Bool(item?["is_error"]),
                        ["content"] = Clip(ResultText(item?["content"]), OutputLimit),
                    });
                }
            }
            if (outContent.Count == 0) continue;
            var data = new JsonObject
            {
                ["type"] = Json.Str(rec["type"]),
                ["uuid"] = "sub:" + uuid,
                ["timestamp"] = time,
                ["history"] = true,
                ["parent_tool_use_id"] = toolUseId,
                ["message"] = new JsonObject { ["role"] = Json.Str(rec["type"]), ["content"] = outContent },
            };
            var size = Encoding.UTF8.GetByteCount(Json.Dump(data));
            if (size > budget)
            {
                // Out of room: what is left counts as earlier.
                continue;
            }
            budget -= size;
            foreach (var item in outContent)
            {
                if (Json.Str(item?["type"]) == "tool_use") shown.Add(Json.Str(item?["id"]));
            }
            events.Add(new JsonObject
            {
                ["seq"] = 0,
                ["session"] = "",
                ["kind"] = "native",
                ["data"] = data,
                ["time"] = time,
            });
        }
        return events;
    }

    // ResultText: a tool result's content as text: a string, or the text
    // blocks of an array.
    private static string ResultText(JsonNode? content)
    {
        if (content is JsonValue v && v.TryGetValue<string>(out var s)) return s;
        if (content is JsonArray arr)
        {
            var sb = new StringBuilder();
            foreach (var item in arr)
            {
                if (Json.Str(item?["type"]) == "text")
                {
                    var t = Json.Str(item?["text"]);
                    if (t.Length > 0) sb.Append(t);
                }
            }
            return sb.ToString();
        }
        return "";
    }

    private static string Clip(string s, int n)
    {
        if (s.Length <= n) return s;
        return s[..n] + "…";
    }

    // Slim bounds a value for a child line: short strings, few items, and no
    // deep nesting (subagents.go's slimValue).
    private static JsonNode? Slim(JsonNode? v, int depth)
    {
        if (v is null) return null;
        if (v is JsonValue val && val.TryGetValue<string>(out var s)) return JsonValue.Create(Clip(s, InputLimit));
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