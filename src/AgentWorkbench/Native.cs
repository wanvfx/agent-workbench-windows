using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// Native records are the truth: the index of
// sessions is a projection of the CLIs' own files, read again when they change
// and never written.
internal interface INativeReader
{
    // Sessions lists what this agent has, newest first.
    IEnumerable<Session> Sessions();

    // History reads a page of a session's records, newest first; before is a
    // cursor from an earlier page (empty for the newest).
    HistoryPage History(string nativeId, string agent, int limit, string before);
}

// IDeletable is a reader whose agent's records this client can remove: the
// file or folder the session lives in, deleted in place (a CLI that owns its
// own archive uses its command instead, see Manager.Delete).
internal interface IDeletable
{
    // Delete removes one session's own record; false when this reader cannot
    // (the session is not its own file, or it was never found).
    bool Delete(string nativeId);
}

internal sealed class HistoryPage
{
    public List<JsonObject> Events { get; } = [];
    public bool HasMore { get; set; }
    public string Next { get; set; } = "";
}

// ClaudeNative reads $CLAUDE_CONFIG_DIR/projects/<project>/<session>.jsonl.
// Each line is one record; the list shows the folder the session started in
// and what the user first typed, from the first records only (native.go's
// Claude rows).
internal sealed class ClaudeNative(string home) : INativeReader, IDeletable
{
    // A record with no folder of its own is grouped here: the page needs a
    // string to group by, and "" would take its sidebar down (the other
    // readers use the same label, so a missing folder is one group, not two).
    internal const string Unnamed = "(no folder recorded)";

    private readonly string projects = Path.Combine(home, "projects");

