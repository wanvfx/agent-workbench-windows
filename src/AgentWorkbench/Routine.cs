using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// A routine's schedule, in the workbench computer's local time (routine.go's
// When). Kinds: once | daily | interval | cron.
internal sealed class RoutineWhen
{
    public string Kind { get; set; } = "";
    public string Cron { get; set; } = "";
    public string At { get; set; } = "";
    public string Time { get; set; } = "";
    public int[]? Days { get; set; }
    public int Minutes { get; set; }

    public JsonObject ToJson()
    {
        var o = new JsonObject { ["kind"] = Kind };
        if (Kind == "cron") o["cron"] = Cron;
        if (Kind == "once") o["at"] = At;
        if (Kind == "daily")
        {
            o["time"] = Time;
            if (Days != null && Days.Length > 0)
            {
                o["days"] = new JsonArray([.. Days.Select(d => (JsonNode)JsonValue.Create(d))]);
            }
        }
        if (Kind == "interval") o["minutes"] = Minutes;
        return o;
    }

    public static RoutineWhen FromJson(JsonObject? o)
    {
        var w = new RoutineWhen { Kind = Json.Str(o?["kind"]) };
        if (o == null) return w;
        w.Cron = Json.Str(o["cron"]);
        w.At = Json.Str(o["at"]);
        w.Time = Json.Str(o["time"]);
        if (o["days"] is JsonArray days)
        {
            w.Days = [.. days.Select(d => int.TryParse(Json.Str(d), out var n) ? n : -1).Where(n => n >= 0)];
        }
        w.Minutes = (int)Json.Num(o["minutes"]);
        return w;
    }
}

// RoutineTarget is where a routine's message goes: an existing session, a
// new session started in a folder, or an assistant's folder.
internal sealed class RoutineTarget
{
    // session | new | assistant
    public string Kind { get; set; } = "";
    public string Session { get; set; } = "";
    public string Assistant { get; set; } = "";
    public string Agent { get; set; } = "";
    public string Cwd { get; set; } = "";
    public JsonObject? Options { get; set; }
    // An assistant's run in the background: nobody is there to answer, so it
    // is a background run (assistant_background.go's backgroundRoutine).
    public bool Background { get; set; }

    public JsonObject ToJson()
    {
        var o = new JsonObject { ["kind"] = Kind };
        if (Kind == "session") o["session"] = Session;
        if (Kind == "assistant")
        {
            o["assistant"] = Assistant;
            if (Background) o["background"] = true;
        }
        if (Kind == "new")
        {
            o["agent"] = Agent;
            o["cwd"] = Cwd;
            if (Options != null) o["options"] = Options.DeepClone();
        }
        return o;
    }

    public static RoutineTarget FromJson(JsonObject? o)
    {
        var t = new RoutineTarget { Kind = Json.Str(o?["kind"]) };
        if (o == null) return t;
        t.Session = Json.Str(o["session"]);
        t.Assistant = Json.Str(o["assistant"]);
        t.Agent = Json.Str(o["agent"]);
        t.Cwd = Json.Str(o["cwd"]);
        t.Options = o["options"] as JsonObject;
        t.Background = Json.Bool(o["background"]);
        return t;
    }
}

// RoutineCommand is a command line a routine runs in a folder.
internal sealed class RoutineCommand
{
    public string Run { get; set; } = "";
    public string Dir { get; set; } = "";
    public int TimeoutMin { get; set; }
    public bool NotifyOnOutput { get; set; }

    public JsonObject ToJson() => new()
    {
        ["run"] = Run,
        ["dir"] = Dir,
        ["timeoutMin"] = TimeoutMin,
        ["notifyOnOutput"] = NotifyOnOutput,
    };

    public static RoutineCommand FromJson(JsonObject? o) => new()
    {
        Run = Json.Str(o?["run"]),
        Dir = Json.Str(o?["dir"]),
        TimeoutMin = (int)Json.Num(o?["timeoutMin"]),
        NotifyOnOutput = Json.Bool(o?["notifyOnOutput"]),
    };
}

