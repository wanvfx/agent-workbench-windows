using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace AgentWorkbench;

// AgentRun is which program runs a session's engine and what its home is: the
// program and home chosen in Settings, else the client's environment, else the
// CLI's default (agents_setup.go). Every run of a CLI goes through it:
// engines, metadata probes, --help and --version checks, sign-in status.
internal sealed record AgentRun(string Binary, string? Env)
{
    // ArgumentList is the engine's command line and the record of what it was
    // started with, for the log: a fork and a resume differ only here.
    public string[] Args(Session s, Options? options = null) => s.Agent switch
    {
        "codex" => ["app-server"],
        // agy takes its execution mode on the command line (--mode).
        "agy" => AgyArgs(options),
        // OpenCode's ACP server: one long-lived process per session, like agy.
        "opencode" => ["acp", "--print-logs"],
        "codebuddy" => ClaudeArgs(s, "codebuddy", options),
        _ => ClaudeArgs(s, "claude", options),
    };

    private static string[] AgyArgs(Options? options)
    {
        var args = new List<string> { "acp", "--disable-telemetry" };
        var mode = options?.Mode ?? "";
        if (mode.Length > 0)
        {
            args.AddRange(["--mode", mode]);
        }
        return [.. args];
    }

    // ClaudeArgs is `claude -p` with stream-json both ways: the CLI's own
    // headless protocol, the same one the Go workbench drives (manager.go).
    // A tool that speaks the same protocol but not every flag (CodeBuddy has
    // no --permission-prompt-tool) passes its binary name and gets only what
    // its own --help lists.
    private static string[] ClaudeArgs(Session s, string binary = "claude", Options? options = null)
    {
        var isCodebuddy = binary == "codebuddy";
        var args = new List<string>
        {
            "-p",
            "--input-format", "stream-json",
            "--output-format", "stream-json",
            "--verbose",
            "--include-partial-messages",
        };
        if (!isCodebuddy)
        {
            args.AddRange(["--permission-prompt-tool", "stdio"]);
        }
        // The chosen mode: CodeBuddy names a tool strategy (--tool-mode),
        // Claude an agent (--agent). Both take the id its own roster lists.
        var mode = options?.Mode ?? "";
        if (mode.Length > 0)
        {
            args.AddRange(isCodebuddy ? ["--tool-mode", mode] : ["--agent", mode]);
        }
        // The messages the client's own `awb` command sends to other
        // sessions, allowed without an approval (claudeMessageRules).
        args.Add("--allowedTools=Bash(awb reply *),Bash(awb ask *)");
        args.AddRange(ClaudeTakes.Run(binary, "--include-hook-events", "--prompt-suggestions"));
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

// AgentSpec is one entry of the tool registry: a CLI this client can find on
// the machine and how it is identified. Protocol and native-record support
// live elsewhere (Protocols.cs, Native.cs); an entry here is just discovery.
internal sealed record AgentSpec(
    string Id,          // the page's agent id, the key of agents/setup
    string Name,        // display name shown in the picker and Settings
    string Binary,      // the executable's name on PATH (claude, codex, ...)
    string HomeEnv,     // the environment variable that moves home; "" = none
    string DefaultHome  // home folder relative to the user profile ("~/.claude")
);

// Registry is the tool registry (multi-tool plan §5.1): the three engines this
// client drives, then the other installed CLIs it can detect and configure.
// View() walks this list, so a new tool is one line here instead of a switch
// branch in every file.
internal static class Registry
{
    public static readonly AgentSpec[] All =
    [
        new("claude", "Claude Code", "claude", "CLAUDE_CONFIG_DIR", ".claude"),
        new("codex", "Codex", "codex", "CODEX_HOME", ".codex"),
        new("agy", "Antigravity", "agy", "AGY_HOME", Path.Combine(".gemini", "antigravity-cli")),
        new("gemini", "Gemini CLI", "gemini", "", ".gemini"),
        new("opencode", "OpenCode", "opencode", "", ".opencode"),
        new("kimi", "Kimi Code", "kimi", "", ".kimi-code"),
        new("grok", "Grok Build", "grok", "", ".grok"),
        new("codebuddy", "CodeBuddy CLI", "codebuddy", "", ".codebuddy"),
        new("copilot", "GitHub Copilot CLI", "copilot", "", ".copilot"),
        new("mcode", "MiniMax Code", "mcode", "", ".minimax-code"),
        new("omp", "Oh My Pi", "omp", "", ".omp"),
        new("pi", "Pi", "pi", "", ".pi"),
        new("hermes", "Hermes Agent", "hermes", "", ".hermes"),
        new("dsh", "DeepSeek", "dsh", "", ".dsh"),
        new("openclaw", "OpenClaw", "openclaw", "", ".openclaw"),
        new("qoder", "Qoder CLI", "qoder", "", ".qoder"),
        new("zcode", "ZCode", "zcode", "", ".zcode"),
        new("workbuddy", "WorkBuddy", "workbuddy", "", ".workbuddy"),
    ];

    public static AgentSpec? Find(string id) => Array.Find(All, s => s.Id == id);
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

    public static IEnumerable<string> Run(string binary, params string[] flags)
    {
        var path = Proc.LookPath(binary);
        if (path == null)
        {
            return [];
        }
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            return [];
        }
        var k = $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        lock (Mu)
        {
            if (key != k)
            {
                key = k;
                text = Help(path);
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

    // LookPath finds a CLI by name: on PATH, then in the folders a tool
    // installs into without adding itself there (npm's global bin, the
    // per-user Programs folder, the user profile's own bin folders). A tool
    // found this way still counts as installed.
    public static string? LookPath(string name)
    {
        if (Path.IsPathRooted(name) && File.Exists(name))
        {
            return name;
        }
        var dirs = new List<string>();
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        dirs.AddRange(path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        dirs.AddRange(KnownBinDirs());
        foreach (var ext in Exts)
        {
            foreach (var d in dirs)
            {
                var full = Path.Combine(d.Trim('"'), name + ext);
                try
                {
                    if (File.Exists(full))
                    {
                        return full;
                    }
                }
                catch (Exception)
                {
                    // A malformed entry on PATH is skipped.
                }
            }
        }
        return null;
    }

    // KnownBinDirs are the places CLIs land without setting PATH: npm's
    // global prefix, LocalAppData\Programs (Electron apps), and the user
    // profile's own .local/bin and bin.
    private static List<string> KnownBinDirs()
    {
        var appData = Environment.GetEnvironmentVariable("APPDATA");
        var localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var list = new List<string>();
        void Add(string? dir)
        {
            if (!string.IsNullOrEmpty(dir))
            {
                list.Add(dir);
            }
        }
        Add(appData == null ? null : Path.Combine(appData, "npm"));
        Add(localAppData == null ? null : Path.Combine(localAppData, "Programs"));
        Add(localAppData == null ? null : Path.Combine(localAppData, "pnpm"));
        Add(Path.Combine(profile, ".local", "bin"));
        Add(Path.Combine(profile, "bin"));
        Add(Path.Combine(profile, ".bun", "bin"));
        var profileDirs = new List<string>();
        try
        {
            profileDirs.AddRange(Directory.EnumerateDirectories(profile));
        }
        catch (Exception)
        {
            // A profile that cannot be listed contributes nothing.
        }
        // ~/.<tool>/bin and ~/<tool>/bin, which self-updating CLIs use.
        foreach (var d in profileDirs)
        {
            Add(Path.Combine(d, "bin"));
        }
        return list;
    }

    // Version asks the CLI its version, once per binary until it changes
    // (about.go does the same, and caches by size and time). The cache also
    // keeps an empty answer, so a CLI that prints nothing (or hangs) is not
    // probed again on every page load.
    private static readonly object VersionMu = new();
    private static readonly Dictionary<string, string> Versions = new();
    private static readonly HashSet<string> Probing = new();

    // VersionCached reads the version without waiting for a probe: an unknown
    // binary is asked in the background and reads as "" until it answers, so
    // the agents/setup request never blocks on a slow CLI.
    public static string VersionCached(string binary)
    {
        string key;
        try
        {
            var info = new FileInfo(binary);
            if (!info.Exists)
            {
                return "";
            }
            key = $"{binary}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        }
        catch (Exception)
        {
            return "";
        }
        lock (VersionMu)
        {
            if (Versions.TryGetValue(key, out var cached))
            {
                return cached;
            }
            if (!Probing.Add(key))
            {
                return "";
            }
        }
        _ = Task.Run(() =>
        {
            Version(binary);
            lock (VersionMu)
            {
                Probing.Remove(key);
            }
        });
        return "";
    }

    // WarmVersions probes every installed CLI in the background at startup, so
    // the first page load already has versions cached.
    public static void WarmVersions()
    {
        foreach (var spec in Registry.All)
        {
            var path = spec.Id == "dsh" && DshCli.BinJs is { } dshBin ? dshBin : LookPath(spec.Binary);
            if (path != null)
            {
                Version(path);
            }
        }
    }

    public static string Version(string binary)
    {
        string key;
        try
        {
            var info = new FileInfo(binary);
            if (!info.Exists)
            {
                return "";
            }
            key = $"{binary}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        }
        catch (Exception)
        {
            return "";
        }
        lock (VersionMu)
        {
            if (Versions.TryGetValue(key, out var cached))
            {
                return cached;
            }
        }
        var line = "";
        try
        {
            // A .js CLI (DeepSeek Harness's bin.js) runs under node.
            var isScript = binary.EndsWith(".js", StringComparison.OrdinalIgnoreCase);
            var node = isScript ? LookPath("node") : null;
            if (isScript && node == null)
            {
                return "";
            }
            var psi = new ProcessStartInfo(isScript ? node! : binary)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            if (isScript)
            {
                psi.ArgumentList.Add(binary);
            }
            psi.ArgumentList.Add("--version");
            using var p = Process.Start(psi);
            if (p != null)
            {
                line = (p.StandardOutput.ReadLine() ?? "").Trim();
                p.WaitForExit(5000);
            }
        }
        catch (Exception)
        {
            // A CLI that does not answer is left empty, like Help() above.
        }
        lock (VersionMu)
        {
            Versions[key] = line;
        }
        return line;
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

// AgentsView is what the page's Settings → Agents shows: a record keyed by
// agent, each with its program and its home and where each came from. The
// shape is the page's own (web/src/lib/agents.ts reads view[id].program.value),
// which is the shape upstream's agentView has; a list here would be read as
// undefined and take the whole page down, which is what happened before this
// was written to match.
internal static class Agents
{
    // Set by the server: how Settings-stored program and home are read
    // (agents.program.<name>, agents.home.<name>).
    public static Func<string, string?>? Setting { get; set; }

    public static JsonObject View()
    {
        var view = new JsonObject();
        foreach (var spec in Registry.All)
        {
            view[spec.Id] = One(spec,
                Setting?.Invoke("agents.program." + spec.Id) ?? "",
                Setting?.Invoke("agents.home." + spec.Id) ?? "");
        }
        return view;
    }

    // One is the view of a single agent with the given program and home: the
    // saved ones for View, or the typed ones for the check endpoint.
    public static JsonObject One(string name, string chosenProgram, string chosenHome)
        => One(Registry.Find(name) ?? new AgentSpec(name, name, name, "", ""), chosenProgram, chosenHome);

    public static JsonObject One(AgentSpec spec, string chosenProgram, string chosenHome)
    {
        var name = spec.Id;
        var path = chosenProgram.Length > 0 ? chosenProgram : (Proc.LookPath(spec.Binary) ?? "");
        if (spec.Id == "dsh" && chosenProgram.Length == 0 && DshCli.BinJs is { } dshBin)
        {
            // The real CLI script, not the (possibly stale) npm shim.
            path = dshBin;
        }
        if (chosenHome.Length == 0 && spec.HomeEnv.Length > 0)
        {
            chosenHome = Environment.GetEnvironmentVariable(spec.HomeEnv) ?? "";
        }
        var defaultHome = Home(spec.DefaultHome);
        var homePath = string.IsNullOrEmpty(chosenHome) ? defaultHome : chosenHome;
        // Installed means a program found on PATH or chosen in Settings. A
        // tool that is not installed can never be shown in the picker: its
        // switch reads off and cannot be turned on (Settings → Agents).
        var installed = path.Length > 0 && File.Exists(path);
        var hidden = Setting?.Invoke("agents.hidden." + name) == "1";
        var conversation = Protocols.Supports(name);
        // Archiving is the CLI's own operation, and only Codex has one
        // (codex archive <id>, or its thread/archive request).
        var archivable = name == "codex";
        // Ready is "a conversation can start right now": the client has a
        // protocol for it, it is installed, and something configures it — a
        // CC Switch provider carrying a key, or the CLI's own sign-in. A tool
        // that is only listed in CC Switch with no key cannot chat, so the
        // picker leaves it out (Settings → Agents still shows it).
        var configured = conversation && installed
            && (CcSwitch.HasKey(name) || LocalSignIn(spec));
        return new JsonObject
        {
            ["name"] = spec.Name,
            // Whether this client can drive the agent in a conversation, or
            // only detect and configure it (multi-tool plan §5.3).
            ["conversation"] = conversation,
            // Whether a conversation can start now (installed, supported and
            // configured): the picker lists only these.
            ["ready"] = configured,
            // Whether the CLI can archive its own sessions: the sidebar then
            // offers Archive beside Hide.
            ["archivable"] = archivable,
            // Whether this client can delete the CLI's own record: the sidebar
            // then offers Delete.
            ["deletable"] = conversation && installed,
            // Found on this computer (or chosen in Settings): the picker lists
            // only installed tools, and the switch is only available for one.
            ["installed"] = installed,
            // Hidden in Settings → Agents: the picker leaves it out. A tool
            // that is not installed, or cannot chat yet, is always off,
            // whatever a past setting said.
            ["enabled"] = configured && !hidden,
            ["program"] = new JsonObject
            {
                ["value"] = chosenProgram,
                // "path": found on PATH, not chosen in Settings. The page
                // shows the found one as the value when nothing is chosen.
                ["source"] = chosenProgram.Length > 0 ? "setting" : "path",
                ["path"] = path,
                // Non-blocking: a cached version, or "" while the background
                // probe runs (VersionCached), so the page never waits on a CLI.
                ["version"] = path.Length == 0 ? "" : Proc.VersionCached(path),
                ["error"] = path.Length == 0
                    ? $"{name} is not on PATH"
                    : (File.Exists(path) ? null : "not found"),
                ["candidates"] = new JsonArray(),
            },
            ["home"] = new JsonObject
            {
                ["value"] = chosenHome,
                ["source"] = string.IsNullOrEmpty(chosenHome) ? "default" : "setting",
                ["path"] = homePath,
                ["env"] = string.IsNullOrEmpty(chosenHome) || spec.HomeEnv.Length == 0 ? null : spec.HomeEnv,
                ["default"] = defaultHome,
                ["exists"] = Directory.Exists(homePath),
                ["signIn"] = new JsonObject { ["checked"] = false, ["signedIn"] = false },
                ["loginCommand"] = name + " login",
            },
            ["busy"] = 0,
        };
    }

    public static string Home(string rel)
    {
        // AGENT_WORKBENCH_HOME points the client at a home of its own: a test
        // fixture, or a portable run, must not read or write the real profile.
        var over = Environment.GetEnvironmentVariable("AGENT_WORKBENCH_HOME");
        var profile = !string.IsNullOrWhiteSpace(over)
            ? over!
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return System.IO.Path.Combine(profile, rel);
    }

    // LocalSignIn says whether the CLI already holds a credential of its own,
    // for the tools this client drives without CC Switch: Claude's settings
    // with a token or its stored login, Codex's auth.json, DSH's credentials.
    // The three core engines count as signed in unless proven otherwise, so a
    // fresh install still offers them.
    private static bool LocalSignIn(AgentSpec spec)
    {
        return spec.Id switch
        {
            "claude" => true,
            "codex" => true,
            "agy" => true,
            "codebuddy" => true,
            // OpenCode drives its own credentials (or a local Ollama model),
            // and this client now speaks its ACP, so it counts as signed in.
            "opencode" => true,
            "dsh" => CcSwitch.HasKey("dsh") || DshCli.CredentialsExist(),
            _ => false,
        };
    }

    // RunFor is how this agent is started: its program and, when Settings
    // chose a home, that home in the environment (agents_setup.go runFor).
    public static AgentRun? RunFor(string agent)
    {
        var spec = Registry.Find(agent);
        var binaryName = spec?.Binary ?? agent;
        var chosenProgram = Setting?.Invoke("agents.program." + agent) ?? "";
        // DeepSeek Harness: its desktop app ships the CLI as a node script and
        // the npm shim on PATH may be stale, so prefer the script when found.
        if (agent == "dsh" && chosenProgram.Length == 0 && DshCli.Available)
        {
            return new AgentRun(DshCli.Node!, null);
        }
        var binary = chosenProgram.Length > 0
            ? (File.Exists(chosenProgram) ? chosenProgram : null)
            : Proc.LookPath(binaryName);
        if (binary == null)
        {
            return null;
        }
        var chosenHome = Setting?.Invoke("agents.home." + agent) ?? "";
        if (chosenHome.Length == 0 && spec is { HomeEnv.Length: > 0 })
        {
            chosenHome = Environment.GetEnvironmentVariable(spec.HomeEnv) ?? "";
        }
        return new AgentRun(binary, spec?.HomeEnv.Length > 0 && chosenHome.Length > 0
            ? spec.HomeEnv + "=" + chosenHome
            : null);
    }
}