    // Claude keeps each session as one <uuid>.jsonl under a project folder:
    // deleting the session deletes that file.
    public bool Delete(string nativeId)
    {
        if (nativeId.Length == 0 || nativeId.IndexOfAny(['/', '\\', ':']) >= 0)
        {
            return false;
        }
        if (!Directory.Exists(projects))
        {
            return false;
        }
        var removed = false;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(projects))
            {
                var file = Path.Combine(dir, nativeId + ".jsonl");
                if (!File.Exists(file))
                {
                    continue;
                }
                File.Delete(file);
                removed = true;
            }
        }
        catch (Exception)
        {
            return false;
        }
        return removed;
    }

    public IEnumerable<Session> Sessions()
    {
        var list = new List<Session>();
        if (!Directory.Exists(projects))
        {
            return list;
        }
        // One transcript is one session, and there are many of them: the
        // largest profile seen here holds 804 of them, 1.57 GB in all, and
        // opening each to read its first records took 5.9 seconds serially on
        // a disk not yet read. They are independent files, so they are read at
        // once — but no more than a few at a time, because this is a disk wait
        // rather than a CPU one, and a thread per file only makes them contend.
        var files = new List<string>();
        foreach (var dir in Directory.EnumerateDirectories(projects))
        {
            files.AddRange(Directory.EnumerateFiles(dir, "*.jsonl"));
        }
        var found = new Session?[files.Count];
        Parallel.For(
            0,
            files.Count,
            new ParallelOptions { MaxDegreeOfParallelism = 8 },
            i => found[i] = Summarize(files[i]));
        foreach (var s in found)
        {
            if (s != null)
            {
                list.Add(s);
            }
        }
        list.Sort((a, b) => string.CompareOrdinal(b.Updated, a.Updated));
        return list;
    }

    private Session? Summarize(string file)
    {
        var id = Path.GetFileNameWithoutExtension(file);
        string cwd = "", title = "", updated = "";
        try
        {
            updated = new FileInfo(file).LastWriteTimeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ");
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(stream);
            // cwd and the user's first line are usually in the first records,
            // but not always: a resumed transcript can start with hook or
            // queue records that carry neither. Read until both are found, and
            // stop at a bound so a long transcript is not read whole for the
            // list — 400 lines is cheap and covers the cases seen.
            for (var i = 0; i < 400; i++)
            {
                var line = r.ReadLine();
                if (line == null)
                {
                    break;
                }
                if (cwd.Length > 0 && title.Length > 0)
                {
                    break;
                }
                if (Json.Parse(line) is not { } v)
                {
                    continue;
                }
                if (cwd.Length == 0)
                {
                    cwd = Json.Str(v["cwd"]);
                }
                if (title.Length == 0 && Json.Str(v["type"]) == "user")
                {
                    title = FirstLine(Json.Str(Json.Obj(v["message"])["content"]));
                }
            }
        }
        catch (IOException)
        {
            return null;
        }
        // A transcript that never named a folder still has to be listed under
        // something: the page groups by this, and an empty one breaks the
        // sidebar (sidebar/tree.ts namespaceOf).
        var folder = cwd.Length > 0 ? Session.Clean(cwd) : Unnamed;
        return new Session
        {
            ID = Session.NativeKey("claude", id),
            Agent = "claude",
            NativeID = id,
            Cwd = folder,
            Workspace = folder,
            Title = title.Length > 0 ? title : "Claude Code session",
            Status = "sleeping",
            Updated = updated,
        };
    }

    private static string FirstLine(string content)
    {
        var t = content.Trim();
        var nl = t.IndexOf('\n');
        if (nl >= 0)
        {
            t = t[..nl];
        }
        return t.Length > 60 ? t[..60] + char.ConvertFromUtf32(0x2026) : t;
    }

    public HistoryPage History(string nativeId, string agent, int limit, string before)
    {
        var page = new HistoryPage();
        var found = "";
        foreach (var dir in Directory.EnumerateDirectories(projects))
        {
            var candidate = Path.Combine(dir, nativeId + ".jsonl");
            if (File.Exists(candidate))
            {
                found = candidate;
                break;
            }
        }
        if (found.Length == 0)
        {
            return page;
        }
        // Newest first: the file is read, its last `limit` lines kept. A
        // transcript is a few megabytes; the cursor names the first record of
        // the page just sent.
        var lines = new List<string>();
        using (var stream = new FileStream(found, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var r = new StreamReader(stream))
        {
            for (var line = r.ReadLine(); line != null; line = r.ReadLine())
            {
                if (line.Length > 0)
                {
                    lines.Add(line);
                }
            }
        }
        var end = lines.Count;
        if (before.Length > 0)
        {
            var at = lines.FindIndex(l => l.Contains($"\"uuid\":\"{before}\"", StringComparison.Ordinal));
            if (at > 0)
            {
                end = at;
            }
        }
        var start = Math.Max(0, end - limit);
        // A subagent's steps show under the Agent call that started it: the
        // parent's lines carry the call (tool_use id), agent-*.meta.json
        // names the subagent, and its own records are read here
        // (subagents.go's claudeSubagentTail).
        var subagentsDir = Path.Combine(Path.GetDirectoryName(found)!, nativeId, "subagents");
        Dictionary<string, string>? subByTool = null;
        var budget = ClaudeSubagent.PageBudget;
        for (var i = start; i < end; i++)
        {
            if (Json.Parse(lines[i]) is { } v)
            {
                page.Events.Add(new JsonObject { ["seq"] = 0, ["session"] = Session.NativeKey(agent, nativeId), ["kind"] = "native", ["data"] = v, ["time"] = Json.Str(v["timestamp"]) });
                if (v["message"]?["content"] is JsonArray content)
                {
                    foreach (var item in content)
                    {
                        if (Json.Str(item?["type"]) != "tool_use") continue;
                        var toolId = Json.Str(item?["id"]);
                        if (toolId.Length == 0) continue;
                        subByTool ??= ClaudeSubagent.ByTool(subagentsDir);
                        if (!subByTool.TryGetValue(toolId, out var subAgentId)) continue;
                        foreach (var sub in ClaudeSubagent.Tail(subagentsDir, subAgentId, toolId, ref budget))
                        {
                            sub["session"] = Session.NativeKey(agent, nativeId);
                            page.Events.Add(sub);
                        }
                    }
                }
            }
        }
        page.HasMore = start > 0;
        page.Next = start > 0 ? Json.Str(Json.Parse(lines[start])?["uuid"]) : "";
        return page;
    }
}

// CodexNative reads $CODEX_HOME/state_5.sqlite, Codex's own index, read-only:
// thread id, folder, name or title, when it changed.
internal sealed class CodexNative(string home) : INativeReader
{
    private readonly string dbPath = Path.Combine(
        Environment.GetEnvironmentVariable("CODEX_SQLITE_HOME") is { Length: > 0 } h ? h : home,
        "state_5.sqlite");