// Routine is one scheduled message/command (routine.go's Routine).
internal sealed class Routine
{
    public string ID { get; set; } = "";
    public string Name { get; set; } = "";
    public string Message { get; set; } = "";
    public bool Enabled { get; set; }
    public RoutineWhen When { get; set; } = new();
    public RoutineTarget? Target { get; set; }
    public RoutineCommand? Command { get; set; }
    public string CreatedBy { get; set; } = "page";
    public string Created { get; set; } = "";
    public string Anchor { get; set; } = "";
    public string Ran { get; set; } = "";
    // What its command printed waits for the user's approval before the
    // message takes it to an agent (routine.go's Approve).
    public bool Approve { get; set; }
    // A file the page offers to open while a run waits: what the command
    // wrote for the user to look at first, shown without an agent.
    public string Preview { get; set; } = "";

    // Computed for the page.
    public string Next { get; set; } = "";
    // Its assistant is turned off: it does not run.
    public bool AssistantOff { get; set; }
    public RoutineRun? Last { get; set; }
    public List<RoutineRun> Recent { get; set; } = [];
    public RoutineRun? Report { get; set; }
    // Its runs that wait for the user's approval, oldest first.
    public List<RoutineRun> Waiting { get; set; } = [];
    // Its runs that wait for their assistant's lane, oldest first.
    public List<RoutineRun> Held { get; set; } = [];

    public JsonObject ToJson()
    {
        var o = new JsonObject
        {
            ["id"] = ID,
            ["name"] = Name,
            ["enabled"] = Enabled,
            ["when"] = When.ToJson(),
            ["createdBy"] = CreatedBy,
            ["created"] = Created,
        };
        if (Message.Length > 0) o["message"] = Message;
        if (Target != null) o["target"] = Target.ToJson();
        if (Command != null) o["command"] = Command.ToJson();
        if (Anchor.Length > 0) o["anchor"] = Anchor;
        if (Ran.Length > 0) o["ran"] = Ran;
        if (Approve) o["approve"] = true;
        if (Preview.Length > 0) o["preview"] = Preview;
        if (Next.Length > 0) o["next"] = Next;
        if (AssistantOff) o["assistantOff"] = true;
        if (Last != null) o["last"] = Last.ToJson();
        if (Recent.Count > 0) o["recent"] = new JsonArray([.. Recent.Select(r => (JsonNode)r.ToJson())]);
        if (Report != null) o["report"] = Report.ToJson();
        if (Waiting.Count > 0) o["waiting"] = new JsonArray([.. Waiting.Select(r => (JsonNode)r.ToJson())]);
        if (Held.Count > 0) o["held"] = new JsonArray([.. Held.Select(r => (JsonNode)r.ToJson())]);
        return o;
    }

    public static Routine FromJson(JsonObject o) => new()
    {
        ID = Json.Str(o["id"]),
        Name = Json.Str(o["name"]),
        Message = Json.Str(o["message"]),
        Enabled = Json.Bool(o["enabled"]),
        When = RoutineWhen.FromJson(o["when"] as JsonObject),
        Target = o["target"] is JsonObject t ? RoutineTarget.FromJson(t) : null,
        Command = o["command"] is JsonObject c ? RoutineCommand.FromJson(c) : null,
        CreatedBy = Json.Str(o["createdBy"]),
        Created = Json.Str(o["created"]),
        Anchor = Json.Str(o["anchor"]),
        Ran = Json.Str(o["ran"]),
        Approve = Json.Bool(o["approve"]),
        Preview = Json.Str(o["preview"]),
    };
}

