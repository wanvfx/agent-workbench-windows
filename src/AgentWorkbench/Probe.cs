using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AgentWorkbench;

// Asking the agent's CLI what it offers (telemetry.go's probeMetadata): its
// models, permission choices, modes, defaults, commands and skills, or its
// usage quotas. The CLI is started for the question and stopped after it; the
// answer is kept for a while so the page's polling does not start a process
// every time.
internal static class Probe
{
    // How long an answer is kept before the CLI is asked again.
    internal static TimeSpan Ttl = TimeSpan.FromMinutes(5);
    // Quotas move slowly too, but a refresh asks at once.
    internal static TimeSpan UsageTtl = TimeSpan.FromMinutes(1);

    private sealed record Entry(JsonObject Value, DateTime At);
    private static readonly ConcurrentDictionary<string, Entry> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Entry> InitCache = new(StringComparer.OrdinalIgnoreCase);

    public static void Forget() { Cache.Clear(); InitCache.Clear(); }

    // Cached answers the probe for agent in cwd from the cache or by asking
    // the CLI; null when the CLI could not be asked (the caller then falls
    // back to what the static tables say).
    public static JsonObject? Cached(string agent, string cwd, bool usageOnly = false, bool refresh = false)
    {
        var key = agent + "\n" + cwd + "\n" + (usageOnly ? "usage" : "caps");
        if (!refresh && Cache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < (usageOnly ? UsageTtl : Ttl))
        {
            return hit.Value.DeepClone().AsObject();
        }
        var value = Ask(agent, cwd, usageOnly);
        if (value == null) return null;
        Cache[key] = new Entry(value, DateTime.UtcNow);
        return value.DeepClone().AsObject();
    }

