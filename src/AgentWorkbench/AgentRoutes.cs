using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentWorkbench;

// The agents' own commands (local_agent.go): what an agent in a session may
// ask the workbench for through /api/local/*: a routine it schedules itself,
// a new session the user asked for, a new assistant, a memory update, the
// catalog. Everything is scoped by the caller session (AGENT_WORKBENCH_SESSION).
internal static class AgentRoutes
{
    // Limits on what agents schedule.
    public const int RoutinesMax = 20;
    public const int MinMinutes = 15;
    public const int MessageMax = 8 << 10;
    public const string MessagePrefix = "[From another session: ";

    private static string[] DayNames => ["sun", "mon", "tue", "wed", "thu", "fri", "sat"];

    // ParseWhen reads the schedule of an agent routine: one of daily (with
    // optional days), every ("30m", "2h", "1d"), at ("2026-12-01 09:00") or
    // cron.
    public static (RoutineWhen? when, string? error) ParseWhen(JsonObject body)
    {
        var daily = Json.Str(body["daily"]);
        var every = Json.Str(body["every"]);
        var at = Json.Str(body["at"]);
        var cron = Json.Str(body["cron"]);
        var set = new[] { daily, every, at, cron }.Count(s => s.Length > 0);
        if (set != 1) return (null, "give one of daily, every, at or cron");
        if (daily.Length > 0)
        {
            var w = new RoutineWhen { Kind = "daily", Time = daily };
            if (body["days"] is JsonArray days)
            {
                var list = new List<int>();
                foreach (var d in days)
                {
                    var name = Json.Str(d).Trim().ToLowerInvariant();
                    var idx = Array.FindIndex(DayNames, n => n == name || (name.Length >= 3 && n.StartsWith(name[..Math.Min(3, name.Length)], StringComparison.Ordinal)));
                    if (idx < 0) return (null, $"days: \"{Json.Str(d)}\" is not a day (mon … sun)");
                    list.Add(idx);
                }
                if (list.Count > 0) w.Days = [.. list];
            }
            return (w, null);
        }
        if (cron.Length > 0)
        {
            var w = new RoutineWhen { Kind = "cron", Cron = cron.Trim() };
            if (RoutineClock.CronNext(w.Cron, DateTime.Now) == null) return (null, "cron: not a valid expression");
            return (w, null);
        }
        if (every.Length > 0)
        {
            var s = every.Trim().ToLowerInvariant();
            if (s.Length < 2 || !int.TryParse(s[..^1], out var n) || n <= 0) return (null, "every: like 30m, 2h or 1d");
            var minutes = s[^1] switch { 'm' => n, 'h' => n * 60, 'd' => n * 24 * 60, _ => 0 };
            if (minutes <= 0) return (null, "every: like 30m, 2h or 1d");
            return (new RoutineWhen { Kind = "interval", Minutes = minutes }, null);
        }
        if (!DateTime.TryParse(at, out var when)) return (null, "at: like \"2026-12-01 09:00\"");
        return (new RoutineWhen { Kind = "once", At = when.ToString("yyyy-MM-ddTHH:mm:ssK") }, null);
    }

    // CronGap is the shortest time between two runs of a cron expression over
    // the next week (routine.go's cronGap).
    public static TimeSpan? CronGap(string expr, DateTime now)
    {
        var t = RoutineClock.CronNext(expr, now);
        if (t == null) return null;
        var gap = TimeSpan.MaxValue;
        for (var i = 0; i < 200 && t < now.AddDays(8); i++)
        {
            var n = RoutineClock.CronNext(expr, t.Value);
            if (n == null) break;
            var d = n.Value - t.Value;
            if (d < gap) gap = d;
            t = n;
        }
        return gap;
    }

    // CallerSession is the session an id names now.
    public static Session? CallerSession(Manager m, string id)
    {
        if (id.Length == 0) return null;
        return m.Get(id);
    }

