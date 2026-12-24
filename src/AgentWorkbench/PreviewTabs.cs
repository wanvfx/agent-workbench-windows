using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// One opened target of a session's preview panel (preview_tabs.go).
internal sealed class PreviewTab
{
    public string Kind { get; set; } = "";
    public string Path { get; set; } = "";
    public string Target { get; set; } = "";
    public string Command { get; set; } = "";
    public int Port { get; set; }
    // The preview serving a service, while it runs.
    public string Preview { get; set; } = "";
    // terminal: the terminal shown, and its name ("Terminal 2").
    public string Terminal { get; set; } = "";
    public string Title { get; set; } = "";
    // Read only: a file's size and time (to tell it changed), a file gone, a
    // service's preview still running, an ended terminal's exit status.
    public string Stamp { get; set; } = "";
    public bool Missing { get; set; }
    public bool Running { get; set; }
    public int? Code { get; set; }

    public JsonObject ToJson()
    {
        var o = new JsonObject { ["kind"] = Kind };
        if (Path.Length > 0) o["path"] = Path;
        if (Target.Length > 0) o["target"] = Target;
        if (Command.Length > 0) o["command"] = Command;
        if (Port > 0) o["port"] = Port;
        if (Preview.Length > 0) o["preview"] = Preview;
        if (Terminal.Length > 0) o["terminal"] = Terminal;
        if (Title.Length > 0) o["title"] = Title;
        if (Stamp.Length > 0) o["stamp"] = Stamp;
        if (Missing) o["missing"] = true;
        if (Running) o["running"] = true;
        if (Code != null) o["code"] = Code.Value;
        return o;
    }

    public static PreviewTab FromJson(JsonObject o) => new()
    {
        Kind = Json.Str(o["kind"]),
        Path = Json.Str(o["path"]),
        Target = Json.Str(o["target"]),
        Command = Json.Str(o["command"]),
        Port = (int)Json.Num(o["port"]),
        Preview = Json.Str(o["preview"]),
        Terminal = Json.Str(o["terminal"]),
        Title = Json.Str(o["title"]),
    };
}

// A session's preview tabs: what its preview panel had open, so it can be
// found and opened again from any device. Only the targets are kept, the six
// most recently opened; a tab's content loads when it is shown and is gone
// when it is not. Terminal tabs are kept besides those six: a terminal lives
// until it is closed.
internal static class PreviewTabsStore
{
    public const int MaxTabs = 6;
    public const int MaxTerminalTabs = 16; // 2 * termPerSession (8)

    private static string SessionDir(Manager m, string id)
    {
        var s = m.Get(id);
        return s?.Cwd ?? "";
    }

    private static string FileStamp(FileInfo info) => info.Length.ToString() + ":" + info.LastWriteTimeUtc.Ticks.ToString();

    // Of reads a session's tabs, with what each now finds.
    public static JsonObject Of(Manager m, Terminals terminals, string id)
    {
        var raw = m.Store.PreviewTabsOf(id);
        var tabs = new List<PreviewTab>();
        var active = -1;
        if (raw != null && Json.Parse(raw) is { } o)
        {
            if (o["tabs"] is JsonArray arr) foreach (var t in arr) if (t is JsonObject to) tabs.Add(PreviewTab.FromJson(to));
            active = (int)Json.Num(o["active"]);
        }
        if (active < -1 || active >= tabs.Count) active = -1;
        var root = SessionDir(m, id);
        foreach (var t in tabs)
        {
            switch (t.Kind)
            {
                case "file":
                    {
                        var full = Path.IsPathRooted(t.Path) ? Path.GetFullPath(t.Path) : (root.Length > 0 ? Path.GetFullPath(Path.Combine(root, t.Path)) : "");
                        if (full.Length == 0 || !File.Exists(full))
                        {
                            t.Missing = true;
                            continue;
                        }
                        var info = new FileInfo(full);
                        if (!info.Exists)
                        {
                            t.Missing = true;
                            continue;
                        }
                        t.Stamp = FileStamp(info);
                        break;
                    }
                case "service":
                    if (t.Preview.Length > 0)
                    {
                        var p = Previews.Find(t.Preview);
                        if (p != null && p.Session == id) t.Running = true;
                    }
                    break;
                case "terminal":
                    {
                        var term = terminals.Find(t.Terminal);
                        if (term == null)
                        {
                            t.Missing = true;
                        }
                        else if (term.Exited)
                        {
                            t.Running = false;
                            t.Code = term.Code;
                        }
                        else t.Running = true;
                        break;
                    }
            }
        }
        return new JsonObject { ["tabs"] = new JsonArray([.. tabs.Select(x => (JsonNode)x.ToJson())]), ["active"] = active };
    }