    // Ask runs the probe once.
    public static JsonObject? Ask(string agent, string cwd, bool usageOnly = false)
    {
        if (agent is not ("codex" or "claude" or "agy")) return null;
        var run = Agents.RunFor(agent);
        if (run == null) return null;
        if (cwd.Length == 0 || !Directory.Exists(cwd)) cwd = Path.GetTempPath();
        try
        {
            return agent switch
            {
                "codex" => AskCodex(run, cwd, usageOnly),
                "claude" => AskClaude(run, cwd, usageOnly),
                _ => AskAgy(run, cwd, usageOnly),
            };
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

    private static JsonObject? AskCodex(AgentRun run, string cwd, bool usageOnly)
    {
        using var s = new Session(run.Binary, ["app-server"], cwd, run.Env);
        var init = Call(s, "initialize", new JsonObject
        {
            ["clientInfo"] = new JsonObject { ["name"] = "workbench_metadata", ["version"] = "0.1.0" },
            ["capabilities"] = new JsonObject { ["experimentalApi"] = true },
        });
        if (init == null) return null;
        var result = new JsonObject { ["updated"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") };
        if (usageOnly)
        {
            var usage = Call(s, "account/rateLimits/read", new JsonObject(), out var uerr);
            if (usage != null) result["usage"] = usage.DeepClone();
            else result["usageError"] = uerr ?? "the usage query failed";
            return result;
        }
        var models = Call(s, "model/list", new JsonObject { ["limit"] = 100 });
        var perms = Call(s, "permissionProfile/list", new JsonObject { ["cwd"] = cwd, ["limit"] = 100 });
        var modes = Call(s, "collaborationMode/list", new JsonObject());
        var modelList = models?["data"] as JsonArray ?? new JsonArray();
        result["models"] = modelList.DeepClone();
        result["permissions"] = perms?["data"]?.DeepClone() ?? new JsonArray();
        result["modes"] = modes?["data"]?.DeepClone() ?? new JsonArray();
        // Defaults come from the CLI's own config, skills from its skills list.
        var config = Call(s, "config/read", new JsonObject { ["cwd"] = cwd });
        result["defaults"] = CodexDefaults(config?["config"] as JsonObject, modelList);
        var listed = Call(s, "skills/list", new JsonObject { ["cwds"] = new JsonArray { cwd } });
        result["skills"] = CodexSkills(listed);
        result["commands"] = new JsonArray();
        return result;
    }

    // CodexDefaults: the model, effort and speed the CLI's config names, or
    // the default model's own defaults (options.go's codexDefaults).
    private static JsonObject CodexDefaults(JsonObject? config, JsonArray models)
    {
        var model = Json.Str(config?["model"]);
        var effort = Json.Str(config?["model_reasoning_effort"]);
        var speed = Json.Str(config?["service_tier"]);
        JsonObject? chosen = null;
        foreach (var raw in models)
        {
            if (raw is not JsonObject m) continue;
            var id = Json.Str(m["model"]);
            if (id.Length == 0) id = Json.Str(m["id"]);
            if ((model.Length > 0 && id == model) || (model.Length == 0 && Json.Bool(m["isDefault"])))
            {
                chosen = m;
                if (model.Length == 0) model = id;
                break;
            }
        }
        if (effort.Length == 0 && chosen != null) effort = Json.Str(chosen["defaultReasoningEffort"]);
        if (speed.Length == 0) speed = "default";
        return new JsonObject { ["model"] = model, ["effort"] = effort, ["speed"] = speed, ["mode"] = "default", ["permissions"] = ":workspace" };
    }

    // CodexSkills keeps the enabled skills from a skills/list result.
    private static JsonArray CodexSkills(JsonObject? listed)
    {
        var outList = new JsonArray();
        if (listed?["data"] is not JsonArray data) return outList;
        foreach (var entry in data)
        {
            if (entry?["skills"] is not JsonArray skills) continue;
            foreach (var raw in skills)
            {
                if (raw is not JsonObject sk) continue;
                if (sk["enabled"] is JsonValue ev && ev.TryGetValue<bool>(out var en) && !en) continue;
                var name = Json.Str(sk["name"]);
                if (name.Length == 0) continue;
                outList.Add(new JsonObject { ["name"] = name, ["description"] = Json.Str(sk["description"]), ["path"] = Json.Str(sk["path"]) });
            }
        }
        return outList;
    }

    private static JsonObject? AskClaude(AgentRun run, string cwd, bool usageOnly)
    {
        var args = new[]
        {
            "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
            "--strict-mcp-config", "--mcp-config", "{\"mcpServers\":{}}",
        };
        using var s = new Session(run.Binary, args, cwd, run.Env);
        var init = Control(s, "initialize", new JsonObject());
        if (init == null) return null;
        var result = new JsonObject { ["updated"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") };
        if (usageOnly)
        {
            var usage = Control(s, "get_usage", new JsonObject(), out var uerr);
            if (usage != null) result["usage"] = usage.DeepClone();
            else result["usageError"] = uerr ?? "the usage query failed";
            return result;
        }
        result["models"] = init["models"]?.DeepClone() ?? new JsonArray();
        result["commands"] = init["commands"]?.DeepClone() ?? new JsonArray();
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
        // Skills and terminal-only commands come from a session's init line.
        var initInfo = ClaudeInit(run, cwd);
        var skills = new JsonArray();
        if (initInfo != null)
        {
            foreach (var sk in initInfo["skills"] as JsonArray ?? new JsonArray()) skills.Add(new JsonObject { ["name"] = Json.Str(sk) });
            result["terminalCommands"] = initInfo["terminal"]?.DeepClone() ?? new JsonArray();
        }
        result["skills"] = skills;
        result["defaults"] = ClaudeDefaults(cwd);
        return result;
    }

    // ClaudeDefaults reads model, effort, fast mode and the default permission
    // mode from the CLI's settings files (options.go's claudeSettingsDefaults).
    private static JsonObject ClaudeDefaults(string cwd)
    {
        var model = "";
        var effort = "";
        var fast = false;
        var mode = "";
        var home = ClaudeHome();
        foreach (var path in new[]
        {
            Path.Combine(home, "settings.json"),
            Path.Combine(cwd, ".claude", "settings.json"),
            Path.Combine(cwd, ".claude", "settings.local.json"),
        })
        {
            try
            {
                if (!File.Exists(path)) continue;
                if (Json.Parse(File.ReadAllText(path)) is not { } v) continue;
                if (v["model"] is JsonValue mv && mv.TryGetValue<string>(out var ms)) model = ms;
                if (v["effortLevel"] is JsonValue ev && ev.TryGetValue<string>(out var es)) effort = es;
                if (v["fastMode"] is JsonValue fv && fv.TryGetValue<bool>(out var fb)) fast = fb;
                if (v["permissions"] is JsonObject po && po["defaultMode"] is JsonValue dmv && dmv.TryGetValue<string>(out var dms)) mode = dms;
            }
            catch (Exception)
            {
                // A settings file being written; the next probe reads it.
            }
        }
        if (model.Length == 0) model = "default";
        var (m, perm) = mode switch
        {
            "plan" => ("plan", "manual"),
            "" or "default" or "manual" => ("default", "manual"),
            _ => ("default", mode),
        };
        return new JsonObject { ["model"] = model, ["effort"] = effort, ["speed"] = fast ? "fast" : "standard", ["mode"] = m, ["permissions"] = perm };
    }

    private static string ClaudeHome()
    {
        var env = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        return !string.IsNullOrEmpty(env) ? env! : Agents.Home(".claude");
    }

    // ClaudeInit asks a session for its init line: the skills and the
    // terminal-only slash commands (telemetry.go's probeClaudeInit).
    private static JsonObject? ClaudeInit(AgentRun run, string cwd)
    {
        var key = run.Binary + "\n" + cwd;
        if (InitCache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < Ttl) return hit.Value;
        var args = new[]
        {
            "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
            "--no-session-persistence", "--strict-mcp-config", "--mcp-config", "{\"mcpServers\":{}}",
        };
        try
        {
            using var s = new Session(run.Binary, args, cwd, run.Env);
            s.Write(new JsonObject
            {
                ["type"] = "control_request",
                ["request_id"] = "init",
                ["request"] = new JsonObject { ["subtype"] = "initialize" },
            });
            s.Write(new JsonObject
            {
                ["type"] = "user",
                ["message"] = new JsonObject { ["role"] = "user", ["content"] = "/context" },
                ["parent_tool_use_id"] = null,
                ["session_id"] = "",
            });
            while (s.ReadLine() is { } line)
            {
                if (Json.Parse(line) is not { } v) continue;
                if (Json.Str(v["type"]) != "system" || Json.Str(v["subtype"]) != "init") continue;
                var info = new JsonObject
                {
                    ["skills"] = v["skills"]?.DeepClone() ?? new JsonArray(),
                    ["terminal"] = v["terminal_slash_commands"]?.DeepClone() ?? new JsonArray(),
                };
                InitCache[key] = new Entry(info, DateTime.UtcNow);
                return info;
            }
        }
        catch (Exception)
        {
            // No init line: no skills named.
        }
        return null;
    }

    // ---- agy ---------------------------------------------------------------

    private static readonly Regex Ansi = new(@"\x1b\[[0-9;?]*[ -/]*[@-~]", RegexOptions.Compiled);

    private static JsonObject? AskAgy(AgentRun run, string cwd, bool usageOnly)
    {
        var result = new JsonObject { ["updated"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") };
        if (usageOnly)
        {
            var (outText, uerr) = RunCapture(run, ["usage", "--json"], cwd, 20_000);
            if (uerr != null) { result["usageError"] = uerr; return result; }
            try
            {
                if (Json.Parse(outText) is { } env && env["command"]?["data"] is JsonObject data && data.Count > 0)
                {
                    result["usage"] = data.DeepClone();
                }
                else
                {
                    result["usageError"] = "agy usage returned no quota data";
                }
            }
            catch (Exception ex) { result["usageError"] = ex.Message; }
            return result;
        }
        var (modelsOut, merr) = RunCapture(run, ["models"], cwd, 20_000);
        JsonArray models;
        if (merr != null) { result["error"] = merr; models = new JsonArray(); }
        else models = ParseAgyModels(modelsOut);
        result["models"] = models;
        result["permissions"] = new JsonArray
        {
            new JsonObject { ["id"] = "manual", ["name"] = "Ask" },
            new JsonObject { ["id"] = "accept-edits", ["name"] = "Accept edits" },
            new JsonObject { ["id"] = "auto", ["name"] = "Auto" },
            new JsonObject { ["id"] = "full-access", ["name"] = "Full access" },
        };
        result["modes"] = new JsonArray
        {
            new JsonObject { ["mode"] = "default", ["name"] = "Execute" },
            new JsonObject { ["mode"] = "plan", ["name"] = "Plan" },
        };
        var defaults = AgyDefaults(cwd);
        if (Json.Str(defaults["model"]).Length == 0 && models.Count > 0) defaults["model"] = Json.Str(models[0]!["id"]);
        if (Json.Str(defaults["effort"]).Length == 0) defaults["effort"] = AgyDefaultEffort(models, Json.Str(defaults["model"]));
        result["defaults"] = defaults;
        result["commands"] = new JsonArray();
        result["skills"] = new JsonArray();
        return result;
    }

    // ParseAgyModels reads `agy models`: one line per model and effort, the
    // id first and the display name after it. A model's efforts are grouped
    // under its base id, and the first line is the CLI's default at its
    // default effort (agy_native.go's parseAgyModels).
    public static JsonArray ParseAgyModels(string raw)
    {
        var rank = new Dictionary<string, int> { ["low"] = 1, ["medium"] = 2, ["high"] = 3, ["xhigh"] = 4, ["max"] = 5 };
        var order = new List<string>();
        var byId = new Dictionary<string, (string name, HashSet<string> efforts)>(StringComparer.Ordinal);
        var defaultEffort = "";
        var clean = Ansi.Replace(raw, "");
        foreach (var rawLine in clean.Split('\n'))
        {
            var line = rawLine;
            var cr = line.LastIndexOf('\r');
            if (cr >= 0) line = line[(cr + 1)..];
            line = line.Trim();
            if (line.Length == 0 || line.StartsWith("Fetching", StringComparison.Ordinal)) continue;
            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 2) continue;
            var fullId = fields[0];
            var display = line[fullId.Length..].Trim();
            if (fullId.IndexOfAny([' ', '\t', ':']) >= 0 || !fullId.Contains('-')) continue;
            var (baseId, effort) = SplitModelEffort(fullId);
            if (effort.Length > 0)
            {
                foreach (var tag in new[] { " (Low)", " (Medium)", " (High)", " (XHigh)", " (Max)" })
                {
                    if (display.EndsWith(tag, StringComparison.Ordinal)) display = display[..^tag.Length];
                }
            }
            if (!byId.TryGetValue(baseId, out var entry))
            {
                entry = (display, new HashSet<string>(StringComparer.Ordinal));
                byId[baseId] = entry;
                order.Add(baseId);
                if (order.Count == 1) defaultEffort = effort;
            }
            if (effort.Length > 0) entry.efforts.Add(effort);
        }
        var outArr = new JsonArray();
        for (var i = 0; i < order.Count; i++)
        {
            var id = order[i];
            var e = byId[id];
            var m = new JsonObject { ["id"] = id, ["displayName"] = e.name, ["isDefault"] = i == 0 };
            if (i == 0 && defaultEffort.Length > 0) m["defaultReasoningEffort"] = defaultEffort;
            if (e.efforts.Count > 0)
            {
                var levels = new JsonArray();
                foreach (var lvl in e.efforts.OrderBy(l => rank.TryGetValue(l, out var r) ? r : 99)) levels.Add(lvl);
                m["supportedEffortLevels"] = levels;
            }
            outArr.Add(m);
        }
        return outArr;
    }

    public static (string model, string effort) SplitModelEffort(string modelId)
    {
        foreach (var suffix in new[] { "-xhigh", "-high", "-medium", "-low", "-max" })
        {
            if (modelId.EndsWith(suffix, StringComparison.Ordinal))
            {
                return (modelId[..^suffix.Length], suffix[1..]);
            }
        }
        return (modelId, "");
    }

    // AgyDefaultEffort: the CLI default (the first model's), when the chosen
    // model supports it.
    public static string AgyDefaultEffort(JsonArray models, string model)
    {
        if (models.Count == 0) return "";
        var effort = Json.Str(models[0]!["defaultReasoningEffort"]);
        if (effort.Length == 0) return "";
        foreach (var raw in models)
        {
            if (raw is not JsonObject m || Json.Str(m["id"]) != model) continue;
            if (m["supportedEffortLevels"] is JsonArray levels && levels.Any(l => Json.Str(l) == effort)) return effort;
            return "";
        }
        return "";
    }

    // AgyDefaults reads model, effort and mode from agy's settings files
    // (agy.go's agySettingsDefaults).
    private static JsonObject AgyDefaults(string cwd)
    {
        var model = "";
        var effort = "";
        var mode = "";
        var home = Environment.GetEnvironmentVariable("AGY_HOME");
        if (string.IsNullOrEmpty(home)) home = Agents.Home(Path.Combine(".gemini", "antigravity-cli"));
        foreach (var path in new[] { Path.Combine(home!, "settings.json"), Path.Combine(cwd, ".gemini", "settings.json") })
        {
            try
            {
                if (!File.Exists(path)) continue;
                if (Json.Parse(File.ReadAllText(path)) is not { } v) continue;
                var s = Json.Str(v["model"]); if (s.Length > 0) model = s;
                s = Json.Str(v["effort"]); if (s.Length > 0) effort = s; else { s = Json.Str(v["reasoningEffort"]); if (s.Length > 0) effort = s; }
                s = Json.Str(v["mode"]); if (s.Length > 0) mode = s; else { s = Json.Str(v["permissionMode"]); if (s.Length > 0) mode = s; }
            }
            catch (Exception)
            {
                // A settings file being written; the next probe reads it.
            }
        }
        if (model.Length > 0 && effort.Length == 0)
        {
            var (m, e) = SplitModelEffort(model);
            if (e.Length > 0) { model = m; effort = e; }
        }
        var (modeOut, perm) = mode switch
        {
            "plan" => ("plan", "manual"),
            "accept-edits" => ("default", "accept-edits"),
            "auto" => ("default", "auto"),
            "full-access" => ("default", "full-access"),
            _ => ("default", "manual"),
        };
        return new JsonObject { ["model"] = model, ["effort"] = effort, ["mode"] = modeOut, ["permissions"] = perm };
    }

    // RunCapture runs a CLI command to completion (or the timeout) and returns
    // its stdout, or why it failed.
    private static (string output, string? error) RunCapture(AgentRun run, string[] args, string cwd, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo(run.Binary)
            {
                WorkingDirectory = cwd,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            if (!string.IsNullOrEmpty(run.Env))
            {
                var eq = run.Env!.IndexOf('=');
                psi.Environment[run.Env[..eq]] = run.Env[(eq + 1)..];
            }
            psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
            using var p = Process.Start(psi)!;
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch (Exception) { }
                return ("", "the command timed out");
            }
            var output = outTask.GetAwaiter().GetResult();
            var err = errTask.GetAwaiter().GetResult().Trim();
            if (p.ExitCode != 0) return (output, err.Length > 0 ? err : $"exited with {p.ExitCode}");
            return (output, null);
        }
        catch (Exception ex)
        {
            return ("", ex.Message);
        }
    }

    // Call is one JSON-RPC request on the CLI's app-server connection.
    private static JsonObject? Call(Session s, string method, JsonObject @params) => Call(s, method, @params, out _);

    private static JsonObject? Call(Session s, string method, JsonObject @params, out string? error)
    {
        error = null;
        var id = Guid.NewGuid().ToString("N");
        s.Write(new JsonObject { ["id"] = id, ["method"] = method, ["params"] = @params });
        while (s.ReadLine() is { } line)
        {
            if (Json.Parse(line) is not { } v) continue;
            if (Json.Str(v["id"]) != id) continue;
            if (v["error"] != null)
            {
                error = v["error"] is JsonObject eo ? Json.Str(eo["message"]) : Json.Dump(v["error"]);
                return null;
            }
            return v["result"] as JsonObject ?? new JsonObject();
        }
        error = "the CLI did not answer in time";
        return null;
    }

    // Control is one control_request on Claude's stream-json connection.
    private static JsonObject? Control(Session s, string subtype, JsonObject @params) => Control(s, subtype, @params, out _);

    private static JsonObject? Control(Session s, string subtype, JsonObject @params, out string? error)
    {
        error = null;
        var id = Guid.NewGuid().ToString("N");
        var request = @params.DeepClone().AsObject();
        request["subtype"] = subtype;
        s.Write(new JsonObject { ["type"] = "control_request", ["request_id"] = id, ["request"] = request });
        while (s.ReadLine() is { } line)
        {
            if (Json.Parse(line) is not { } v) continue;
            if (v["response"] is not JsonObject r) continue;
            if (Json.Str(r["request_id"]) != id) continue;
            if (Json.Str(r["subtype"]) == "error")
            {
                error = r["error"] is JsonObject eo ? Json.Str(eo["message"]) : Json.Dump(r["error"]);
                return null;
            }
            return r["response"] as JsonObject ?? new JsonObject();
        }
        error = "the CLI did not answer in time";
        return null;
    }
}