    // AssistantOf returns the assistant whose folder a session works in.
    public static JsonObject? AssistantOf(Assistants assistants, string cwd)
    {
        if (cwd.Length == 0) return null;
        var root = Agents.Home("assistants");
        foreach (var a in assistants.All())
        {
            var dir = Json.Str(a["dir"]);
            if (dir.Length == 0) continue;
            var path = Path.Combine(root, dir);
            if (string.Equals(path.TrimEnd('\\'), cwd.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return a;
        }
        return null;
    }

    // Target resolves --to: "this" (the caller's session, or its continuous
    // assistant), an assistant's folder, or a session id.
    public static (RoutineTarget? target, string? error) ResolveTarget(Manager m, Assistants assistants, string to, string caller)
    {
        to = to.Trim();
        if (to.Length == 0 || to == "this")
        {
            var s = CallerSession(m, caller);
            if (s == null) return (null, "--to this works only inside a workbench session; name an assistant or a session id");
            var a = AssistantOf(assistants, s.Cwd);
            if (a != null && Json.Str(a["sessions"]) == "continuous")
            {
                return (new RoutineTarget { Kind = "assistant", Assistant = Json.Str(a["dir"]) }, null);
            }
            return (new RoutineTarget { Kind = "session", Session = s.ID }, null);
        }
        var found = assistants.All().FirstOrDefault(a => Json.Str(a["dir"]) == to);
        if (found != null) return (new RoutineTarget { Kind = "assistant", Assistant = Json.Str(found["dir"]) }, null);
        var cs = CallerSession(m, to);
        if (cs != null) return (new RoutineTarget { Kind = "session", Session = cs.ID }, null);
        return (null, $"--to \"{to}\": not an assistant or a session");
    }

    // NewRoutine makes a message routine an agent asked for: it never runs a
    // command, runs at most every 15 minutes, and an agent has at most 20
    // switched on (local_agent.go's AgentRoutine).
    public static (Routine? routine, string? error) NewRoutine(RoutineScheduler routines, Manager m, Assistants assistants, JsonObject body)
    {
        var (when, werr) = ParseWhen(body);
        if (werr != null) return (null, werr);
        if (when!.Kind == "interval" && when.Minutes < MinMinutes) return (null, $"--every: at least {MinMinutes} minutes");
        if (when.Kind == "cron")
        {
            var gap = CronGap(when.Cron, DateTime.Now);
            if (gap == null || gap < TimeSpan.FromMinutes(MinMinutes)) return (null, $"--cron: at most every {MinMinutes} minutes");
        }
        var message = Json.Str(body["message"]);
        if (message.Trim().Length == 0) return (null, "--message is missing");
        if (Encoding.UTF8.GetByteCount(message) > MessageMax) return (null, $"--message: at most {MessageMax} bytes");
        var (target, terr) = ResolveTarget(m, assistants, Json.Str(body["to"]), Json.Str(body["caller"]));
        if (terr != null) return (null, terr);
        var caller = CallerSession(m, Json.Str(body["caller"]));
        var by = caller != null ? "agent:" + caller.ID : "agent:cli";
        var on = routines.List().Count(v => v.CreatedBy == by && v.Enabled);
        if (on >= RoutinesMax) return (null, $"this session has {on} routines switched on already; remove one first (routine rm)");
        var v = new Routine
        {
            Name = Json.Str(body["name"]).Trim(),
            Message = message,
            Enabled = true,
            When = when,
            Target = target,
            CreatedBy = by,
        };
        var saved = routines.Save(v, out var serr);
        if (serr != null) return (null, serr);
        return (saved, null);
    }

    // RemoveRoutine deletes a routine an agent made; the others are the user's.
    public static string? RemoveRoutine(RoutineScheduler routines, string id)
    {
        var v = routines.List().FirstOrDefault(x => x.ID == id);
        if (v == null) return "no such routine";
        if (!v.CreatedBy.StartsWith("agent:", StringComparison.Ordinal))
        {
            return "only routines an agent made can be removed here; the user changes the others in Settings → Routines";
        }
        routines.Delete(id);
        return null;
    }

    // FromLabel starts a message one session hands another: who sent it, so
    // the receiving agent knows nobody typed it.
    public static string FromLabel(Manager m, Assistants assistants, string caller)
    {
        var from = "a terminal";
        var s = CallerSession(m, caller);
        if (s != null)
        {
            from = s.Title;
            var a = AssistantOf(assistants, s.Cwd);
            if (a != null) from = Json.Str(a["name"]) + ": " + s.Title;
        }
        return MessagePrefix + from.Replace("]", ")").Replace("\n", " ") + "]\n\n";
    }

    // NewSession starts a session the user asked an assistant for: an ordinary
    // session in dir, with the assistant's message as its first. Only an
    // assistant's session may ask (local_agent.go's AgentNewSession).
    public static (Session? session, string? error) NewSession(Manager m, Assistants assistants, JsonObject body)
    {
        var caller = Json.Str(body["caller"]);
        var from = CallerSession(m, caller);
        if (from == null || AssistantOf(assistants, from.Cwd) == null)
        {
            return (null, "only an assistant starts sessions this way, when the user asks it to; start one from the page instead");
        }
        var text = Json.Str(body["text"]).Trim();
        if (text.Length == 0) return (null, "the first message is empty");
        if (Encoding.UTF8.GetByteCount(text) > MessageMax) return (null, $"the first message: at most {MessageMax} bytes");
        var dir = Json.Str(body["dir"]).Trim();
        if (dir.Length == 0) return (null, "--folder is missing");
        if (!Directory.Exists(dir)) return (null, "the folder does not exist: " + dir);
        var agent = Json.Str(body["agent"]);
        if (agent.Length == 0) agent = from.Agent;
        var title = Json.Str(body["title"]).Trim();
        var named = title.Length > 0 ? title : text;
        var s = m.Create(agent, dir, title, "", null);
        _ = m.Send(s.ID, FromLabel(m, assistants, caller) + text, null, false, false);
        return (s, null);
    }

    // Env is what an engine's environment carries for the agent-workbench
    // command (local_agent.go's engineEnv): the program to run, the data
    // directory (where agent-token is) and the session the command runs in.
    public static Dictionary<string, string> Env(string sessionId)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["AGENT_WORKBENCH_DATA_DIR"] = Paths.DataDir,
            ["AGENT_WORKBENCH_SESSION"] = sessionId,
            ["AGENT_WORKBENCH_MAILBOX"] = AgentMailbox.MailboxDir(Paths.DataDir),
        };
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe)) env["AGENT_WORKBENCH_BIN"] = exe;
        }
        catch (Exception)
        {
            // The command is then looked up on PATH.
        }
        return env;
    }

    // WithEnv adds the agent command's variables to what the engine already
    // carries.
    public static Dictionary<string, string> WithEnv(Dictionary<string, string>? baseEnv, string sessionId)
    {
        var mine = Env(sessionId);
        if (baseEnv == null) return mine;
        foreach (var kv in mine) baseEnv[kv.Key] = kv.Value;
        return baseEnv;
    }
}
