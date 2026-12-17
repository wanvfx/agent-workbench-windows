using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace AgentWorkbench;

// ToolModels reads a tool's own model roster when its CLI is the authority on
// it (CC Switch has no providers for it). OpenCode answers session/new with
// configOptions — the model list, the effort levels and the session modes —
// and that answer is what the composer should offer. Kept by the binary's size
// and time, asked in the background so a request never waits on it.
internal static class ToolModels
{
    private sealed record Options(List<(string Id, string Name)> Models, List<(string Id, string Name)> Efforts);

    private static readonly object Mu = new();
    private static readonly Dictionary<string, (string Key, Options Rows)> Cache = new();
    private static readonly HashSet<string> Probing = new();
    // When the roster was last asked. A tool that names its own models can
    // change them without its binary changing (OpenCode serves the list from
    // its service, and its free tier rotates), so the answer is only trusted
    // for a while and asked again after that.
    private static readonly Dictionary<string, DateTime> AskedAt = new();
    private static TimeSpan Ttl = TimeSpan.FromMinutes(60);

    // OnGained is told when a tool's roster arrives for the first time in this
    // run: the page read nothing while the probe was out, so it is asked to
    // read again (the server sets this to its capabilities notice).
    public static Action<string>? OnGained { get; set; }

    // Models is the roster for a tool that reads its own; empty for the rest.
    public static List<(string Id, string Name)> Models(string agent) => Rows(agent).Models;

    // Efforts is the effort levels the same answer listed.
    public static List<(string Id, string Name)> Efforts(string agent) => Rows(agent).Efforts;

    // SetTtl changes how long an answer is trusted; the page's own refresh
    // interval sets it, so the roster ages out as often as the rest.
    public static void SetTtl(int minutes)
    {
        lock (Mu)
        {
            Ttl = TimeSpan.FromMinutes(minutes <= 0 ? 60 : minutes);
        }
    }

    // Refresh asks every tool again now, returning whether the roster changed,
    // so the page can be told to read it again.
    public static bool Refresh()
    {
        bool changed = false;
        lock (Mu)
        {
            foreach (var agent in Cache.Keys.ToList())
            {
                var before = Cache[agent].Rows;
                Probing.Remove(Cache[agent].Key);
                AskedAt[agent] = DateTime.MinValue;
                var path = Proc.LookPath("opencode");
                if (path == null)
                {
                    continue;
                }
                var after = Ask(path);
                // An answer that named nothing is a failure, not an empty
                // roster: keep what was read before.
                if (after.Models.Count == 0 && after.Efforts.Count == 0)
                {
                    continue;
                }
                if (!Same(before, after))
                {
                    changed = true;
                }
                Cache[agent] = (KeyOf(agent, path), after);
                AskedAt[agent] = DateTime.UtcNow;
            }
        }
        return changed;
    }

    private static bool Same(Options a, Options b) =>
        a.Models.Count == b.Models.Count
        && a.Efforts.Count == b.Efforts.Count
        && a.Models.Select(m => m.Id).SequenceEqual(b.Models.Select(m => m.Id), StringComparer.Ordinal)
        && a.Efforts.Select(m => m.Id).SequenceEqual(b.Efforts.Select(m => m.Id), StringComparer.Ordinal);

