using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// AgentRun is which program runs a session's engine and what its home is: the
// program and home chosen in Settings, else the client's environment, else the
// CLI's default (agents_setup.go). Every run of a CLI goes through it:
// engines, metadata probes, --help and --version checks, sign-in status.
internal sealed record AgentRun(string Binary, string? Env)
{
    // ArgumentList is the engine's command line and the record of what it was
    // started with, for the log: a fork and a resume differ only here.
    public string[] Args(Session s) => s.Agent switch
    {
        "codex" => ["app-server"],
        "agy" => ["acp", "--disable-telemetry"],
        _ => ClaudeArgs(s),
    };

    // ClaudeArgs is `claude -p` with stream-json both ways: the CLI's own
    // headless protocol, the same one the Go workbench drives (manager.go).
    private static string[] ClaudeArgs(Session s)
    {
        var args = new List<string>
        {
            "-p",
            "--input-format", "stream-json",
            "--output-format", "stream-json",
            "--verbose",
            "--include-partial-messages",
            "--permission-prompt-tool", "stdio",
            // The messages the client's own `awb` command sends to other
            // sessions, allowed without an approval (claudeMessageRules).
            "--allowedTools=Bash(awb reply *),Bash(awb ask *)",
        };
        args.AddRange(ClaudeTakes.Run("--include-hook-events", "--prompt-suggestions"));
        if (!string.IsNullOrEmpty(s.NativeID))
        {
            args.AddRange(["--resume", s.NativeID]);
        }
        else if (s.Fork != null)
        {
            args.AddRange(["--resume", s.Fork.From, "--fork-session", "--session-id", s.Fork.Session]);
            if (!string.IsNullOrEmpty(s.Title))
            {
                args.AddRange(["--name", s.Title]);
            }
        }
        else if (s.ExplicitName && !string.IsNullOrEmpty(s.Title))
        {
            args.AddRange(["--name", s.Title]);
        }
        return [.. args];
    }
}

// ClaudeTakes keeps the optional flags the claude binary lists in its help: a
// CLI exits on a flag it does not know, and these came in later versions
// (claudeTakes, manager.go). The answer is kept by the binary's size and
// modification time, so a version change is seen.
internal static class ClaudeTakes
{
    private static readonly object Mu = new();
    private static string key = "";
    private static string text = "";

    public static IEnumerable<string> Run(params string[] flags)
    {
        var binary = Proc.LookPath("claude");
        if (binary == null)
        {
            return [];
        }
        var info = new FileInfo(binary);
        if (!info.Exists)
        {
            return [];
        }
        var k = $"{binary}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        lock (Mu)
        {
            if (key != k)
            {
                key = k;
                text = Help(binary);
            }
        }
        var taken = new List<string>();
        foreach (var f in flags)
        {
            if (text.Contains(f, StringComparison.Ordinal))
            {
                taken.Add(f);
            }
        }
        return taken;
    }

    private static string Help(string binary)
    {
        try
        {
            var psi = new ProcessStartInfo(binary, "--help")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p == null)
            {
                return "";
            }
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            return output;
        }
        catch (Exception)
        {
            // A program that does not answer is given no optional flags.
            return "";
        }
    }
}

// Proc finds a CLI on PATH, preferring an extension Windows actually runs;
// npm installs a .cmd shim, which ProcessStartInfo cannot run directly, so
// the .cmd is wrapped (agents_setup.go does the same through exec.LookPath).
internal static class Proc
{
    private static readonly string[] Exts = [".exe", ".cmd", ".bat", ".ps1"];

    public static string? LookPath(string name)
    {
        if (Path.IsPathRooted(name) && File.Exists(name))
        {
            return name;
        }
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        var dirs = path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var ext in Exts)
        {
            foreach (var d in dirs)
            {
                var full = Path.Combine(d.Trim('"'), name + ext);
                if (File.Exists(full))
                {
                    return full;
                }
            }
        }
        return null;
    }

    // Version asks the CLI its version, once per binary until it changes
    // (about.go does the same, and caches by size and time).
    public static string Version(string binary)
    {
        try
        {
            var psi = new ProcessStartInfo(binary, "--version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p == null)
            {
                return "";
            }
            var line = p.StandardOutput.ReadLine() ?? "";
            p.WaitForExit(5000);
            return line.Trim();
        }
        catch (Exception)
        {
            return "";
        }
    }
}

// AgentDefaults is what Settings starts from: the program and home each agent
// is used with, and whether the user chose them.
internal sealed class AgentDefaults
{
    public string Program(string agent) => agent switch
    {
        "codex" => Environment.GetEnvironmentVariable("CODEX_HOME") ?? "",
        _ => Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") ?? "",
    };
}

// AgentsView is what the page's Settings → Agents shows: each program found,
// its version, its home and where that came from (about.go).
internal static class Agents
{
    public static JsonObject View()
    {
        var list = new JsonArray();
        foreach (var name in new[] { "claude", "codex", "agy" })
        {
            var path = Proc.LookPath(name) ?? "";
            var item = new JsonObject
            {
                ["name"] = name,
                ["path"] = path,
                ["version"] = path.Length == 0 ? "" : Proc.Version(path),
                ["source"] = path.Length == 0 ? "" : "path",
            };
            switch (name)
            {
                case "claude":
                    item["home"] = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") ?? Home(".claude");
                    item["homeSource"] = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } ? "chosen" : "default";
                    break;
                case "codex":
                    item["home"] = Environment.GetEnvironmentVariable("CODEX_HOME") ?? Home(".codex");
                    item["homeSource"] = Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } ? "chosen" : "default";
                    break;
                default:
                    item["home"] = Environment.GetEnvironmentVariable("AGY_HOME") ?? Home(Path.Combine(".gemini", "antigravity-cli"));
                    item["homeSource"] = Environment.GetEnvironmentVariable("AGY_HOME") is { Length: > 0 } ? "chosen" : "default";
                    break;
            }
            list.Add(item);
        }
        return new JsonObject { ["agents"] = list };
    }

    public static string Home(string rel) => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), rel);

    // RunFor is how this agent is started: its program and, when Settings
    // chose a home, that home in the environment (agents_setup.go runFor).
    public static AgentRun? RunFor(string agent)
    {
        var binary = Proc.LookPath(agent);
        if (binary == null)
        {
            return null;
        }
        return new AgentRun(binary, agent switch
        {
            "claude" => Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } c ? "CLAUDE_CONFIG_DIR=" + c : null,
            "codex" => Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } c ? "CODEX_HOME=" + c : null,
            _ => null,
        });
    }
}
