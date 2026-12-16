using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using ZstdSharp;

namespace AgentWorkbench;

// DshNative reads DeepSeek Harness's own session records: one zstd-framed
// JSONL file per session under ~/.dsh/sessions/<project>/<session-id>/
// session.v4.jsonl.zstd. Each appended record is its own zstd frame, so the
// stream decompressor reads the whole concatenation. The records are
// projected to Claude-shaped native events so the page's Claude transcript
// reader can show them (dsh is read by applyClaude).
internal sealed class DshNative(string home) : INativeReader, IDeletable
{
    private readonly string sessions = Path.Combine(home, "sessions");

    // DSH keeps one folder per session: <project>/<session-id>/, holding the
    // compressed JSONL. Deleting the session means deleting that folder.
    public bool Delete(string nativeId)
    {
        if (nativeId.Length == 0 || nativeId.IndexOfAny(['/', '\\', ':', '.', ' ']) >= 0)
        {
            // Only a plain session id is a folder this client made.
            return false;
        }
        if (!Directory.Exists(sessions))
        {
            return false;
        }
        var removed = false;
        try
        {
            foreach (var project in Directory.EnumerateDirectories(sessions))
            {
                var dir = Path.Combine(project, nativeId);
                if (!Directory.Exists(dir))
                {
                    continue;
                }
                Directory.Delete(dir, recursive: true);
                removed = true;
            }
        }
        catch (Exception)
        {
            // A folder locked by a running DSH: the row is still forgotten.
            return false;
        }
        return removed;
    }

    // The session list is already known from this client's saved rows; the
    // native files are large (hundreds of MB), so they are not enumerated
    // here.
    public IEnumerable<Session> Sessions() => [];

    private static string? FindFile(string sessions, string nativeId)
    {
        if (!Directory.Exists(sessions))
        {
            return null;
        }
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(sessions))
            {
                var candidate = Path.Combine(dir, nativeId, "session.v4.jsonl.zstd");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }
        catch (Exception)
        {
            // An unreadable sessions folder reads as no session.
        }
        return null;
    }

    private static string Decompress(string path)
    {
        var bytes = File.ReadAllBytes(path);
        using var input = new MemoryStream(bytes);
        using var z = new DecompressionStream(input);
        using var output = new MemoryStream();
        z.CopyTo(output);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    private static string Iso(long ms) =>
        DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ");

    public HistoryPage History(string nativeId, string agent, int limit, string before)
    {
        var page = new HistoryPage();
        var file = FindFile(sessions, nativeId);
        if (file == null)
        {
            return page;
        }
        string text;
        try
        {
            text = Decompress(file);
        }
        catch (Exception)
        {
            return page;
        }
        var events = new List<JsonObject>();
        var sessionKey = Session.NativeKey(agent, nativeId);
        foreach (var line in text.Split('\n'))
        {
            if (line.Length == 0 || Json.Parse(line) is not JsonObject rec)
            {
                continue;
            }
            var type = Json.Str(rec["type"]);
            var data = rec["data"] as JsonObject;
            var seq = rec["seq"]?.GetValue<long>() ?? 0;
            var time = Iso(rec["time"]?.GetValue<long>() ?? 0);
            JsonObject? native = null;
            switch (type)
            {
                case "user/message":
                    {
                        var kind = Json.Str(Json.Obj(data?["source"])["kind"]);
                        if (kind != "user")
                        {
                            break; // system reminders and the like
                        }
                        var id = Json.Str(data?["id"]);
                        native = new JsonObject
                        {
                            ["type"] = "user",
                            ["uuid"] = id.Length > 0 ? id : "dsh-user:" + seq,
                            ["message"] = new JsonObject
                            {
                                ["role"] = "user",
                                ["content"] = data?["content"]?.DeepClone() ?? new JsonArray(),
                            },
                        };
                        break;
                    }
                case "assistant/message":
                    {
                        var msg = data?["message"] as JsonObject;
                        native = new JsonObject
                        {
                            ["type"] = "assistant",
                            ["uuid"] = "dsh-a:" + seq,
                            ["message"] = new JsonObject
                            {
                                ["id"] = "dsh-a:" + seq,
                                ["role"] = "assistant",
                                ["content"] = msg?["content"]?.DeepClone() ?? new JsonArray(),
                            },
                        };
                        break;
                    }
            }
            if (native != null)
            {
                events.Add(new JsonObject
                {
                    ["seq"] = 0,
                    ["session"] = sessionKey,
                    ["kind"] = "native",
                    ["data"] = native,
                    ["time"] = time,
                });
            }
        }
        // Newest `limit` records; the cursor is the uuid of the first record
        // of the page just sent (same convention as ClaudeNative).
        var end = events.Count;
        if (before.Length > 0)
        {
            var at = events.FindIndex(e => Json.Str(Json.Obj(e["data"])["uuid"]) == before);
            if (at > 0)
            {
                end = at;
            }
        }
        var start = Math.Max(0, end - limit);
        for (var i = start; i < end; i++)
        {
            page.Events.Add(events[i]);
        }
        page.HasMore = start > 0;
        page.Next = start > 0 ? Json.Str(Json.Obj(events[start]["data"])["uuid"]) : "";
        return page;
    }
}
