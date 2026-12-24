using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// DshCli finds DeepSeek Harness's CLI. The desktop app ships the CLI as a
// node script inside its resources
// (resources\app\dsh\node_modules\@deepseek-ai\dsh\lib\bin.js); an npm
// install puts a `dsh` shim on PATH. DSH_INSTALL_DIR, when set, names the
// package folder directly. The script is run by node, so the binary this
// client starts is node and the script is its first argument.
internal static class DshCli
{
    private static string? binJs;
    private static bool looked;

    public static string? BinJs
    {
        get
        {
            if (!looked)
            {
                looked = true;
                binJs = Find();
            }
            return binJs;
        }
    }

    private static string? Find()
    {
        var dir = Environment.GetEnvironmentVariable("DSH_INSTALL_DIR");
        if (!string.IsNullOrEmpty(dir))
        {
            var p = Path.Combine(dir, "lib", "bin.js");
            if (File.Exists(p))
            {
                return p;
            }
        }
        // The desktop app's install location, from its uninstall registry key.
        foreach (var root in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
        {
            try
            {
                using var uninstall = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                if (uninstall == null)
                {
                    continue;
                }
                foreach (var name in uninstall.GetSubKeyNames())
                {
                    using var key = uninstall.OpenSubKey(name);
                    var display = key?.GetValue("DisplayName") as string ?? "";
                    if (!display.Contains("DeepSeek Harness", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    var loc = key?.GetValue("InstallLocation") as string ?? "";
                    if (loc.Length == 0)
                    {
                        continue;
                    }
                    var p = Path.Combine(loc, "resources", "app", "dsh", "node_modules", "@deepseek-ai", "dsh", "lib", "bin.js");
                    if (File.Exists(p))
                    {
                        return p;
                    }
                }
            }
            catch (Exception)
            {
                // No registry access: try the next place.
            }
        }
        // The npm global package next to the dsh shim on PATH.
        var shim = Proc.LookPath("dsh");
        if (shim != null)
        {
            var npm = Path.GetDirectoryName(shim);
            if (npm != null)
            {
                var p = Path.Combine(npm, "node_modules", "@deepseek-ai", "dsh", "lib", "bin.js");
                if (File.Exists(p))
                {
                    return p;
                }
            }
        }
        return null;
    }

    public static string? Node => Proc.LookPath("node");

    // CredentialsExist says whether DSH holds any stored credential: the
    // desktop app writes ~/.dsh/.credentials.yaml when a model is signed in.
    // DSH_HOME moves that folder, as it does for the app.
    public static bool CredentialsExist()
        => File.Exists(Path.Combine(Home, ".credentials.yaml"));

    public static bool Available => BinJs != null && Node != null;

    // Home is the DSH data folder: DSH_HOME, else ~/.dsh.
    public static string Home
    {
        get
        {
            var home = Environment.GetEnvironmentVariable("DSH_HOME");
            return string.IsNullOrEmpty(home)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dsh")
                : home;
        }
    }

    // DefaultModel is the model route the desktop app runs, read from its
    // profile: the headless profile ships the same providers but no default,
    // so it would fall back to a route with no key. Returns (provider, model).
    public static (string Provider, string Model) DefaultModel()
    {
        var file = Path.Combine(Home, "profiles", "desktop", "cordis.patch.yml");
        if (!File.Exists(file))
        {
            return ("", "");
        }
        try
        {
            using var r = File.OpenText(file);
            var inDefault = false;
            var provider = "";
            var model = "";
            for (var line = r.ReadLine(); line != null; line = r.ReadLine())
            {
                if (line.StartsWith("- id:", StringComparison.Ordinal))
                {
                    inDefault = line.Contains("agent-default-model", StringComparison.Ordinal);
                    continue;
                }
                if (!inDefault)
                {
                    continue;
                }
                var t = line.Trim();
                if (t.StartsWith("provider:", StringComparison.Ordinal))
                {
                    provider = t["provider:".Length..].Trim().Trim('"', '\'');
                }
                else if (t.StartsWith("model:", StringComparison.Ordinal))
                {
                    model = t["model:".Length..].Trim().Trim('"', '\'');
                    break;
                }
            }
            return (provider, model);
        }
        catch (Exception)
        {
            return ("", "");
        }
    }

    // HeadlessOverlay is a patch that gives the headless profile the desktop
    // app's default model, so `dsh headless` answers with the route that
    // already carries a key (the app's own). The chosen mode rides along as a
    // system-prompt suffix: DSH's plan mode is a projection the launcher
    // cannot set, so its guidance is given to the model directly. Written to a
    // temp file and applied with --patch.
    public static string? HeadlessOverlay(string mode = "")
    {
        var (provider, model) = DefaultModel();
        if (provider.Length == 0 || model.Length == 0)
        {
            return null;
        }
        var dir = Path.Combine(Path.GetTempPath(), "agent-workbench");
        Directory.CreateDirectory(dir);
        var name = mode.Length > 0 ? $"dsh-headless-{mode}.yml" : "dsh-headless-model.yml";
        var file = Path.Combine(dir, name);
        var text =
            "# Written by Agent Workbench for one dsh headless run: the desktop app's\n" +
            "# default model, so headless uses the same keyed route it does.\n" +
            "- id: agent-default-model\n" +
            "  name: \"@deepseek-ai/dsh-agent-default-model\"\n" +
            "  config:\n" +
            $"    provider: {provider}\n" +
            $"    model: {model}\n";
        if (ModeGuidance(mode) is { Length: > 0 } guidance)
        {
            text +=
                "- id: system-prompt\n" +
                "  name: \"@deepseek-ai/dsh-system-prompt\"\n" +
                "  config:\n" +
                "    personaSuffix: |\n" +
                string.Join("\n", guidance.Split('\n').Select(l => "      " + l)) + "\n";
        }
        // A DSH mode is an agent preset: its plugin rows are applied as this
        // run's patch, which is what the preset would have mounted.
        if (mode.Length > 0 && DshPresets.Find(mode) is { Rows.Length: > 0 } preset)
        {
            text += preset.Rows + "\n";
        }
        try
        {
            if (!File.Exists(file) || File.ReadAllText(file) != text)
            {
                File.WriteAllText(file, text);
            }
        }
        catch (Exception)
        {
            return null;
        }
        return file;
    }

    // ModeGuidance is the extra guidance for a collaboration state that is not
    // one of DSH's presets (plan, accept-edits, auto): a preset carries its own
    // plugins and needs nothing added.
    private static string ModeGuidance(string mode)
    {
        if (mode.Length == 0 || DshPresets.Find(mode) != null)
        {
            return "";
        }
        return mode switch
        {
            "plan" =>
                "You are in plan mode. Stay in plan mode until the user approves your plan\n" +
                "or switches the session mode. Imperative language to implement changes\n" +
                "means plan the implementation, not execute it. Do not mutate files or run\n" +
                "commands that change state; read, investigate and present the plan.",
            "accept-edits" =>
                "You are in accept-edits mode. File edits inside the working directory are\n" +
                "pre-approved: make them without asking. Still ask before anything that\n" +
                "reaches outside the working directory or cannot be undone.",
            "auto" =>
                "You are in auto mode. Act on the task without asking for confirmation at\n" +
                "each step, including edits and commands, and report what you did.",
            _ => "",
        };
    }

    // Args is the one-shot headless command for one user message:
    //   node bin.js --profile headless [--patch <model+mode>] --json
    //     [--permission-mode <preset>] [--session-id <native>] -
    // The trailing "-" reads the task from stdin: a Windows command line
    // cannot carry every character a message may hold (non-ASCII becomes "?"),
    // and stdin is written as UTF-8. The profile form is used (not `headless`)
    // because only the launcher takes --patch.
    public static string[] Args(Session s, string text, string permissions = "", string mode = "")
    {
        var args = new List<string> { BinJs ?? "", "--profile", "headless" };
        if (HeadlessOverlay(mode) is { } overlay)
        {
            args.Add("--patch");
            args.Add(overlay);
        }
        args.Add("--json");
        // The permission choice is one of DSH's presets (read-only,
        // workspace-write, danger-full-access), as its own flag takes it.
        if (permissions.Length > 0)
        {
            args.Add("--permission-mode");
            args.Add(permissions);
        }
        if (!string.IsNullOrEmpty(s.NativeID))
        {
            args.Add("--session-id");
            args.Add(s.NativeID);
        }
        args.Add("-");
        return [.. args];
    }

    // ---- M0 of the DSH ACP port (upstream dsh.go): the web-profile engine ----
    // DSH is run as one `dsh --profile web --patch <patch.yml>` process per
    // session, with the bridge plugin (DshBridge) carrying dsh's web interface
    // over stdin and stdout. dshVersions names the release line that speaks it.

    public const string Versions = "0.3 (0.3.0-rc.4 or later)";

    private static readonly Regex VersionShape =
        new(@"^v?(\d+)\.(\d+)\.(\d+)(?:-rc\.(\d+))?\s*$", RegexOptions.Compiled);

    // Version reads a `dsh --version`: whether it is one, and one supported.
    public static (bool Known, bool Supported) Version(string version)
    {
        var m = VersionShape.Match((version ?? "").Trim());
        if (!m.Success)
        {
            return (false, false);
        }
        if (m.Groups[1].Value != "0" || m.Groups[2].Value != "3")
        {
            return (true, false);
        }
        if (m.Groups[3].Value == "0" && m.Groups[4].Success)
        {
            var rc = m.Groups[4].Value;
            return (true, rc.Length > 1 || string.CompareOrdinal(rc, "4") >= 0);
        }
        return (true, true);
    }

    // FileUrl is a path as a module address: on Windows Node takes no other
    // (dsh.go fileURL): C:\x\y -> file:///C:/x/y, escaped as a URL path.
    public static string FileUrl(string path)
    {
        var p = path.Replace('\\', '/');
        if (!p.StartsWith('/'))
        {
            p = "/" + p;
        }
        var sb = new StringBuilder("file://");
        foreach (var b in Encoding.UTF8.GetBytes(p))
        {
            var c = (char)b;
            if (c == '/' || c == ':' || c == '-' || c == '_' || c == '.' || c == '~'
                || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
            {
                sb.Append(c);
            }
            else
            {
                sb.Append('%').Append(b.ToString("X2"));
            }
        }
        return sb.ToString();
    }

    // Overlay changes the web profile for one process: the bridge in, the web
    // server out. The settings editor is out too, or picking a model for a
    // session would make it the user's default; and what dsh caches across
    // sessions goes to this client's own folder, as dsh does not lock it
    // against its other processes. Sessions, sign-in and plugins stay the user's.
    public static string Overlay(string bridge, string storages)
    {
        static string Quote(string s) => "'" + s.Replace("'", "''") + "'";
        return "- insert:\n"
            + "    - id: magi-dock-bridge\n"
            + "      name: " + Quote(FileUrl(bridge)) + "\n"
            + "- { id: webserver, disabled: true }\n"
            + "- { id: web-runtime, disabled: true }\n"
            + "- { id: client-hmr, disabled: true }\n"
            + "- { id: config-editor, disabled: true }\n"
            + "- id: storage-json\n"
            + "  config:\n"
            + "    root: " + Quote(storages.Replace('\\', '/')) + "\n";
    }

    // Patch writes the overlay and the bridge plugin where dsh reads them
    // (dsh.go dshPatch) and returns the overlay's path: <dataDir>/dsh/patch.yml.
    public static string Patch(string dataDir)
    {
        var dir = Path.Combine(dataDir, "dsh");
        var storages = Path.Combine(dir, "storages");
        Directory.CreateDirectory(storages);
        var bridge = Path.Combine(dir, "bridge.mjs");
        var patch = Path.Combine(dir, "patch.yml");
        WriteIfChanged(bridge, DshBridge.Source);
        WriteIfChanged(patch, Overlay(bridge, storages));
        return patch;
    }

    // WriteIfChanged replaces a file in one step, so a dsh starting meanwhile
    // reads it whole (dsh.go writeIfChanged).
    private static void WriteIfChanged(string path, string text)
    {
        if (File.Exists(path) && File.ReadAllText(path, Encoding.UTF8) == text)
        {
            return;
        }
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        File.Move(tmp, path, true);
    }

    // WebArgs is how the engine is started for a session: the web profile
    // patched with the bridge overlay (dsh.go dshArgs).
    public static string[] WebArgs(string patch) => ["--profile", "web", "--patch", patch];
}

// DshProtocol answers the IAgentClient questions for DeepSeek Harness. Its
// headless mode is one process per message (DshCli.Args), so the manager
// drives it directly and these records are never sent to a process.
internal sealed class DshProtocol : IAgentClient
{
    public JsonNode Message(Session s, string text, IReadOnlyList<JsonObject> images, Options options) => new JsonObject();

    public JsonNode Answer(Session s, string requestId, JsonNode request, string decision, string message, JsonNode? answers, string mode) => new JsonObject();

    public JsonNode Control(Session s, string subtype, JsonNode body) => new JsonObject();

    public string Kind(JsonObject v) => "";
}
