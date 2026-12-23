using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace AgentWorkbench;

// Asking the agent's CLI what it offers (telemetry.go's probeMetadata): its
// models, permission choices, modes, commands and skills. The CLI is started
// for the question and stopped after it; the answer is kept for a while so
// the page's polling does not start a process every time.
internal static class Probe
{
    // How long an answer is kept before the CLI is asked again.
    internal static TimeSpan Ttl = TimeSpan.FromMinutes(5);

    private sealed record Entry(JsonObject Value, DateTime At);
    private static readonly ConcurrentDictionary<string, Entry> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static void Forget() => Cache.Clear();

    // Cached answers the probe for agent in cwd from the cache or by asking
    // the CLI; null when the CLI could not be asked (the caller then falls
    // back to what the static tables say).
    public static JsonObject? Cached(string agent, string cwd)
    {
        var key = agent + "\n" + cwd;
        if (Cache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < Ttl)
        {
            return hit.Value.DeepClone().AsObject();
        }
        var value = Ask(agent, cwd);
        if (value == null) return null;
        Cache[key] = new Entry(value, DateTime.UtcNow);
        return value.DeepClone().AsObject();
    }

    // Ask runs the probe once.
    public static JsonObject? Ask(string agent, string cwd)
    {
        if (agent is not ("codex" or "claude")) return null;
        var run = Agents.RunFor(agent);
        if (run == null) return null;
        if (cwd.Length == 0 || !Directory.Exists(cwd)) cwd = Path.GetTempPath();
        try
        {
            return agent == "codex" ? AskCodex(run, cwd) : AskClaude(run, cwd);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // The line-oriented conversation with the CLI: write one request, wait
    // for the answer with this id, up to the deadline.
    private sealed class Session : IDisposable
    {
        private readonly Process proc;
        private readonly BlockingCollection<string> lines = new();
        private readonly StreamWriter input;
        public readonly DateTime Deadline;

        public Session(string binary, string[] args, string cwd, string? env)
        {
            var psi = new ProcessStartInfo(binary)
            {
                WorkingDirectory = cwd,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                StandardInputEncoding = new UTF8Encoding(false),
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            if (!string.IsNullOrEmpty(env))
            {
                var eq = env!.IndexOf('=');
                psi.Environment[env[..eq]] = env[(eq + 1)..];
            }
            psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
            proc = new Process { StartInfo = psi };
            if (!proc.Start()) throw new IOException("could not start " + binary);
            input = proc.StandardInput;
            var err = proc.StandardError.BaseStream;
            _ = Task.Run(() => { try { err.CopyTo(Stream.Null); } catch (Exception) { } });
            var stdout = proc.StandardOutput;
            _ = Task.Run(() =>
            {
                try
                {
                    for (var l = stdout.ReadLine(); l != null; l = stdout.ReadLine())
                    {
                        if (l.Trim().Length > 0) lines.Add(l);
                    }
                }
                catch (Exception) { }
                finally { try { lines.CompleteAdding(); } catch (Exception) { } }
            });
            Deadline = DateTime.UtcNow.AddSeconds(20);
        }

        public void Write(JsonObject req)
        {
            input.WriteLine(Json.Dump(req));
            input.Flush();
        }

        // ReadLine waits for a line until the deadline.
        public string? ReadLine()
        {
            var left = Deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) return null;
            try { return lines.TryTake(out var l, left) ? l : null; }
            catch (Exception) { return null; }
        }

        public void Dispose()
        {
            try { input.Close(); } catch (Exception) { }
            try { if (!proc.HasExited) proc.Kill(true); } catch (Exception) { }
            try { proc.Dispose(); } catch (Exception) { }
            try { lines.Dispose(); } catch (Exception) { }
        }
    }

    private static JsonObject? AskCodex(AgentRun run, string cwd)
    {
        using var s = new Session(run.Binary, ["app-server"], cwd, run.Env);
        var init = Call(s, "initialize", new JsonObject
        {
            ["clientInfo"] = new JsonObject { ["name"] = "workbench_metadata", ["version"] = "0.1.0" },
            ["capabilities"] = new JsonObject { ["experimentalApi"] = true },
        });
        if (init == null) return null;
        var models = Call(s, "model/list", new JsonObject { ["limit"] = 100 });
        var perms = Call(s, "permissionProfile/list", new JsonObject { ["cwd"] = cwd, ["limit"] = 100 });
        var modes = Call(s, "collaborationMode/list", new JsonObject());
        var result = new JsonObject
        {
            ["models"] = models?["data"]?.DeepClone() ?? new JsonArray(),
            ["permissions"] = perms?["data"]?.DeepClone() ?? new JsonArray(),
            ["modes"] = modes?["data"]?.DeepClone() ?? new JsonArray(),
            ["skills"] = new JsonArray(),
            ["commands"] = new JsonArray(),
            ["defaults"] = new JsonObject(),
            ["updated"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
        };
        return result;
    }

    private static JsonObject? AskClaude(AgentRun run, string cwd)
    {
        var args = new[]
        {
            "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
            "--strict-mcp-config", "--mcp-config", "{\"mcpServers\":{}}",
        };
        using var s = new Session(run.Binary, args, cwd, run.Env);
        var init = Control(s, "initialize", new JsonObject());
        if (init == null) return null;
        var result = new JsonObject
        {
            ["models"] = init["models"]?.DeepClone() ?? new JsonArray(),
            ["commands"] = init["commands"]?.DeepClone() ?? new JsonArray(),
            ["skills"] = new JsonArray(),
            ["updated"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
        };
        // The permission choices and modes Claude takes are fixed by its own
        // protocol, not asked for (telemetry.go does the same).
        var permissions = new JsonArray();
        foreach (var p in new[] { "manual", "acceptEdits", "auto", "dontAsk", "bypassPermissions" })
        {
            permissions.Add(new JsonObject { ["id"] = p, ["name"] = p });
        }
        result["permissions"] = permissions;
        result["modes"] = new JsonArray
        {
            new JsonObject { ["mode"] = "default", ["name"] = "Execute" },
            new JsonObject { ["mode"] = "plan", ["name"] = "Plan" },
        };
        return result;
    }

    // Call is one JSON-RPC request on the CLI's app-server connection.
    private static JsonObject? Call(Session s, string method, JsonObject @params)
    {
        var id = Guid.NewGuid().ToString("N");
        s.Write(new JsonObject { ["id"] = id, ["method"] = method, ["params"] = @params });
        while (s.ReadLine() is { } line)
        {
            if (Json.Parse(line) is not { } v) continue;
            if (Json.Str(v["id"]) != id) continue;
            if (v["error"] != null) return null;
            return v["result"] as JsonObject ?? new JsonObject();
        }
        return null;
    }

    // Control is one control_request on Claude's stream-json connection.
    private static JsonObject? Control(Session s, string subtype, JsonObject @params)
    {
        var id = Guid.NewGuid().ToString("N");
        var request = @params.DeepClone().AsObject();
        request["subtype"] = subtype;
        s.Write(new JsonObject { ["type"] = "control_request", ["request_id"] = id, ["request"] = request });
        while (s.ReadLine() is { } line)
        {
            if (Json.Parse(line) is not { } v) continue;
            if (v["response"] is not JsonObject r) continue;
            if (Json.Str(r["request_id"]) != id) continue;
            if (Json.Str(r["subtype"]) == "error") return null;
            return r["response"] as JsonObject ?? new JsonObject();
        }
        return null;
    }
}