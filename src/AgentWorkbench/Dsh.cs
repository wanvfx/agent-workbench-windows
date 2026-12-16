using System;
using System.Collections.Generic;
using System.IO;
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
    // already carries a key (the app's own). Written to a temp file, applied
    // with --patch, and left alone when the desktop app names no model.
    public static string? HeadlessOverlay()
    {
        var (provider, model) = DefaultModel();
        if (provider.Length == 0 || model.Length == 0)
        {
            return null;
        }
        var dir = Path.Combine(Path.GetTempPath(), "agent-workbench");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "dsh-headless-model.yml");
        var text =
            "# Written by Agent Workbench for one dsh headless run: the desktop app's\n" +
            "# default model, so headless uses the same keyed route it does.\n" +
            "- id: agent-default-model\n" +
            "  name: \"@deepseek-ai/dsh-agent-default-model\"\n" +
            "  config:\n" +
            $"    provider: {provider}\n" +
            $"    model: {model}\n";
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

    // Args is the one-shot headless command for one user message:
    //   node bin.js --profile headless [--patch <model>] --json
    //     [--permission-mode <preset>] [--session-id <native>] <text>
    // The profile form is used (not `headless`) because only the launcher
    // takes --patch. --json writes newline-delimited run events (session,
    // status, thinking, text, tool_call, tool_result, final).
    public static string[] Args(Session s, string text, string permissions = "")
    {
        var args = new List<string> { BinJs ?? "", "--profile", "headless" };
        if (HeadlessOverlay() is { } overlay)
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
        args.Add(text);
        return [.. args];
    }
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