// RoutineRun is one time a routine was due.
internal sealed class RoutineRun
{
    public string ID { get; set; } = "";
    public string Routine { get; set; } = "";
    public string Name { get; set; } = "";
    public string Due { get; set; } = "";
    public string Started { get; set; } = "";
    public string Finished { get; set; } = "";
    // running | waiting | sent | queued | done | failed | skipped
    public string Status { get; set; } = "";
    public string Session { get; set; } = "";
    // The assistant whose lane this run holds ("" for a plain session).
    public string Assistant { get; set; } = "";
    // When the lane let it through (held until then).
    public string Sent { get; set; } = "";
    // held: the routine whose work holds the lane now, and its session.
    public string Behind { get; set; } = "";
    public string BehindSession { get; set; } = "";
    // Runs of the same routine merged into this one.
    public int Merged { get; set; }
    public string MergedInto { get; set; } = "";
    public int? Exit { get; set; }
    public string Output { get; set; } = "";
    public string Error { get; set; } = "";
    public bool Notify { get; set; }
    public string Report { get; set; } = "";
    public bool ForYou { get; set; }
    public string Seen { get; set; } = "";

    public JsonObject ToJson()
    {
        var o = new JsonObject
        {
            ["id"] = ID,
            ["routine"] = Routine,
            ["name"] = Name,
            ["due"] = Due,
            ["started"] = Started,
            ["status"] = Status,
        };
        if (Finished.Length > 0) o["finished"] = Finished;
        if (Session.Length > 0) o["session"] = Session;
        if (Assistant.Length > 0) o["assistant"] = Assistant;
        if (Sent.Length > 0) o["sent"] = Sent;
        if (Behind.Length > 0) o["behind"] = Behind;
        if (BehindSession.Length > 0) o["behindSession"] = BehindSession;
        if (Merged > 0) o["merged"] = Merged;
        if (MergedInto.Length > 0) o["mergedInto"] = MergedInto;
        if (Exit.HasValue) o["exit"] = Exit.Value;
        if (Output.Length > 0) o["output"] = Output;
        if (Error.Length > 0) o["error"] = Error;
        if (Notify) o["notify"] = true;
        if (Report.Length > 0) o["report"] = Report;
        if (ForYou) o["forYou"] = true;
        if (Seen.Length > 0) o["seen"] = Seen;
        return o;
    }

    public static RoutineRun FromJson(JsonObject o) => new()
    {
        ID = Json.Str(o["id"]),
        Routine = Json.Str(o["routine"]),
        Name = Json.Str(o["name"]),
        Due = Json.Str(o["due"]),
        Started = Json.Str(o["started"]),
        Finished = Json.Str(o["finished"]),
        Status = Json.Str(o["status"]),
        Session = Json.Str(o["session"]),
        Assistant = Json.Str(o["assistant"]),
        Sent = Json.Str(o["sent"]),
        Behind = Json.Str(o["behind"]),
        BehindSession = Json.Str(o["behindSession"]),
        Merged = (int)Json.Num(o["merged"]),
        MergedInto = Json.Str(o["mergedInto"]),
        Exit = o["exit"] is JsonValue ev && ev.TryGetValue<int>(out var ei) ? ei : null,
        Output = Json.Str(o["output"]),
        Error = Json.Str(o["error"]),
        Notify = Json.Bool(o["notify"]),
        Report = Json.Str(o["report"]),
        ForYou = Json.Bool(o["forYou"]),
        Seen = Json.Str(o["seen"]),
    };
}

// Schedule arithmetic: when a routine is next due, in local time (routine.go's
// When.next and clockTime). Kept apart from the manager so a test can check
// the dates without a running client.
internal static class RoutineClock
{
    public static (int hour, int minute, bool ok) ClockTime(string s)
    {
        if (TimeSpan.TryParseExact(s, @"hh\:mm", CultureInfo.InvariantCulture, out var t)
            || TimeSpan.TryParseExact(s, @"h\:mm", CultureInfo.InvariantCulture, out t))
        {
            if (t.TotalHours < 24) return (t.Hours, t.Minutes, true);
        }
        return (0, 0, false);
    }

