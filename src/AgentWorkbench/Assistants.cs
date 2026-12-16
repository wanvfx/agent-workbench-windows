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

    // The assistants this client knows. "main" (MOSS) is created the first
    // time it is asked for, so the page always has one to open.
    public List<JsonObject> All()
    {
        var list = new List<JsonObject>();
        foreach (var id in Ids())
        {
            if (Load(id) is { } a)
            {
                list.Add(a);
            }
        }
        if (list.Count == 0)
        {
            list.Add(Ensure("main"));
        }
        return list;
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
        var a = Ensure(dir);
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