    public IEnumerable<Session> Sessions()
    {
        var list = new List<Session>();
        if (!File.Exists(dbPath))
        {
            return list;
        }
        try
        {
            using var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source=file:{dbPath}?mode=ro");
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT id,cwd,coalesce(nullif(name,''),title,''),updated_at,coalesce(archived,0) FROM threads ORDER BY updated_at DESC LIMIT 500";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                // Codex stores the folder it was started in; a row with none
                // (an older thread, or one whose folder is gone) still has to
                // be grouped under something the page can split.
                var cwd = Session.Clean(r.IsDBNull(1) ? "" : r.GetString(1));
                if (cwd.Length == 0)
                {
                    cwd = ClaudeNative.Unnamed;
                }
                list.Add(new Session
                {
                    ID = Session.NativeKey("codex", r.GetString(0)),
                    Agent = "codex",
                    NativeID = r.GetString(0),
                    Cwd = cwd,
                    Workspace = cwd,
                    Title = r.GetString(2),
                    Status = "sleeping",
                    Updated = r.GetString(3),
                    // Codex keeps the archive itself: the row says so, so the
                    // sidebar's Unarchive appears for it.
                    Archived = !r.IsDBNull(4) && r.GetInt64(4) != 0,
                });
            }
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            // An index another Codex is rewriting: the next pass reads it.
        }
        return list;
    }

    public HistoryPage History(string nativeId, string agent, int limit, string before)
    {
        // Codex's own app-server answers thread/turns/list while it runs; the
        // rollout file beside it is the full record of the same turn, which a
        // client can read without one (native.go, rollout.go).
        var page = new HistoryPage();
        var rollout = Rollout(nativeId);
        if (rollout.Length == 0)
        {
            return page;
        }
        var lines = new List<string>();
        using (var stream = new FileStream(rollout, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var r = new StreamReader(stream))
        {
            for (var line = r.ReadLine(); line != null; line = r.ReadLine())
            {
                if (line.Length > 0)
                {
                    lines.Add(line);
                }
            }
        }
        // The rollout's completed items become the item/completed events the
        // page reads, and a subAgentActivity item is followed by that
        // subagent thread's tool items (CodexRollout, subagents.go).
        var events = CodexRollout.Events(lines, Session.NativeKey(agent, nativeId), Rollout);
        var end = events.Count;
        if (before.Length > 0 && int.TryParse(before, out var at) && at > 0 && at < events.Count)
        {
            end = at;
        }
        var start = Math.Max(0, end - limit);
        for (var i = start; i < end; i++) page.Events.Add(events[i]);
        page.HasMore = start > 0;
        page.Next = start.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return page;
    }

    private string Rollout(string nativeId)
    {
        foreach (var dir in new[] { Path.Combine(home, "sessions"), Path.Combine(home, "archived_sessions") })
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }
            var hit = Directory.EnumerateFiles(dir, "*" + nativeId + "*.jsonl", SearchOption.AllDirectories).FirstOrDefault();
            if (hit != null)
            {
                return hit;
            }
        }
        return "";
    }
}

// AgyNative reads agy's own conversation index, read-only, by the names the
// CLI writes: conversation_summaries (conversation_id, title, preview,
// last_modified_time, workspace_uris). A conversation's folder comes from its
// workspace URI; a row with none is a conversation that never touched a
// folder, and the list leaves it out, as the Go workbench does
// (agy_native.go's agyRowsLocked).
internal sealed class AgyNative(string home) : INativeReader
{
    private readonly string dbPath = Path.Combine(home, "conversation_summaries.db");

