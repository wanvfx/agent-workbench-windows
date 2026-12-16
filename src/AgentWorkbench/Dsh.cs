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

    public static bool Available => BinJs != null && Node != null;

    // Args is the one-shot headless command for one user message:
    //   node bin.js headless --json [--session-id <native>] <text>
    // --json writes newline-delimited run events (session, status, thinking,
    // text, tool_call, tool_result, final).
    public static string[] Args(Session s, string text)
    {
        var args = new List<string> { BinJs ?? "", "headless", "--json" };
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
    public JsonNode Message(Session s, string text, IReadOnlyList<JsonObject> images) => new JsonObject();

    public JsonNode Answer(Session s, string requestId, JsonNode request, string decision, string message, JsonNode? answers, string mode) => new JsonObject();

    public JsonNode Control(Session s, string subtype, JsonNode body) => new JsonObject();

    public string Kind(JsonObject v) => "";
}