    // Set saves a session's tabs after checking each target (preview_tabs.go's
    // SetPreviewTabs).
    public static (JsonObject? tabs, string? error) Set(Manager m, Terminals terminals, string id, JsonObject body)
    {
        var clean = new List<PreviewTab>();
        var others = 0;
        var terms = 0;
        if (body["tabs"] is JsonArray arr)
        {
            foreach (var node in arr)
            {
                if (node is not JsonObject o) continue;
                var t = PreviewTab.FromJson(o);
                t.Stamp = "";
                t.Missing = false;
                t.Running = false;
                t.Code = null;
                if (t.Kind == "terminal")
                {
                    if (++terms > MaxTerminalTabs) continue;
                }
                else if (++others > MaxTabs) continue;
                switch (t.Kind)
                {
                    case "terminal":
                        {
                            var ok = t.Terminal.Length == 48 && t.Terminal.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'));
                            // Windows terminals name themselves "t" + 32 hex.
                            var win = t.Terminal.Length == 33 && t.Terminal[0] == 't' && t.Terminal[1..].All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'));
                            if (!ok && !win) return (null, "a terminal tab names a terminal");
                            var title = t.Title.Length > 64 ? t.Title[..64] : t.Title;
                            clean.Add(new PreviewTab { Kind = "terminal", Terminal = t.Terminal, Title = title });
                            break;
                        }
                    case "file":
                        {
                            var p = t.Path.Replace('\\', '/').Trim();
                            while (p.Contains("//")) p = p.Replace("//", "/");
                            if (p.Length == 0 || p == "." || p.Length > 4096) return (null, "a file tab names a file");
                            clean.Add(new PreviewTab { Kind = "file", Path = p });
                            break;
                        }
                    case "service":
                        {
                            PreviewTab svc;
                            if (t.Command.Length > 0)
                            {
                                if (t.Command.Length > 4096 || t.Port < 1024 || t.Port > 65535)
                                {
                                    return (null, "a started service needs its command and a port between 1024 and 65535");
                                }
                                svc = new PreviewTab { Kind = "service", Command = t.Command, Port = t.Port, Preview = t.Preview };
                            }
                            else
                            {
                                if (!Uri.TryCreate(t.Target, UriKind.Absolute, out var u) || u.Scheme != "http" || u.UserInfo.Length > 0 || t.Target.Length > 2048)
                                {
                                    return (null, "a service tab names an http loopback URL");
                                }
                                if (!System.Net.IPAddress.TryParse(u.Host, out var ip) || !System.Net.IPAddress.IsLoopback(ip))
                                {
                                    return (null, "a service tab names an http loopback URL");
                                }
                                svc = new PreviewTab { Kind = "service", Target = t.Target, Preview = t.Preview };
                            }
                            if (svc.Preview.Length > 64) svc.Preview = "";
                            clean.Add(svc);
                            break;
                        }
                    default:
                        return (null, "a tab is a file, a service or a terminal");
                }
            }
        }
        var active = (int)Json.Num(body["active"]);
        if (active < -1 || active >= clean.Count) active = -1;
        var value = new JsonObject
        {
            ["tabs"] = new JsonArray([.. clean.Select(x => (JsonNode)x.ToJson())]),
            ["active"] = active,
        };
        m.Store.SetPreviewTabs(id, clean.Count == 0 ? null : value.ToJsonString());
        return (Of(m, terminals, id), null);
    }
}