    public IEnumerable<Session> Sessions()
    {
        var list = new List<Session>();
        if (!File.Exists(dbPath))
        {
            return list;
        }
        try
        {
            using var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source=file:{dbPath}?mode=ro");
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT conversation_id, title, preview, last_modified_time, workspace_uris FROM conversation_summaries ORDER BY last_modified_time DESC LIMIT 500";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var id = r.IsDBNull(0) ? "" : r.GetString(0);
                if (id.Length == 0)
                {
                    continue;
                }
                var cwd = Session.Clean(FirstFolder(r.IsDBNull(4) ? "" : r.GetString(4)));
                if (cwd.Length == 0)
                {
                    continue;
                }
                var title = r.IsDBNull(1) ? "" : r.GetString(1).Trim();
                if (title.Length == 0)
                {
                    title = (r.IsDBNull(2) ? "" : r.GetString(2)).Trim();
                }
                list.Add(new Session
                {
                    ID = Session.NativeKey("agy", id),
                    Agent = "agy",
                    NativeID = id,
                    Cwd = cwd,
                    Workspace = cwd,
                    Title = title.Length > 0 ? title : id,
                    Status = "sleeping",
                    Updated = r.IsDBNull(3) ? "" : r.GetString(3),
                });
            }
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            // An index this agy version shaped differently: the list misses
            // its conversations, and Claude's and Codex's still show.
        }
        return list;
    }

    // FirstFolder is the first workspace URI's folder: the URIs are JSON
    // (["file:///G:/x"]), and a row without one has no place to run in.
    private static string FirstFolder(string uris)
    {
        try
        {
            if (JsonNode.Parse(uris) is JsonArray list)
            {
                foreach (var u in list)
                {
                    var uri = Json.Str(u);
                    if (uri.Length == 0)
                    {
                        continue;
                    }
                    if (Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.IsFile)
                    {
                        return Path.GetFullPath(parsed.LocalPath).TrimEnd(Path.DirectorySeparatorChar);
                    }
                }
            }
        }
        catch (System.Text.Json.JsonException)
        {
            // Not JSON in this version: no folder, so no row.
        }
        return "";
    }

    public HistoryPage History(string nativeId, string agent, int limit, string before) => new();
}
// NativeCatalog is the three readers behind one list (native.go). Sessions the
// OpenCodeNative reads OpenCode's own database (~/.local/share/opencode/
// opencode.db), read-only: a session row per conversation, and the messages
// and parts a conversation is made of. Its transcript is projected into the
// ACP shapes the live turns carry (session/update with user_message_chunk,
// agent_message_chunk and agent_thought_chunk), so the page reads a session
// the same way whether it just ran or was read back.
internal sealed class OpenCodeNative : INativeReader, IDeletable
{
    private readonly string dbPath;

    public OpenCodeNative(string dataHome)
    {
        dbPath = Path.Combine(dataHome, "opencode.db");
    }