    private static bool OnDay(int[]? days, DayOfWeek d)
    {
        if (days == null || days.Length == 0) return true;
        return days.Contains((int)d);
    }

    // Next returns the next time after `after`, or default when there is none.
    public static DateTime? Next(RoutineWhen w, DateTime after, DateTime anchor)
    {
        // Everything here is the computer's local time: a caller that passes
        // UTC (a test, or a stamp read back) is moved to local first, so the
        // comparison does not mix two clocks.
        if (after.Kind == DateTimeKind.Utc) after = after.ToLocalTime();
        if (anchor.Kind == DateTimeKind.Utc) anchor = anchor.ToLocalTime();
        switch (w.Kind)
        {
            case "once":
                if (!DateTimeOffset.TryParse(w.At, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)) return null;
                var local = at.LocalDateTime;
                return local > after ? local : null;
            case "daily":
                {
                    var (hour, minute, ok) = ClockTime(w.Time);
                    if (!ok) return null;
                    for (var i = 0; i <= 7; i++)
                    {
                        var day = after.Date.AddDays(i);
                        var t = day.AddHours(hour).AddMinutes(minute);
                        if (t > after && OnDay(w.Days, t.DayOfWeek)) return t;
                    }
                    return null;
                }
            case "interval":
                {
                    if (w.Minutes <= 0) return null;
                    var step = TimeSpan.FromMinutes(w.Minutes);
                    var start = anchor == default ? after : anchor;
                    if (start > after)
                    {
                        return start;
                    }
                    var n = (long)((after - start) / step) + 1;
                    return start + step * n;
                }
            case "cron":
                return CronNext(w.Cron, after);
            default:
                return null;
        }
    }

    // CronNext parses a standard 5-field cron expression (or a @descriptor)
    // and returns the next local time after `after`. Supports *, lists, ranges
    // and steps on each field; names are not needed for the common schedules.
    public static DateTime? CronNext(string expr, DateTime after)
    {
        var fields = expr.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 5) return null;
        if (!TryField(fields[0], 0, 59, out var minutes)) return null;
        if (!TryField(fields[1], 0, 23, out var hours)) return null;
        if (!TryField(fields[2], 1, 31, out var doms)) return null;
        if (!TryField(fields[3], 1, 12, out var months)) return null;
        if (!TryField(fields[4], 0, 6, out var dows)) return null;
        var t = new DateTime(after.Year, after.Month, after.Day, after.Hour, after.Minute, 0).AddMinutes(1);
        var limit = after.AddYears(5);
        while (t < limit)
        {
            if (!months.Contains(t.Month)) { t = new DateTime(t.Year, t.Month, 1).AddMonths(1); continue; }
            if (!doms.Contains(t.Day) || !dows.Contains((int)t.DayOfWeek)) { t = t.Date.AddDays(1); continue; }
            if (!hours.Contains(t.Hour)) { t = t.Date.AddHours(t.Hour + 1); continue; }
            if (!minutes.Contains(t.Minute)) { t = t.AddMinutes(1); continue; }
            return t;
        }
        return null;
    }

    private static bool TryField(string f, int lo, int hi, out HashSet<int> set)
    {
        set = [];
        foreach (var part in f.Split(','))
        {
            var step = 1;
            var p = part;
            if (p.Contains('/'))
            {
                var kv = p.Split('/');
                if (kv.Length != 2 || !int.TryParse(kv[1], out step) || step <= 0) return false;
                p = kv[0];
            }
            int a, b;
            if (p == "*")
            {
                a = lo; b = hi;
            }
            else if (p.Contains('-'))
            {
                var kv = p.Split('-');
                if (kv.Length != 2 || !int.TryParse(kv[0], out a) || !int.TryParse(kv[1], out b)) return false;
            }
            else
            {
                if (!int.TryParse(p, out a)) return false;
                b = a;
            }
            if (a < lo || b > hi || a > b) return false;
            for (var v = a; v <= b; v += step) set.Add(v);
        }
        return set.Count > 0;
    }
}
