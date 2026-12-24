using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// Store keeps what has no native record: the session index (its settings and
// placeholders), the client's own settings, and a short event cache. SQLite in
// WAL mode; one connection, so every write is ordered like the page's cursor
// (store.go).
//
// Nothing here is the conversation: the CLIs' records are. Dropping the
// database loses settings and the last week of events, not a turn
//.
internal sealed class Store : IDisposable
{
    private readonly Microsoft.Data.Sqlite.SqliteConnection db;
    private readonly object mu = new();

    public Store(string path)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}");
        db.Open();
        Exec(@"PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;
CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY,value TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS sessions(id TEXT PRIMARY KEY,agent TEXT,cwd TEXT,title TEXT,native_id TEXT,status TEXT,updated TEXT);
CREATE TABLE IF NOT EXISTS events(seq INTEGER PRIMARY KEY AUTOINCREMENT,session TEXT,kind TEXT,data TEXT,time TEXT);
CREATE TABLE IF NOT EXISTS routines(id TEXT PRIMARY KEY,data TEXT NOT NULL,created TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS routine_runs(id TEXT PRIMARY KEY,routine TEXT NOT NULL,started TEXT NOT NULL,data TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS assistant_changes(id TEXT PRIMARY KEY,started TEXT NOT NULL,data TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS agent_messages(id TEXT PRIMARY KEY,created TEXT NOT NULL,sender TEXT,data TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS file_previews(id TEXT PRIMARY KEY,session TEXT NOT NULL,root TEXT NOT NULL,entry TEXT NOT NULL,secret TEXT NOT NULL,used TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS preview_tabs(session TEXT PRIMARY KEY,value TEXT NOT NULL,used TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS events_session ON events(session,seq);
CREATE INDEX IF NOT EXISTS routine_runs_routine ON routine_runs(routine,started);");
        RepairMovedEvents();
    }

    private void Exec(string sql)
    {
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
    }

    // Setting reads one value; null when it was never written.
    public string? Get(string key)
    {
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT value FROM settings WHERE key=$k";
            cmd.Parameters.AddWithValue("$k", key);
            return cmd.ExecuteScalar() as string;
        }
    }

    public void Set(string key, string value)
    {
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "INSERT INTO settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value);
            cmd.ExecuteNonQuery();
        }
    }

    // Unset drops one setting: a value that belonged to something no longer
    // there (a session's settings under a token it has left behind).
    public void Unset(string key)
    {
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "DELETE FROM settings WHERE key=$k";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.ExecuteNonQuery();
        }
    }

    // Append records one event and returns its place in the stream: the id
    // is the cursor the page resumes after (store.go's events).
    public long Append(string session, string kind, JsonNode? data)
    {
        var time = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "INSERT INTO events(session,kind,data,time) VALUES($s,$k,$d,$t)";
            cmd.Parameters.AddWithValue("$s", session);
            cmd.Parameters.AddWithValue("$k", kind);
            cmd.Parameters.AddWithValue("$d", Json.Dump(data));
            cmd.Parameters.AddWithValue("$t", time);
            cmd.ExecuteNonQuery();
            using var id = db.CreateCommand();
            id.CommandText = "SELECT last_insert_rowid()";
            return (long)(id.ExecuteScalar() ?? 0L);
        }
    }

    // EventsAfter reads up to limit events after seq, oldest first.
    public List<Event> EventsAfter(long seq, int limit)
    {
        var list = new List<Event>();
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT seq,session,kind,data,time FROM events WHERE seq>$after ORDER BY seq LIMIT $limit";
            cmd.Parameters.AddWithValue("$after", seq);
            cmd.Parameters.AddWithValue("$limit", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new Event
                {
                    Seq = r.GetInt64(0),
                    Session = r.GetString(1),
                    Kind = r.GetString(2),
                    Data = Json.Parse(r.GetString(3)),
                    Time = r.GetString(4),
                });
            }
        }
        return list;
    }

    public long MaxSeq()
    {
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT coalesce(max(seq),0) FROM events";
            return (long)(cmd.ExecuteScalar() ?? 0L);
        }
    }

    // EventsFor lists one session's events before a cursor, newest first,
    // the way the side chat reads its history (side.go's sideHistory).
    public List<Event> EventsFor(string session, long before, int limit)
    {
        var list = new List<Event>();
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT seq,session,kind,data,time FROM events WHERE session=$s AND seq<$b ORDER BY seq DESC LIMIT $n";
            cmd.Parameters.AddWithValue("$s", session);
            cmd.Parameters.AddWithValue("$b", before <= 0 ? long.MaxValue : before);
            cmd.Parameters.AddWithValue("$n", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new Event
                {
                    Seq = r.GetInt64(0),
                    Session = r.GetString(1),
                    Kind = r.GetString(2),
                    Data = Json.Parse(r.GetString(3)),
                    Time = r.GetString(4),
                });
            }
        }
        list.Reverse();
        return list;
    }

    // SettingsWithPrefix lists the settings whose key starts with prefix.
    public List<(string Key, string Value)> SettingsWithPrefix(string prefix)
    {
        var list = new List<(string, string)>();
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT key,value FROM settings WHERE key LIKE $p";
            cmd.Parameters.AddWithValue("$p", prefix + "%");
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add((r.GetString(0), r.GetString(1)));
            }
        }
        return list;
    }

    // Save writes a session's own columns; its title and status are what the
    // list shows before the native record is read.
    public void Save(Session s)
    {
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = @"INSERT INTO sessions(id,agent,cwd,title,native_id,status,updated) VALUES($id,$agent,$cwd,$title,$native,$status,$updated)
ON CONFLICT(id) DO UPDATE SET agent=excluded.agent,cwd=excluded.cwd,title=excluded.title,native_id=excluded.native_id,status=excluded.status,updated=excluded.updated";
            cmd.Parameters.AddWithValue("$id", s.ID);
            cmd.Parameters.AddWithValue("$agent", s.Agent);
            cmd.Parameters.AddWithValue("$cwd", s.Cwd);
            cmd.Parameters.AddWithValue("$title", s.Title);
            cmd.Parameters.AddWithValue("$native", s.NativeID);
            cmd.Parameters.AddWithValue("$status", s.Status);
            cmd.Parameters.AddWithValue("$updated", s.Updated);
            cmd.ExecuteNonQuery();
        }
    }

    // Remove drops a session's own row: a session that moved to its native id
    // leaves its token row behind otherwise, and the list would show it twice
    // (manager.go's moveSessionRows deletes the same row).
    public void Remove(string id)
    {
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "DELETE FROM sessions WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    // MoveEvents follows a session to the id its engine gave it: the events
    // already filed under the token it was made with (the user's message, the
    // start of the turn) belong to the session now named natively. Without
    // this the page reading the new id sees a conversation that begins with
    // the answer only.
    public void MoveEvents(string from, string to)
    {
        if (from.Length == 0 || to.Length == 0 || from == to)
        {
            return;
        }
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "UPDATE events SET session=$to WHERE session=$from";
            cmd.Parameters.AddWithValue("$to", to);
            cmd.Parameters.AddWithValue("$from", from);
            cmd.ExecuteNonQuery();
        }
    }

    // RepairMovedEvents fixes what earlier builds left behind: a session that
    // moved to its native id kept the status event (carrying previousId) under
    // the new id, while the events before the move stayed under the old token.
    // Run at start, it moves those rows to the session that named them.
    private void RepairMovedEvents()
    {
        lock (mu)
        {
            var moves = new List<(string From, string To)>();
            using (var read = db.CreateCommand())
            {
                // The old token id is a fresh random value per session, so an
                // UPDATE matches only the rows that session left behind.
                read.CommandText = "SELECT session, data FROM events WHERE kind='status' AND data LIKE '%\"previousId\"%'";
                using var r = read.ExecuteReader();
                while (r.Read())
                {
                    var to = r.GetString(0);
                    try
                    {
                        var from = Json.Str(JsonNode.Parse(r.GetString(1))?["previousId"]);
                        if (from.Length > 0 && from != to)
                        {
                            moves.Add((from, to));
                        }
                    }
                    catch (JsonException)
                    {
                        // Not our shape: leave it alone.
                    }
                }
            }
            foreach (var (from, to) in moves)
            {
                using var cmd = db.CreateCommand();
                cmd.CommandText = "UPDATE events SET session=$to WHERE session=$from";
                cmd.Parameters.AddWithValue("$to", to);
                cmd.Parameters.AddWithValue("$from", from);
                cmd.ExecuteNonQuery();
            }
        }
    }

    // Forget drops everything this client kept about a session that no longer
    // exists: its rows under the token and native ids, its events, and the
    // settings written for it (options, a rename).
    public void Forget(string id, string agent, string nativeId)
    {
        var ids = new List<string> { id };
        if (nativeId.Length > 0)
        {
            ids.Add(Session.NativeKey(agent, nativeId));
        }
        lock (mu)
        {
            foreach (var one in ids)
            {
                using (var cmd = db.CreateCommand())
                {
                    cmd.CommandText = "DELETE FROM sessions WHERE id=$id";
                    cmd.Parameters.AddWithValue("$id", one);
                    cmd.ExecuteNonQuery();
                }
                using (var cmd = db.CreateCommand())
                {
                    cmd.CommandText = "DELETE FROM events WHERE session=$id";
                    cmd.Parameters.AddWithValue("$id", one);
                    cmd.ExecuteNonQuery();
                }
                using (var cmd = db.CreateCommand())
                {
                    cmd.CommandText = "DELETE FROM settings WHERE key=$k";
                    cmd.Parameters.AddWithValue("$k", "options:" + one);
                    cmd.ExecuteNonQuery();
                }
                using (var cmd = db.CreateCommand())
                {
                    cmd.CommandText = "DELETE FROM settings WHERE key=$k";
                    cmd.Parameters.AddWithValue("$k", "title." + one);
                    cmd.ExecuteNonQuery();
                }
            }
        }
    }

    // Saved reads the sessions the client made whose engine has not written
    // its native record yet (a Claude fork before its first message).
    public List<Session> Saved()
    {
        var list = new List<Session>();
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT id,agent,cwd,title,native_id,status,updated FROM sessions ORDER BY updated DESC LIMIT 500";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new Session
                {
                    ID = r.GetString(0),
                    Agent = r.GetString(1),
                    Cwd = r.GetString(2),
                    Title = r.GetString(3),
                    NativeID = r.GetString(4),
                    Status = r.GetString(5),
                    Updated = r.GetString(6),
                });
            }
        }
        return list;
    }

    // Prune drops events older than a week, and keeps at most perSession of
    // what is left: it is a delivery buffer, never the conversation
    // (store.go's eventRetention). Each statement is its own command with its
    // own value, so a value cannot land on the wrong "?".
    public void Prune(int perSession = 2000)
    {
        var before = DateTime.UtcNow.AddDays(-7).ToString("yyyy-MM-ddTHH:mm:ssZ");
        lock (mu)
        {
            Run("DELETE FROM events WHERE time<$before", ("$before", before));
            Run(
                "DELETE FROM events WHERE seq NOT IN (SELECT seq FROM (SELECT seq,row_number() OVER (PARTITION BY session ORDER BY seq DESC) AS n FROM events) WHERE n<=$keep)",
                ("$keep", perSession));
        }
    }

    private void Run(string sql, params (string Name, object Value)[] values)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in values)
        {
            cmd.Parameters.AddWithValue(name, value);
        }
        cmd.ExecuteNonQuery();
    }
    public long SizeBytes()
    {
        try
        {
            return new FileInfo(Paths.Database).Length;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    public void Dispose()
    {
        lock (mu)
        {
            db.Dispose();
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    // --- routines (routine.go's store methods) ---------------------------

    public List<Routine> Routines()
    {
        var list = new List<Routine>();
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT data FROM routines ORDER BY created";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (Json.Parse(r.GetString(0)) is { } o)
                {
                    list.Add(Routine.FromJson(o));
                }
            }
        }
        return list;
    }

    public Routine? GetRoutine(string id)
    {
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT data FROM routines WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteScalar() is string s && Json.Parse(s) is { } o ? Routine.FromJson(o) : null;
        }
    }

    public void SaveRoutine(Routine v)
    {
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = @"INSERT INTO routines(id,data,created) VALUES($id,$data,$created)
ON CONFLICT(id) DO UPDATE SET data=excluded.data";
            cmd.Parameters.AddWithValue("$id", v.ID);
            cmd.Parameters.AddWithValue("$data", v.ToJson().ToJsonString());
            cmd.Parameters.AddWithValue("$created", v.Created);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteRoutine(string id)
    {
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "DELETE FROM routines WHERE id=$id; DELETE FROM routine_runs WHERE routine=$id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void SaveRun(RoutineRun run)
    {
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = @"INSERT INTO routine_runs(id,routine,started,data) VALUES($id,$routine,$started,$data)
ON CONFLICT(id) DO UPDATE SET data=excluded.data";
            cmd.Parameters.AddWithValue("$id", run.ID);
            cmd.Parameters.AddWithValue("$routine", run.Routine);
            cmd.Parameters.AddWithValue("$started", run.Started);
            cmd.Parameters.AddWithValue("$data", run.ToJson().ToJsonString());
            cmd.ExecuteNonQuery();
        }
    }

    // Runs lists a routine's runs, newest first.
    public List<RoutineRun> Runs(string routine, int limit)
    {
        var list = new List<RoutineRun>();
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT data FROM routine_runs WHERE routine=$r ORDER BY started DESC, rowid DESC LIMIT $n";
            cmd.Parameters.AddWithValue("$r", routine);
            cmd.Parameters.AddWithValue("$n", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (Json.Parse(r.GetString(0)) is { } o)
                {
                    list.Add(RoutineRun.FromJson(o));
                }
            }
        }
        return list;
    }

    // GetRun reads one run by id.
    public RoutineRun? GetRun(string id)
    {
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT data FROM routine_runs WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteScalar() is string s && Json.Parse(s) is { } o ? RoutineRun.FromJson(o) : null;
        }
    }

    // RunsByStatus lists one routine's runs in a status, oldest first.
    public List<RoutineRun> RunsByStatus(string routine, string status)
    {
        var list = new List<RoutineRun>();
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT data FROM routine_runs WHERE routine=$r ORDER BY started, rowid";
            cmd.Parameters.AddWithValue("$r", routine);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (Json.Parse(r.GetString(0)) is { } o)
                {
                    var run = RoutineRun.FromJson(o);
                    if (run.Status == status) list.Add(run);
                }
            }
        }
        return list;
    }

    // OpenRuns lists runs left in a non-final state by a previous process.
    public List<RoutineRun> OpenRuns()
    {
        var list = new List<RoutineRun>();
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT data FROM routine_runs";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (Json.Parse(r.GetString(0)) is { } o)
                {
                    var run = RoutineRun.FromJson(o);
                    if (run.Status is "running" or "queued" or "waiting") list.Add(run);
                }
            }
        }
        return list;
    }

    // LaneRuns lists a lane's runs in the given statuses, oldest first. A
    // lane is an assistant's routine work: the run records hold its folder
    // in the assistant field (lane.go's laneRuns).
    public List<RoutineRun> LaneRuns(string assistant, params string[] statuses)
    {
        var list = new List<RoutineRun>();
        var wanted = new HashSet<string>(statuses, StringComparer.Ordinal);
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT data FROM routine_runs ORDER BY started, rowid";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (Json.Parse(r.GetString(0)) is { } o)
                {
                    var run = RoutineRun.FromJson(o);
                    if (run.Assistant == assistant && wanted.Contains(run.Status)) list.Add(run);
                }
            }
        }
        return list;
    }

    // RunsWithStatus lists every run in the given statuses, oldest first.
    public List<RoutineRun> RunsWithStatus(params string[] statuses)
    {
        var list = new List<RoutineRun>();
        var wanted = new HashSet<string>(statuses, StringComparer.Ordinal);
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT data FROM routine_runs ORDER BY started, rowid";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (Json.Parse(r.GetString(0)) is { } o)
                {
                    var run = RoutineRun.FromJson(o);
                    if (wanted.Contains(run.Status)) list.Add(run);
                }
            }
        }
        return list;
    }

    // --- assistant changes (ingest / background runs, assistant_background.go) ---

    public void SaveChange(JsonObject change)
    {
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = @"INSERT INTO assistant_changes(id,started,data) VALUES($id,$started,$data)
ON CONFLICT(id) DO UPDATE SET data=excluded.data";
            cmd.Parameters.AddWithValue("$id", Json.Str(change["id"]));
            cmd.Parameters.AddWithValue("$started", Json.Str(change["started"]));
            cmd.Parameters.AddWithValue("$data", Json.Dump(change));
            cmd.ExecuteNonQuery();
        }
    }

    public List<JsonObject> Changes(int limit = 50)
    {
        var list = new List<JsonObject>();
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT data FROM assistant_changes ORDER BY started DESC, rowid DESC LIMIT $n";
            cmd.Parameters.AddWithValue("$n", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (Json.Parse(r.GetString(0)) is { } o) list.Add(o);
            }
        }
        return list;
    }

    public JsonObject? GetChange(string id)
    {
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT data FROM assistant_changes WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteScalar() is string s ? Json.Parse(s) : null;
        }
    }

    // --- agent messages (agent_messages.go) ---

    public void SaveMessage(JsonObject message)
    {
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = @"INSERT INTO agent_messages(id,created,sender,data) VALUES($id,$created,$sender,$data)
ON CONFLICT(id) DO UPDATE SET data=excluded.data";
            cmd.Parameters.AddWithValue("$id", Json.Str(message["id"]));
            cmd.Parameters.AddWithValue("$created", Json.Str(message["created"]));
            cmd.Parameters.AddWithValue("$sender", Json.Str(message["from"]));
            cmd.Parameters.AddWithValue("$data", Json.Dump(message));
            cmd.ExecuteNonQuery();
        }
    }

    public AgentMessage? GetMessage(string id)
    {
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT data FROM agent_messages WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteScalar() is string s && Json.Parse(s) is { } o ? AgentMessage.FromJson(o) : null;
        }
    }

    public List<AgentMessage> MessagesByRoot(string root)
    {
        var list = new List<AgentMessage>();
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT data FROM agent_messages ORDER BY created";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (Json.Parse(r.GetString(0)) is { } o)
                {
                    var m = AgentMessage.FromJson(o);
                    if (m.Root == root) list.Add(m);
                }
            }
        }
        return list;
    }

    public List<AgentMessage> MessagesFrom(string sender, string since)
    {
        var list = new List<AgentMessage>();
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT data FROM agent_messages WHERE sender=$s AND created>$c ORDER BY created";
            cmd.Parameters.AddWithValue("$s", sender);
            cmd.Parameters.AddWithValue("$c", since);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (Json.Parse(r.GetString(0)) is { } o) list.Add(AgentMessage.FromJson(o));
            }
        }
        return list;
    }

    // AllMessages lists every agent message, oldest first (the lifecycle
    // sweeps filter them in memory: there are few).
    public List<AgentMessage> AllMessages()
    {
        var list = new List<AgentMessage>();
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT data FROM agent_messages ORDER BY created";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (Json.Parse(r.GetString(0)) is { } o) list.Add(AgentMessage.FromJson(o));
            }
        }
        return list;
    }

    // --- file previews and preview tabs (store_previews.go) ---

    private static string PreviewStamp() => DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ");

    // FilePreview is the row for a session's file, made on first use; using it
    // again keeps it.
    public (string id, string secret) FilePreview(string session, string root, string entry)
    {
        lock (mu)
        {
            string id = "", secret = "";
            using (var cmd = db.CreateCommand())
            {
                cmd.CommandText = "SELECT id,secret FROM file_previews WHERE session=$s AND root=$r AND entry=$e";
                cmd.Parameters.AddWithValue("$s", session);
                cmd.Parameters.AddWithValue("$r", root);
                cmd.Parameters.AddWithValue("$e", entry);
                using var r = cmd.ExecuteReader();
                if (r.Read())
                {
                    id = r.GetString(0);
                    secret = r.GetString(1);
                }
            }
            if (id.Length > 0)
            {
                using var up = db.CreateCommand();
                up.CommandText = "UPDATE file_previews SET used=$u WHERE id=$id";
                up.Parameters.AddWithValue("$u", PreviewStamp());
                up.Parameters.AddWithValue("$id", id);
                up.ExecuteNonQuery();
                return (id, secret);
            }
            id = Id.Next()[..24];
            secret = Id.Next() + Id.Next();
            using var ins = db.CreateCommand();
            ins.CommandText = "INSERT INTO file_previews(id,session,root,entry,secret,used) VALUES($id,$s,$r,$e,$secret,$u)";
            ins.Parameters.AddWithValue("$id", id);
            ins.Parameters.AddWithValue("$s", session);
            ins.Parameters.AddWithValue("$r", root);
            ins.Parameters.AddWithValue("$e", entry);
            ins.Parameters.AddWithValue("$secret", secret);
            ins.Parameters.AddWithValue("$u", PreviewStamp());
            ins.ExecuteNonQuery();
            return (id, secret);
        }
    }

    // FilePreviewByID reads a file preview's row.
    public (string session, string root, string entry, string secret)? FilePreviewByID(string id)
    {
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT session,root,entry,secret FROM file_previews WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return (r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3));
        }
    }

    public bool ForgetFilePreview(string id)
    {
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "DELETE FROM file_previews WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public void ForgetFilePreviewsOf(string session)
    {
        lock (mu)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "DELETE FROM file_previews WHERE session=$s";
            cmd.Parameters.AddWithValue("$s", session);
            cmd.ExecuteNonQuery();
        }
    }

    // PreviewTabs reads a session's tabs; reading them counts as using them.
    public string? PreviewTabsOf(string session)
    {
        lock (mu)
        {
            string? raw = null;
            using (var cmd = db.CreateCommand())
            {
                cmd.CommandText = "SELECT value FROM preview_tabs WHERE session=$s";
                cmd.Parameters.AddWithValue("$s", session);
                raw = cmd.ExecuteScalar() as string;
            }
            if (raw == null) return null;
            using var up = db.CreateCommand();
            up.CommandText = "UPDATE preview_tabs SET used=$u WHERE session=$s";
            up.Parameters.AddWithValue("$u", PreviewStamp());
            up.Parameters.AddWithValue("$s", session);
            up.ExecuteNonQuery();
            return raw;
        }
    }

    // SetPreviewTabs stores a session's tabs; none removes the row.
    public void SetPreviewTabs(string session, string? value)
    {
        lock (mu)
        {
            if (value == null)
            {
                using var del = db.CreateCommand();
                del.CommandText = "DELETE FROM preview_tabs WHERE session=$s";
                del.Parameters.AddWithValue("$s", session);
                del.ExecuteNonQuery();
                return;
            }
            using var cmd = db.CreateCommand();
            cmd.CommandText = "INSERT INTO preview_tabs(session,value,used) VALUES($s,$v,$u) ON CONFLICT(session) DO UPDATE SET value=excluded.value,used=excluded.used";
            cmd.Parameters.AddWithValue("$s", session);
            cmd.Parameters.AddWithValue("$v", value);
            cmd.Parameters.AddWithValue("$u", PreviewStamp());
            cmd.ExecuteNonQuery();
        }
    }

    // PrunePreviews drops file previews and tabs unused since before.
    public int PrunePreviews(string before)
    {
        lock (mu)
        {
            var total = 0;
            foreach (var q in new[] { "DELETE FROM file_previews WHERE used < $c", "DELETE FROM preview_tabs WHERE used < $c" })
            {
                using var cmd = db.CreateCommand();
                cmd.CommandText = q;
                cmd.Parameters.AddWithValue("$c", before);
                total += cmd.ExecuteNonQuery();
            }
            return total;
        }
    }
}