    public IEnumerable<Session> Sessions()
    {
        var list = new List<Session>();
        if (!File.Exists(dbPath))
        {
            return list;
        }
        try
        {
            using var db = Open();
            // `session` is the older table and `session_v2` the newer one; a
            // conversation lives in whichever the installed CLI writes, and
            // both are read so neither kind disappears from the list.
            foreach (var table in new[] { "session_v2", "session" })
            {
                if (!Has(db, table))
                {
                    continue;
                }
                using var cmd = db.CreateCommand();
                cmd.CommandText = $"SELECT id,coalesce(title,''),coalesce(directory,''),time_updated,coalesce(time_archived,0) FROM {table} ORDER BY time_updated DESC LIMIT 500";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var id = r.GetString(0);
                    if (list.Exists(s => s.NativeID == id))
                    {
                        continue;
                    }
                    var cwd = Session.Clean(r.IsDBNull(2) ? "" : r.GetString(2));
                    if (cwd.Length == 0)
                    {
                        cwd = ClaudeNative.Unnamed;
                    }
                    list.Add(new Session
                    {
                        ID = Session.NativeKey("opencode", id),
                        Agent = "opencode",
                        NativeID = id,
                        Cwd = cwd,
                        Workspace = cwd,
                        Title = r.IsDBNull(1) ? "" : r.GetString(1),
                        Status = "sleeping",
                        Updated = Time(r.IsDBNull(3) ? 0 : r.GetInt64(3)),
                        Archived = !r.IsDBNull(4) && r.GetInt64(4) != 0,
                    });
                }
            }
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            // An index another OpenCode is rewriting: the next pass reads it.
        }
        return list;
    }

    // Delete removes the session from both generations of the table: the
    // newer session_v2 and the older session, which OpenCode's own CLI
    // `session delete` leaves behind (a row the sidebar still listed after the
    // CLI said the session was deleted). With foreign keys on, each table's
    // messages and parts, todos and blobs go with it; child sessions go too,
    // as the CLI's own delete does.
    public bool Delete(string nativeId)
    {
        if (nativeId.Length == 0 || nativeId.IndexOfAny([' ', '/', '\\', ':', '.']) >= 0)
        {
            return false;
        }
        if (!File.Exists(dbPath))
        {
            return false;
        }
        try
        {
            using var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath};Foreign Keys=True");
            db.Open();
            using (var pragma = db.CreateCommand())
            {
                // Microsoft.Data.Sqlite may leave this off unless asked; the
                // rows hanging off a session only go if it is on.
                pragma.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
                pragma.ExecuteNonQuery();
            }
            using var tx = db.BeginTransaction();
            var removed = false;
            foreach (var table in new[] { "session_v2", "session" })
            {
                if (!Has(db, table))
                {
                    continue;
                }
                var ids = new List<string> { nativeId };
                using (var walk = db.CreateCommand())
                {
                    walk.Transaction = tx;
                    walk.CommandText = $"WITH RECURSIVE kids(id) AS (SELECT id FROM {table} WHERE id=$id UNION ALL SELECT s.id FROM {table} s JOIN kids k ON s.parent_id=k.id) SELECT id FROM kids";
                    walk.Parameters.AddWithValue("$id", nativeId);
                    using var reader = walk.ExecuteReader();
                    while (reader.Read())
                    {
                        var id = reader.GetString(0);
                        if (!ids.Contains(id))
                        {
                            ids.Add(id);
                        }
                    }
                }
                foreach (var id in ids)
                {
                    using var del = db.CreateCommand();
                    del.Transaction = tx;
                    del.CommandText = $"DELETE FROM {table} WHERE id=$id";
                    del.Parameters.AddWithValue("$id", id);
                    if (del.ExecuteNonQuery() > 0)
                    {
                        removed = true;
                    }
                }
            }
            tx.Commit();
            return removed;
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            Log.Error("opencode delete: " + ex.Message);
            return false;
        }
    }

    public HistoryPage History(string nativeId, string agent, int limit, string before)
    {
        var page = new HistoryPage();
        if (!File.Exists(dbPath))
        {
            return page;
        }
        try
        {
            using var db = Open();
            // The newest message id in the earlier page is the cursor: rows
            // before it are the ones a "load older" asks for.
            var ceiling = long.MaxValue;
            if (before.Length > 0)
            {
                using var at = db.CreateCommand();
                at.CommandText = "SELECT coalesce((SELECT time_created FROM message WHERE id=$id), (SELECT time_created FROM session_message WHERE id=$id), 0)";
                at.Parameters.AddWithValue("$id", before);
                ceiling = Convert.ToInt64(at.ExecuteScalar() ?? 0L);
                if (ceiling == 0)
                {
                    ceiling = long.MaxValue;
                }
            }
            var rows = Messages(db, nativeId, ceiling, limit);
            if (rows.Count == 0)
            {
                return page;
            }
            page.HasMore = rows.Count >= limit;
            page.Next = page.HasMore ? rows[0].Id : "";
            var partsByMessage = Parts(db, [.. rows.Select(m => m.Id)]);
            var seq = 0;
            foreach (var m in rows)
            {
                var body = partsByMessage.TryGetValue(m.Id, out var ps) ? ps : [];
                if (body.Count == 0)
                {
                    // A user turn keeps its text on the message itself (there
                    // is no part for it), so that is what is read when no part
                    // came back.
                    var own = Json.Parse(m.Data);
                    var text = Json.Str(own?["text"]);
                    if (text.Length == 0)
                    {
                        text = Json.Str(own?["content"]);
                    }
                    if (text.Length > 0)
                    {
                        body = [new Piece("text", text, m.Data)];
                    }
                }
                foreach (var p in body)
                {
                    if (Projection(nativeId, m, p, seq++) is { } ev)
                    {
                        page.Events.Add(ev);
                    }
                }
            }
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            // A database being rewritten: the next read gets it.
            Log.Error($"opencode history {nativeId}: {ex.Message}");
        }
        return page;
    }

    private sealed record Row(string Id, string Role, long Created, string Data);
    private sealed record Piece(string Type, string Text, string Data);

    // Messages is the page of a conversation's own rows, oldest first within
    // the page: the newest `limit` at or before the cursor.
    private static List<Row> Messages(Microsoft.Data.Sqlite.SqliteConnection db, string session, long ceiling, int limit)
    {
        var rows = new List<Row>();
        // Two generations of the same data live side by side; whichever the
        // installed CLI filled is the one to read.
        var sources = new (string Table, string RoleCol)[]
        {
            ("message", "json_extract(data,'$.role')"),
            ("session_message", "type"),
        };
        foreach (var (table, roleCol) in sources)
        {
            if (!Has(db, table))
            {
                continue;
            }
            using var cmd = db.CreateCommand();
            cmd.CommandText = $"SELECT id,{roleCol},time_created,data FROM {table} WHERE session_id=$s AND time_created<=$c ORDER BY time_created DESC LIMIT $n";
            cmd.Parameters.AddWithValue("$s", session);
            cmd.Parameters.AddWithValue("$c", ceiling);
            cmd.Parameters.AddWithValue("$n", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                rows.Add(new Row(
                    r.GetString(0),
                    r.IsDBNull(1) ? "" : r.GetString(1),
                    r.GetInt64(2),
                    r.IsDBNull(3) ? "" : r.GetString(3)));
            }
            if (rows.Count > 0)
            {
                break;
            }
        }
        // Oldest first, so the transcript reads in order.
        rows.Reverse();
        return rows;
    }

    private static Dictionary<string, List<Piece>> Parts(Microsoft.Data.Sqlite.SqliteConnection db, string[] messageIds)
    {
        var map = new Dictionary<string, List<Piece>>(StringComparer.Ordinal);
        if (messageIds.Length == 0)
        {
            return map;
        }
        var names = string.Join(",", messageIds.Select((_, i) => "$m" + i));
        // `session_part` names its kind in a column and its text in the row's
        // JSON; `part` keeps both in the JSON only, so each is read from
        // whichever it has.
        foreach (var (table, orderCol, typeExpr) in new[]
        {
            ("session_part", "ordinal", "coalesce(type,'')"),
            ("part", "time_created", "coalesce(json_extract(data,'$.type'),'')"),
        })
        {
            if (!Has(db, table))
            {
                continue;
            }
            using var cmd = db.CreateCommand();
            cmd.CommandText = $"SELECT message_id,{typeExpr},coalesce(json_extract(data,'$.text'),''),data FROM {table} WHERE message_id IN ({names}) ORDER BY {orderCol}";
            for (var i = 0; i < messageIds.Length; i++)
            {
                cmd.Parameters.AddWithValue("$m" + i, messageIds[i]);
            }
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var id = r.GetString(0);
                if (!map.TryGetValue(id, out var list))
                {
                    list = [];
                    map[id] = list;
                }
                list.Add(new Piece(
                    r.IsDBNull(1) ? "" : r.GetString(1),
                    r.IsDBNull(2) ? "" : r.GetString(2),
                    r.IsDBNull(3) ? "" : r.GetString(3)));
            }
        }
        return map;
    }

    // Projection is one part as the ACP event the live turns would have sent.
    private static JsonObject? Projection(string session, Row message, Piece part, int seq)
    {
        var kind = part.Type switch
        {
            "text" when message.Role is "user" => "user_message_chunk",
            "text" => "agent_message_chunk",
            "reasoning" => "agent_thought_chunk",
            // Steps, tool calls and snapshots are not the conversation itself;
            // the page skips what it does not know, so they are left out.
            _ => null,
        };
        if (kind == null || part.Text.Length == 0)
        {
            return null;
        }
        var update = new JsonObject
        {
            ["sessionUpdate"] = kind,
            ["content"] = new JsonObject { ["type"] = "text", ["text"] = part.Text },
            // The page keys a block by this when it reads a record back.
            ["historyIndex"] = seq,
        };
        var data = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = "session/update",
            ["params"] = new JsonObject { ["sessionId"] = session, ["update"] = update },
        };
        return new JsonObject
        {
            ["seq"] = 0,
            ["session"] = Session.NativeKey("opencode", session),
            ["kind"] = "native",
            ["data"] = data,
            ["time"] = Time(message.Created),
        };
    }

    private static string Time(long ms) =>
        ms <= 0 ? "" : DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("o", System.Globalization.CultureInfo.InvariantCulture);

    private static bool Has(Microsoft.Data.Sqlite.SqliteConnection db, string table)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$t";
        cmd.Parameters.AddWithValue("$t", table);
        return cmd.ExecuteScalar() != null;
    }

    private Microsoft.Data.Sqlite.SqliteConnection Open()
    {
        var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source=file:{dbPath}?mode=ro");
        db.Open();
        return db;
    }
}