    private static string KeyOf(string agent, string path)
    {
        try
        {
            var info = new FileInfo(path);
            return $"{agent}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        }
        catch (Exception)
        {
            return agent;
        }
    }

    private static Options Rows(string agent)
    {
        var empty = new Options([], []);
        if (agent != "opencode")
        {
            return empty;
        }
        var path = Proc.LookPath("opencode");
        if (path == null)
        {
            return empty;
        }
        var key = KeyOf(agent, path);
        var stale = false;
        var probeOut = false;
        lock (Mu)
        {
            if (Cache.TryGetValue(agent, out var hit))
            {
                var age = AskedAt.TryGetValue(agent, out var at) ? DateTime.UtcNow - at : TimeSpan.MaxValue;
                stale = age > Ttl;
                if (hit.Key == key && !stale)
                {
                    return hit.Rows;
                }
            }
            probeOut = !Probing.Add(key);
        }
        if (probeOut)
        {
            // A probe is already out. A request that arrives while it runs
            // would otherwise read nothing and paint empty pills, so it waits
            // a moment for the answer — a bounded one, since a slow CLI must
            // not hold the page. The wait is outside the lock, or the probe
            // could never write its answer.
            var until = DateTime.UtcNow.AddSeconds(8);
            while (DateTime.UtcNow < until)
            {
                System.Threading.Thread.Sleep(100);
                lock (Mu)
                {
                    if (Cache.TryGetValue(agent, out var ready) && ready.Rows.Models.Count > 0)
                    {
                        return ready.Rows;
                    }
                    if (!Probing.Contains(key))
                    {
                        break;
                    }
                }
            }
            lock (Mu)
            {
                return Cache.TryGetValue(agent, out var old) ? old.Rows : empty;
            }
        }
        _ = Task.Run(() =>
        {
            var rows = Ask(path);
            var gained = false;
            lock (Mu)
            {
                // A failed probe keeps the last answer: a tool that answered
                // before still has models, and the page would lose them.
                if (rows.Models.Count > 0 || rows.Efforts.Count > 0)
                {
                    var had = Cache.TryGetValue(agent, out var old) && old.Rows.Models.Count > 0;
                    Cache[agent] = (key, rows);
                    AskedAt[agent] = DateTime.UtcNow;
                    // A roster that just arrived is news: a page that asked
                    // while the probe was out was told nothing.
                    gained = !had;
                }
                Probing.Remove(key);
            }
            if (gained)
            {
                OnGained?.Invoke(agent);
            }
        });
        // Until the new answer arrives, the old one is what is shown.
        lock (Mu)
        {
            return Cache.TryGetValue(agent, out var known) ? known.Rows : empty;
        }
    }

    // Ask runs one `opencode acp` far enough to read its configOptions: the
    // handshake, then session/new, then the process is stopped.
    private static Options Ask(string path)
    {
        var models = new List<(string, string)>();
        var efforts = new List<(string, string)>();
        try
        {
            var psi = new ProcessStartInfo(path)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            psi.ArgumentList.Add("acp");
            using var p = Process.Start(psi);
            if (p == null)
            {
                return new Options(models, efforts);
            }
            p.StandardInput.WriteLine(new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = "init",
                ["method"] = "initialize",
                ["params"] = new JsonObject
                {
                    ["protocolVersion"] = 1,
                    ["clientInfo"] = new JsonObject { ["name"] = "agent-workbench", ["version"] = About.Version },
                    ["capabilities"] = new JsonObject(),
                },
            }.ToJsonString());
            p.StandardInput.Flush();
            // Wait for the initialize answer before asking for a session.
            var ready = false;
            var deadline = DateTime.UtcNow.AddSeconds(25);
            while (DateTime.UtcNow < deadline)
            {
                var line = p.StandardOutput.ReadLine();
                if (line == null)
                {
                    break;
                }
                if (line.Contains("\"id\":\"init\"", StringComparison.Ordinal))
                {
                    ready = true;
                    break;
                }
            }
            if (!ready)
            {
                Kill(p);
                return new Options(models, efforts);
            }
            p.StandardInput.WriteLine(new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = "session",
                ["method"] = "session/new",
                ["params"] = new JsonObject { ["cwd"] = Agents.Home(".opencode"), ["mcpServers"] = new JsonArray() },
            }.ToJsonString());
            p.StandardInput.Flush();
            deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                var line = p.StandardOutput.ReadLine();
                if (line == null)
                {
                    break;
                }
                if (Json.Parse(line) is not { } v || Json.Str(v["id"]) != "session")
                {
                    continue;
                }
                foreach (var c in Json.List(Json.Obj(v["result"])["configOptions"]))
                {
                    var o = Json.Obj(c);
                    var id = Json.Str(o["id"]);
                    var target = id switch
                    {
                        "model" => models,
                        "effort" => efforts,
                        _ => null,
                    };
                    if (target == null)
                    {
                        continue;
                    }
                    foreach (var opt in Json.List(o["options"]))
                    {
                        var value = Json.Str(Json.Obj(opt)["value"]);
                        var name = Json.Str(Json.Obj(opt)["name"]);
                        if (value.Length > 0)
                        {
                            target.Add((value, name.Length > 0 ? name : value));
                        }
                    }
                }
                break;
            }
            Kill(p);
        }
        catch (Exception)
        {
            // A CLI that does not answer leaves the roster empty.
        }
        return new Options(models, efforts);
    }

    private static void Kill(Process p)
    {
        try
        {
            if (!p.HasExited)
            {
                p.Kill(entireProcessTree: true);
            }
        }
        catch (Exception)
        {
            // Already gone.
        }
    }

    // Warm asks in the background at startup so the first page already has
    // the roster.
    public static void Warm()
    {
        _ = Rows("opencode");
    }
}
