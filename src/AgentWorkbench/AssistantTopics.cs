using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// A continuous assistant's ongoing conversation (assistant.go's topics): one
// session is the current topic; a new topic starts when the day changed
// (after topicDayStarts), when its context filled (RotateNext), or when the
// user asks. The state lives in the store under "assistant:<dir>".
internal static class AssistantTopics
{
    // A topic day begins at this hour: before it, yesterday's topic goes on.
    public const int DayStarts = 4;
    public const int Kept = 50;

    public sealed class State
    {
        public string Current { get; set; } = "";
        public List<string> Previous { get; set; } = [];
        public bool RotateNext { get; set; }

        public JsonObject ToJson()
        {
            var o = new JsonObject { ["current"] = Current };
            if (Previous.Count > 0) o["previous"] = new JsonArray([.. Previous.Select(x => (JsonNode)JsonValue.Create(x))]);
            if (RotateNext) o["rotateNext"] = true;
            return o;
        }

        public static State FromJson(JsonObject o)
        {
            var st = new State { Current = Json.Str(o["current"]), RotateNext = Json.Bool(o["rotateNext"]) };
            if (o["previous"] is JsonArray arr) st.Previous = [.. arr.Select(x => Json.Str(x)).Where(x => x.Length > 0)];
            return st;
        }
    }

    private const string Prefix = "assistant:";

    public static State TopicState(Store store, string dir)
    {
        var raw = store.Get(Prefix + dir);
        if (raw == null) return new State();
        try { return Json.Parse(raw) is { } o ? State.FromJson(o) : new State(); }
        catch (Exception) { return new State(); }
    }

    public static void SaveTopic(Store store, string dir, State st)
    {
        if (st.Previous.Count > Kept) st.Previous = st.Previous[^Kept..];
        store.Set(Prefix + dir, st.ToJson().ToJsonString());
    }

    // TopicDay: when today's topic began: today at DayStarts, or yesterday's
    // before that hour.
    public static DateTime TopicDay(DateTime now)
    {
        var start = now.Date.AddHours(DayStarts);
        return now < start ? start.AddDays(-1) : start;
    }

    // Resting: nothing waits on the session and it is not at work.
    public static bool Resting(Session s) =>
        s.Attention.Length == 0 && (s.Status is "idle" or "sleeping" or "stopped" or "");

    // CurrentTopic: the assistant's ongoing session, after starting a new
    // topic when the day changed or its context filled (and it is not busy);
    // "" when the next message starts one.
    public static string CurrentTopic(Manager m, Store store, string dir, JsonObject a, DateTime now)
    {
        var st = TopicState(store, dir);
        if (st.Current.Length == 0) return "";
        var s = m.Get(st.Current);
        if (s == null)
        {
            st.Current = "";
            st.RotateNext = false;
            SaveTopic(store, dir, st);
            return "";
        }
        var hasUpdated = DateTime.TryParse(s.Updated, out var updated);
        if (Resting(s) && (st.RotateNext || (hasUpdated && updated < TopicDay(now))))
        {
            NewTopic(store, dir, st, ended => Ingest(m, dir, ended));
            return "";
        }
        return st.Current;
    }

    // NewTopic ends the ongoing topic: its session joins the earlier ones, and
    // what it had for the wiki is ingested.
    public static void NewTopic(Store store, string dir, State st, Action<string>? ended)
    {
        if (st.Current.Length > 0)
        {
            st.Previous.Add(st.Current);
            ended?.Invoke(st.Current);
        }
        st.Current = "";
        st.RotateNext = false;
        SaveTopic(store, dir, st);
    }