// client made that no CLI wrote yet come from the store instead, and the page
// merges the two.
internal sealed class NativeCatalog
{
    private readonly List<INativeReader> readers;

    public NativeCatalog()
    {
        readers =
        [
            new ClaudeNative(Home("CLAUDE_CONFIG_DIR", ".claude")),
            new CodexNative(Home("CODEX_HOME", ".codex")),
            new AgyNative(Home("AGY_HOME", Path.Combine(".gemini", "antigravity-cli"))),
            new DshNative(Home("DSH_HOME", ".dsh")),
            // OpenCode keeps its sessions in a database of its own, under the
            // user's local data (not a dot-folder, so the path is given here).
            new OpenCodeNative(OpenCodeDataHome()),
        ];
    }

    // OpenCodeDataHome is where OpenCode keeps opencode.db: its own
    // OPENCODE_DATA_HOME wins when set, then ~/.local/share/opencode (the
    // XDG-style folder it uses on Windows too, under the profile rather than
    // under %LOCALAPPDATA%).
    private static string OpenCodeDataHome()
    {
        var set = Environment.GetEnvironmentVariable("OPENCODE_DATA_HOME");
        if (set is { Length: > 0 })
        {
            return set;
        }
        return Agents.Home(Path.Combine(".local", "share", "opencode"));
    }

