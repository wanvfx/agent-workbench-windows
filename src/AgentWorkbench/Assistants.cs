using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
namespace AgentWorkbench;

// Assistants is the personal assistant this client keeps (MOSS): a small
// record stored in the workbench's own store, which the page reads over
// /api/assistants and edits with PATCH /api/assistants/{dir}. The Go
// workbench keeps each assistant as an assistant.toml in its own folder; this
// client keeps the same fields as JSON, so the page's shapes match.
internal sealed class Assistants
{
    private const string Prefix = "assistant.";

    private readonly Store store;

    public Assistants(Store store)
    {
        this.store = store;
    }

    // The assistants this client knows. "main" (MOSS) is always there and
    // first (assistant.go's sortAssistants: Moss, then the rest by name);
    // the other records follow.
    public List<JsonObject> All()
    {
        var list = new List<JsonObject> { Ensure("main") };
        var seen = new HashSet<string>(StringComparer.Ordinal) { "main" };
        foreach (var id in Ids())
        {
            if (!seen.Add(id)) continue;
            if (Load(id) is { } a)
            {
                list.Add(a);
            }
        }
        return list;
    }

    // New adds an assistant (assistant.go's NewAssistant): a name, a folder
    // (the name's slug when none is given), an agent and how its sessions
    // are kept. A folder that is already there is refused, and so is a name
    // another assistant already has: Moss is Moss, and a second one would
    // only be a puzzle on the page.
    public (JsonObject? created, string? error) New(string name, string dir, string agent, string sessions)
    {
        name = name.Trim();
        if (name.Length == 0 || name.Length > 60 || name.Contains('\n') || name.Contains('\r'))
        {
            return (null, "name it: one line, at most 60 characters");
        }
        dir = dir.Trim();
        if (dir.Length == 0) dir = Slug(name);
        if (!System.Text.RegularExpressions.Regex.IsMatch(dir, "^[a-z0-9][a-z0-9._-]{0,62}$") || dir == "shared")
        {
            return (null, "folder: lowercase letters, digits, - . _ (not \"shared\")");
        }
        if (agent.Length == 0 || Registry.Find(agent) == null)
        {
            return (null, "agent must be one of the installed tools");
        }
        if (sessions != "per-task" && sessions != "continuous")
        {
            return (null, "sessions: per-task or continuous");
        }
        if (Load(dir) != null)
        {
            return (null, dir + " already exists");
        }
        foreach (var other in All())
        {
            if (string.Equals(Json.Str(other["name"]), name, StringComparison.OrdinalIgnoreCase))
            {
                return (null, $"there is already an assistant called {name}");
            }
        }
        var fresh = new JsonObject
        {
            ["dir"] = dir,
            ["name"] = name,
            ["agent"] = agent,
            ["sessions"] = sessions,
            ["memory"] = "state",
            ["enabled"] = true,
            ["ready"] = false,
            ["icon"] = "moss",
            ["iconVersion"] = 0,
            ["options"] = new JsonObject(),
        };
        // The assistant's folder: where its sessions work (assistant.go's
        // NewAssistant creates it).
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(Agents.Home("assistants"), dir));
        }
        catch (Exception)
        {
            // Without the folder the assistant's messages say so.
        }
        Save(dir, fresh);
        return (fresh, null);
    }

    // Slug is a folder name for an assistant's name, as the page's folderFor
    // makes one: lowercase letters and digits, the rest a dash.
    public static string Slug(string name)
    {
        var s = name.Trim().ToLowerInvariant();
        var sb = new System.Text.StringBuilder();
        foreach (var ch in s)
        {
            if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9')) sb.Append(ch);
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        return sb.ToString().Trim('-');
    }

    // Ensure reads one assistant, creating MOSS's first record when it is
    // missing (an install that never set one up).
    public JsonObject Ensure(string dir)
    {
        if (Load(dir) is { } found)
        {
            return found;
        }
        var fresh = new JsonObject
        {
            ["dir"] = dir,
            ["name"] = dir == "main" ? "Moss" : dir,
            ["agent"] = "",
            ["sessions"] = "per-task",
            ["memory"] = "state",
            ["enabled"] = true,
            ["ready"] = false,
            ["icon"] = "moss",
            ["iconVersion"] = 0,
            ["options"] = new JsonObject(),
        };
        Save(dir, fresh);
        return fresh;
    }

    // Patch merges the fields the page sent into one assistant: a field left
    // out keeps its value, and options merge per tool so saving one tool's
    // settings does not drop another's.
    public JsonObject? Patch(string dir, JsonObject change)
    {
        // Only an assistant that is there is changed: a PATCH to a name no
        // record has used to invent one (Moss's second face in the store),
        // which is not what an edit is.
        var a = dir == "main" ? Ensure(dir) : Load(dir);
        if (a == null) return null;
        var was = Json.Str(a["sessions"]);
        foreach (var kv in change)
        {
            if (kv.Key == "options" && kv.Value is JsonObject incoming)
            {
                var opts = a["options"] as JsonObject ?? new JsonObject();
                foreach (var one in incoming)
                {
                    opts[one.Key] = one.Value?.DeepClone();
                }
                a["options"] = opts;
                continue;
            }
            a[kv.Key] = kv.Value?.DeepClone();
        }
        Save(dir, a);
        // Switched to one ongoing conversation: whatever topic there was is
        // over (assistant.go's UpdateAssistant: switched && continuous).
        if (was != "continuous" && Json.Str(a["sessions"]) == "continuous")
        {
            AssistantTopics.NewTopic(store, dir, AssistantTopics.TopicState(store, dir), null);
        }
        return a;
    }

    // Remove drops an assistant this client keeps: its record and its place in
    // the id list, or the list would keep naming something no longer there.
    public void Remove(string dir)
    {
        store.Set(Prefix + dir, "");
        var ids = Ids().Where(x => !string.Equals(x, dir, StringComparison.Ordinal)).ToList();
        store.Set("assistants.ids", new JsonArray([.. ids.Select(x => (JsonNode)JsonValue.Create(x))]).ToJsonString());
    }

    private List<string> Ids()
    {
        var raw = store.Get("assistants.ids");
        if (string.IsNullOrEmpty(raw))
        {
            return [];
        }
        try
        {
            if (JsonNode.Parse(raw) is not JsonArray arr)
            {
                return [];
            }
            return [.. arr.Select(x => Json.Str(x)).Where(x => x.Length > 0)];
        }
        catch (Exception)
        {
            return [];
        }
    }

    private void Remember(string dir)
    {
        var ids = Ids();
        if (ids.Contains(dir))
        {
            return;
        }
        ids.Add(dir);
        store.Set("assistants.ids", new JsonArray([.. ids.Select(x => (JsonNode)JsonValue.Create(x))]).ToJsonString());
    }

    private JsonObject? Load(string dir)
    {
        var raw = store.Get(Prefix + dir);
        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }
        try
        {
            return Json.Parse(raw) as JsonObject;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void Save(string dir, JsonObject a)
    {
        Remember(dir);
        store.Set(Prefix + dir, a.ToJsonString());
    }
}