    private static void Ingest(Manager m, string dir, string ended)
    {
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var assistants = new Assistants(m.Store);
                var a = assistants.All().FirstOrDefault(x => Json.Str(x["dir"]) == dir);
                if (a != null && Json.Str(a["memory"]) == "wiki")
                {
                    var catalog = new NativeCatalog();
                    AssistantIngest.IngestNow(m, catalog, assistants, dir, ended);
                }
            }
            catch (Exception)
            {
                // A topic ending must not fail because the wiki could not be read.
            }
        });
    }

    // TopicMoved follows a session from its first id (a workbench token) to
    // its native one in the topics that name it.
    public static void TopicMoved(Store store, string oldId, string newId)
    {
        if (oldId.Length == 0 || newId.Length == 0 || oldId == newId) return;
        foreach (var (key, _) in store.SettingsWithPrefix(Prefix))
        {
            var dir = key[Prefix.Length..];
            if (dir.Length == 0 || dir.Contains('.')) continue;
            var st = TopicState(store, dir);
            var changed = false;
            if (st.Current == oldId) { st.Current = newId; changed = true; }
            for (var i = 0; i < st.Previous.Count; i++)
            {
                if (st.Previous[i] == oldId) { st.Previous[i] = newId; changed = true; }
            }
            if (changed) SaveTopic(store, dir, st);
        }
    }

    // TopicNow is the session of a continuous assistant's ongoing topic, ""
    // when it has none (or a new one is due) or the assistant starts a session
    // per request.
    public static string TopicNow(Manager m, Store store, Assistants assistants, string dir)
    {
        var a = assistants.All().FirstOrDefault(x => Json.Str(x["dir"]) == dir);
        if (a == null || !Json.Bool(a["enabled"]) || Json.Str(a["sessions"]) != "continuous") return "";
        return CurrentTopic(m, store, dir, a, DateTime.Now);
    }

    // TurnEnded marks a continuous assistant's topic for a new one once a
    // turn leaves its context past ContextLimit (assistant.go's
    // assistantTurnEnded).
    public const double ContextLimit = 0.6;

    public static void TurnEnded(Manager m, string id, string cwd, double used, double window)
    {
        if (window <= 0 || used / window < ContextLimit) return;
        foreach (var a in new Assistants(m.Store).All())
        {
            if (Json.Str(a["sessions"]) != "continuous") continue;
            var dir = Json.Str(a["dir"]);
            var path = Path.Combine(Agents.Home("assistants"), dir);
            if (!string.Equals(path.TrimEnd('\\'), cwd.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) continue;
            var st = TopicState(m.Store, dir);
            if (st.Current == id && !st.RotateNext)
            {
                st.RotateNext = true;
                SaveTopic(m.Store, dir, st);
            }
        }
    }

    // NewTopicFor starts a new topic for a continuous assistant now.
    public static string? NewTopicFor(Manager m, Store store, Assistants assistants, string dir)
    {
        var a = assistants.All().FirstOrDefault(x => Json.Str(x["dir"]) == dir);
        if (a == null) return "no such assistant: " + dir;
        if (Json.Str(a["sessions"]) != "continuous") return "every request to this assistant is a new topic already";
        var st = TopicState(store, dir);
        NewTopic(store, dir, st, ended => Ingest(m, dir, ended));
        return null;
    }

    // Open says which session to show for an assistant: its ongoing topic, or
    // none (the page then shows a new message for it), with the session it
    // continues from.
    public static JsonObject Open(Manager m, Store store, Assistants assistants, string dir)
    {
        var a = assistants.All().FirstOrDefault(x => Json.Str(x["dir"]) == dir);
        var o = new JsonObject { ["assistant"] = a?.DeepClone() };
        if (a != null && Json.Str(a["sessions"]) == "continuous")
        {
            var cur = CurrentTopic(m, store, dir, a, DateTime.Now);
            if (cur.Length > 0)
            {
                o["session"] = cur;
                return o;
            }
            var st = TopicState(store, dir);
            if (st.Previous.Count > 0) o["previous"] = st.Previous[^1];
        }
        o["fresh"] = true;
        return o;
    }

    // AssistantMessage gives an assistant a message: to its ongoing topic, or
    // as a new session (always, for a per-task assistant). It returns the
    // session and whether the message waits in its queue.
    public static (Session? session, bool queued, string? error) AssistantMessage(Manager m, Store store, Assistants assistants, string dir, string text, string tag = "")
    {
        var a = assistants.All().FirstOrDefault(x => Json.Str(x["dir"]) == dir);
        if (a == null) return (null, false, "no such assistant: " + dir);
        var agent = Json.Str(a["agent"]);
        if (agent.Length == 0) return (null, false, "the assistant names no agent");
        if (!Json.Bool(a["enabled"])) return (null, false, Json.Str(a["name"]) + " is turned off: turn it on from its menu in the sidebar");
        var continuous = Json.Str(a["sessions"]) == "continuous";
        if (continuous)
        {
            var cur = CurrentTopic(m, store, dir, a, DateTime.Now);
            if (cur.Length > 0)
            {
                var existing = m.Get(cur);
                if (existing != null)
                {
                    try
                    {
                        var res = m.Send(cur, text, null, true, false, tag: tag).GetAwaiter().GetResult();
                        return (existing, res.Queued, null);
                    }
                    catch (Exception ex)
                    {
                        return (existing, false, ex.Message);
                    }
                }
            }
        }
        var path = Path.Combine(Agents.Home("assistants"), dir);
        if (!Directory.Exists(path)) return (null, false, "the assistant's folder is missing: " + path);
        var title = text.Length > 60 ? text[..60] : text;
        Session s;
        try
        {
            s = m.Create(agent, path, title, "", null);
            _ = m.Send(s.ID, text, null, false, false, tag: tag);
        }
        catch (Exception ex)
        {
            return (null, false, ex.Message);
        }
        if (continuous)
        {
            var st = TopicState(store, dir);
            st.Current = s.ID;
            st.RotateNext = false;
            SaveTopic(store, dir, st);
        }
        return (s, false, null);
    }
}