    // Home is the variable Settings may have set, else the CLI default.
    private static string Home(string variable, string fallback) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } v ? v : Agents.Home(fallback);

    public List<Session> List()
    {
        // Readers run at once. Each one stats and parses files under its own
        // tool's folder and shares no state with the others, so reading them
        // one after another only adds their disk waits together: on a cold
        // cache, reading every tool's records took 5.3 seconds serially, and
        // the page cannot report ready until this returns.
        var parts = new List<Session>[readers.Count];
        Parallel.For(
            0,
            readers.Count,
            i =>
            {
                var rows = new List<Session>();
                try
                {
                    rows.AddRange(readers[i].Sessions());
                }
                catch (IOException)
                {
                    // A file being rewritten: this reader's rows come next time.
                }
                parts[i] = rows;
            });
        var list = new List<Session>();
        foreach (var part in parts)
        {
            list.AddRange(part);
        }
        list.Sort((a, b) => string.CompareOrdinal(b.Updated, a.Updated));
        return list;
    }

    // Find is one session of the CLIs' own records, by its workbench id or its
    // native one: what a page opened from history asks for after a restart.
    // Delete removes one session's own record through its agent's reader;
    // false when that reader cannot (its CLI owns the archive, or it was
    // never found).
    public bool Delete(string agent, string nativeId) =>
        Reader(agent) is IDeletable d && d.Delete(nativeId);

    // Reader is the native reader of an agent; Claude's is the fallback, as
    // the Go side's default branch is.
    private INativeReader Reader(string agent) => agent switch
    {
        "codex" => readers.OfType<CodexNative>().First(),
        "agy" => readers.OfType<AgyNative>().First(),
        "dsh" => readers.OfType<DshNative>().First(),
        "opencode" => readers.OfType<OpenCodeNative>().First(),
        _ => readers.OfType<ClaudeNative>().First(),
    };

    public Session? Find(string id)
    {
        foreach (var s in List())
        {
            if (s.ID == id || (s.NativeID.Length > 0 && s.NativeID == id))
            {
                return s;
            }
        }
        return null;
    }

    public HistoryPage History(string id, int limit, string before)
    {
        var colon = id.IndexOf(':');
        if (colon < 0)
        {
            return new HistoryPage();
        }
        var agent = id[..colon];
        var native = id[(colon + 1)..];
        return Reader(agent).History(native, agent, limit, before);
    }
}
