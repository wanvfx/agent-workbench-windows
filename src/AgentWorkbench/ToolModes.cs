using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace AgentWorkbench;

// ToolModes discovers what each CLI offers as a mode, from the tool itself
// rather than a list written here: Claude and CodeBuddy name an agent
// (--agent), CodeBuddy also a tool strategy (--tool-mode), Antigravity an
// execution mode (--mode). A CLI asked for a name it does not have answers
// with the ones it does, which is how the roster is read; the answer is kept
// by the binary's size and time so a new agent shows up after an update.
internal static class ToolModes
{
    private static readonly object Mu = new();
    private static readonly Dictionary<string, (string Key, List<(string Id, string Name)> Rows)> Cache = new();
    private static readonly HashSet<string> Probing = new();

    // Modes is one tool's roster, in the order the tool lists them. An unknown
    // roster is asked in the background and reads as empty until it answers,
    // so the capabilities request never waits on a CLI (as Proc.VersionCached).
    public static List<(string Id, string Name)> Modes(string agent)
    {
        var binary = agent switch
        {
            "claude" => "claude",
            "codebuddy" => "codebuddy",
            "agy" => "agy",
            _ => null,
        };
        if (binary == null)
        {
            return [];
        }
        var path = Proc.LookPath(binary);
        if (path == null)
        {
            return [];
        }
        string key;
        try
        {
            var info = new FileInfo(path);
            key = $"{agent}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        }
        catch (Exception)
        {
            return [];
        }
        lock (Mu)
        {
            if (Cache.TryGetValue(agent, out var hit) && hit.Key == key)
            {
                return hit.Rows;
            }
            if (!Probing.Add(key))
            {
                return [];
            }
        }
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            var rows = Discover(agent, path);
            lock (Mu)
            {
                Cache[agent] = (key, rows);
                Probing.Remove(key);
            }
        });
        return [];
    }

    // RunEnv is what a chosen mode needs in the engine's environment.
    // CodeBuddy gates its PTC and Minimal strategies behind a deployment flag;
    // picking one of them turns that flag on for this run.
    public static Dictionary<string, string>? RunEnv(string agent, Options options)
    {
        if (agent == "codebuddy" && options.Mode is "ptc" or "minimal")
        {
            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["CODEBUDDY_CODE_MODE_ENABLED"] = "1",
            };
        }
        // OpenCode takes its permissions from configuration, not from the ACP
        // session, so the chosen one rides in the inline config this process
        // starts with (its own OPENCODE_CONFIG_CONTENT, read before anything
        // else). Its "mode" (build/plan) is a session option, sent separately.
        if (agent == "opencode" && OpenCodePermission(options.Permissions) is { } permission)
        {
            var config = new JsonObject { ["permission"] = permission };
            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["OPENCODE_CONFIG_CONTENT"] = config.ToJsonString(),
            };
        }
        return null;
    }

    // OpenCodePermission is a permission choice in OpenCode's own words: one
    // action for every tool ("ask", "allow", "deny"), which its schema takes
    // as a single PermissionActionConfig. Null when nothing was chosen, so the
    // CLI keeps its configured default.
    public static JsonNode? OpenCodePermission(string permissions) => permissions switch
    {
        "allow" => "allow",
        "deny" => "deny",
        "ask" => "ask",
        _ => null,
    };

    // Warm asks every tool for its roster in the background at startup, so the
    // first page load already has them.
    public static void Warm()
    {
        foreach (var agent in new[] { "claude", "codebuddy", "agy" })
        {
            Modes(agent);
        }
    }

    private static List<(string Id, string Name)> Discover(string agent, string path)
    {
        return agent switch
        {
            // Both name an agent; asking for one that does not exist makes the
            // CLI print the ones that do.
            "claude" => FromAgentError(path, "Available agents:"),
            "codebuddy" => CodeBuddyModes(path),
            // agy's --mode choices are fixed by its own help; its --agent has
            // no custom agents unless the user made one.
            "agy" => FromHelpChoices(path, "--mode"),
            _ => [],
        };
    }

    // FromAgentError asks for an agent that cannot exist and reads the list
    // the CLI answers with ("Available agents: a, b, c").
    private static List<(string Id, string Name)> FromAgentError(string path, string marker)
    {
        var output = Run(path, ["-p", "hi", "--agent", "__awb_probe__"]);
        var at = output.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (at < 0)
        {
            return [];
        }
        var line = output[(at + marker.Length)..].Split('\n')[0];
        var rows = new List<(string, string)>();
        foreach (var raw in line.Split(','))
        {
            var id = raw.Trim().Trim('.', '"', '\'');
            if (id.Length == 0 || id.Contains(' ', StringComparison.Ordinal))
            {
                continue;
            }
            rows.Add((id, id));
        }
        return rows;
    }

    // CodeBuddyModes reads its --tool-mode choices from the error it gives for
    // an unknown one, and adds the agents it names the same way.
    private static List<(string Id, string Name)> CodeBuddyModes(string path)
    {
        var rows = new List<(string, string)>();
        var output = Run(path, ["-p", "hi", "--tool-mode", "__awb_probe__"]);
        var at = output.IndexOf("Allowed choices are", StringComparison.OrdinalIgnoreCase);
        if (at >= 0)
        {
            var line = output[(at + "Allowed choices are".Length)..].Split('\n')[0];
            foreach (var raw in line.Split(','))
            {
                var id = raw.Trim().Trim('.', '"', '\'');
                if (id.Length > 0 && !id.Contains(' ', StringComparison.Ordinal))
                {
                    rows.Add((id, ToolModeName(id)));
                }
            }
        }
        return rows;
    }

    // ToolModeName is what CodeBuddy's tool strategies are called; they mirror
    // DeepSeek Harness's presets of the same name.
    private static string ToolModeName(string id) => id switch
    {
        "cli" => "标准模式",
        "ptc" => "PTC 模式",
        "minimal" => "极简模式",
        "create" => "创造模式",
        _ => id,
    };

    // FromHelpChoices reads a flag's parenthesised choices out of --help
    // ("--mode  Set the agent execution mode (accept-edits, auto, plan)").
    private static List<(string Id, string Name)> FromHelpChoices(string path, string flag)
    {
        var help = Run(path, ["--help"]);
        foreach (var line in help.Split('\n'))
        {
            if (!line.Contains(flag, StringComparison.Ordinal))
            {
                continue;
            }
            var open = line.IndexOf('(');
            var close = line.IndexOf(')');
            if (open < 0 || close <= open)
            {
                continue;
            }
            var rows = new List<(string, string)>();
            foreach (var raw in line[(open + 1)..close].Split(','))
            {
                var id = raw.Trim();
                if (id.Length > 0 && !id.Contains(' ', StringComparison.Ordinal))
                {
                    rows.Add((id, id));
                }
            }
            if (rows.Count > 0)
            {
                return rows;
            }
        }
        return [];
    }

    // Run asks the CLI a question it answers quickly on stderr or stdout; a
    // probe that hangs is cut off, and its partial answer is still read.
    private static string Run(string path, string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(path)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in args)
            {
                psi.ArgumentList.Add(a);
            }
            using var p = Process.Start(psi);
            if (p == null)
            {
                return "";
            }
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(20_000))
            {
                try
                {
                    p.Kill(entireProcessTree: true);
                }
                catch (Exception)
                {
                    // Gone already.
                }
            }
            // The reads are awaited with a bound of their own: a killed child
            // may leave a pipe open in a grandchild, and waiting forever would
            // hold this pool thread. What arrived is still the answer.
            var both = Task.WhenAll(stdout, stderr);
            if (!both.Wait(5_000))
            {
                return (stdout.IsCompletedSuccessfully ? stdout.Result : "") + "\n" +
                       (stderr.IsCompletedSuccessfully ? stderr.Result : "");
            }
            return stdout.Result + "\n" + stderr.Result;
        }
        catch (Exception)
        {
            return "";
        }
    }
}
