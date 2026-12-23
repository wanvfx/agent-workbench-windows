using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// Side chats are short questions asked beside the main conversation, without
// interrupting it (side.go). This client keeps each one as a session of its
// own, started with the parent's agent and folder, marked as a side chat so it
// never shows up in the sidebar.
//
// The link to the parent and the lifecycle live in settings rather than in the
// sessions table: the session row is the engine's, and it moves from a token id
// to the native id once the CLI names it.
internal static class SideChats
{
    public const string ParentPrefix = "side.parent.";
    public const string CreatedPrefix = "side.created.";
    public const string ClosedPrefix = "side.closed.";

    public static string ParentKey(string id) => ParentPrefix + id;
    public static string CreatedKey(string id) => CreatedPrefix + id;
    public static string ClosedKey(string id) => ClosedPrefix + id;

    // IsSide tells whether a session id belongs to a side chat: the settings
    // keep the parent under the id the session has now.
    public static bool IsSide(Store store, string id) =>
        id.Length > 0 && store.Get(ParentKey(id)) != null;

    // Moved follows a side chat whose session id the CLI just named: the link
    // moves with the session, or the side chat would lose its parent.
    public static void Moved(Store store, string from, string to)
    {
        if (from.Length == 0 || to.Length == 0 || from == to) return;
        var parent = store.Get(ParentKey(from));
        if (parent == null) return;
        store.Set(ParentKey(to), parent);
        var created = store.Get(CreatedKey(from));
        if (created != null) store.Set(CreatedKey(to), created);
        if (store.Get(ClosedKey(from)) != null) store.Set(ClosedKey(to), "1");
        store.Unset(ParentKey(from));
        store.Unset(CreatedKey(from));
        store.Unset(ClosedKey(from));
    }

    // List returns the side chats of one parent, newest first.
    public static List<JsonObject> List(Manager m, string parent)
    {
        var outList = new List<JsonObject>();
        foreach (var (key, value) in m.Store.SettingsWithPrefix(ParentPrefix))
        {
            if (value != parent) continue;
            var id = key[ParentPrefix.Length..];
            if (View(m, id) is { } sc) outList.Add(sc);
        }
        outList.Sort((a, b) => string.CompareOrdinal(Json.Str(b["created"]), Json.Str(a["created"])));
        return outList;
    }

    // Json is the SideChat shape the page reads (SidePanel.tsx): id, parent,
    // agent, status, created, and while running since/phase, plus error.
    public static JsonObject? View(Manager m, string id)
    {
        var parent = m.Store.Get(ParentKey(id));
        if (parent == null) return null;
        var s = m.Get(id);
        var agent = s?.Agent ?? "";
        if (agent.Length == 0)
        {
            // The session row is gone (a CLI record removed elsewhere): the id
            // still names its agent (agent:native).
            var cut = id.IndexOf(':');
            agent = cut > 0 ? id[..cut] : "";
        }
        var status = StatusOf(m, id, s);
        var o = new JsonObject
        {
            ["id"] = id,
            ["parent"] = parent,
            ["agent"] = agent,
            ["status"] = status,
            ["created"] = m.Store.Get(CreatedKey(id)) ?? s?.Updated ?? "",
        };
        if (status == "running")
        {
            o["since"] = s?.Updated ?? "";
            o["phase"] = "answering";
        }
        if (status == "closed" || status == "interrupted")
        {
            o["error"] = m.Store.Get("side.error." + id) ?? "";
            if (Json.Str(o["error"]).Length == 0) o.Remove("error");
        }
        return o;
    }

    // StatusOf maps the session's own status to the side chat's: idle, running,
    // closing, closed, interrupted, cleanup_failed.
    public static string StatusOf(Manager m, string id, Session? s)
    {
        if (m.Store.Get(ClosedKey(id)) != null) return "closed";
        if (s == null) return "closed";
        return s.Status switch
        {
            "running" or "starting" or "waiting" or "stopping" => "running",
            _ => "idle",
        };
    }

    // Open creates (or returns the active) side chat of a parent.
    public static (JsonObject? chat, string? error) Open(Manager m, string parent)
    {
        var p = m.Get(parent);
        if (p == null) return (null, "no such session: " + parent);
        // At most one active side chat per parent: the panel shows it.
        foreach (var (key, value) in m.Store.SettingsWithPrefix(ParentPrefix))
        {
            if (value != parent) continue;
            var existing = key[ParentPrefix.Length..];
            if (StatusOf(m, existing, m.Get(existing)) is "idle" or "running")
            {
                return (View(m, existing), null);
            }
        }
        var title = p.Title.Length > 0 ? "Side: " + p.Title : "Side chat";
        var s = m.Create(p.Agent, p.Cwd, title, "", null);
        s.Origin = "side";
        m.Store.Save(s);
        m.Store.Set(ParentKey(s.ID), parent);
        m.Store.Set(CreatedKey(s.ID), DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"));
        return (View(m, s.ID), null);
    }

    // Close stops the engine and marks the chat closed; its record stays.
    public static bool Close(Manager m, string id, bool confirmed)
    {
        if (!IsSide(m.Store, id)) return false;
        try { m.Stop(id); } catch (Exception) { }
        m.Store.Set(ClosedKey(id), "1");
        m.Store.Unset("side.error." + id);
        return true;
    }

    // Send asks a question in the side chat: the session's own Send starts the
    // engine when it is asleep and puts the message in the transcript.
    public static async System.Threading.Tasks.Task<(bool ok, string? error)> Send(Manager m, string id, string text, string requestId)
    {
        if (!IsSide(m.Store, id)) return (false, "no such side chat: " + id);
        if (m.Store.Get(ClosedKey(id)) != null) return (false, "this side chat is closed");
        if (text.Trim().Length == 0) return (false, "the question is empty");
        try
        {
            await m.Send(id, text, null, false, false).ConfigureAwait(false);
            return (true, null);
        }
        catch (Exception ex)
        {
            m.Store.Set("side.error." + id, ex.Message);
            return (false, ex.Message);
        }
    }

    // Pending lists what the side chat's engine waits on (approvals), as the
    // page's live answer reads it.
    public static JsonArray Pending(Manager m, string id)
    {
        var list = new JsonArray();
        foreach (var p in m.PendingOf(id))
        {
            list.Add(p);
        }
        return list;
    }
}