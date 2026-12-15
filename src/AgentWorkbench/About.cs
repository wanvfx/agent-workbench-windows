using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// About is what Settings → About shows: where the client runs, what it is,
// and what each CLI answers (about.go).
internal static class About
{
    public static string Version { get; } =
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString()
        ?? "dev";

    public static JsonObject View(string listen, string mode, DateTime started, Manager m) => new()
    {
        ["workbench"] = new JsonObject
        {
            ["version"] = Version,
            ["platform"] = "windows/" + (Environment.Is64BitProcess ? "amd64" : "arm64"),
            ["os"] = Environment.OSVersion.VersionString,
            ["listen"] = listen,
            ["mode"] = mode,
            ["dataDir"] = Paths.DataDir,
            ["pid"] = Environment.ProcessId,
            ["started"] = started.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            ["repo"] = "https://github.com/wanvfx/agent-workbench-windows",
            ["upstream"] = "https://github.com/winkidney/agent-workbench",
            ["license"] = "MIT",
        },
        // The page's own shape: an array of {name, path, version, error,
        // source, home, homeSource} (web/src/lib/about.ts AboutAgent).
        ["agents"] = AgentsList(),
        ["data"] = new JsonObject
        {
            ["storageBytes"] = m.Store.SizeBytes(),
            ["retentionDays"] = 7,
        },
    };

    private static JsonArray AgentsList()
    {
        var view = Agents.View();
        var list = new JsonArray();
        foreach (var name in new[] { "claude", "codex", "agy" })
        {
            var v = view[name] as JsonObject;
            var program = v?["program"] as JsonObject;
            var home = v?["home"] as JsonObject;
            var path = program?["path"]?.GetValue<string>() ?? "";
            list.Add(new JsonObject
            {
                ["name"] = name,
                ["path"] = path,
                ["version"] = program?["version"]?.GetValue<string>() ?? "",
                ["error"] = path.Length == 0
                    ? (program?["error"]?.GetValue<string>() ?? "not found")
                    : null,
                ["source"] = program?["source"]?.GetValue<string>() ?? "path",
                ["home"] = home?["path"]?.GetValue<string>() ?? "",
                ["homeSource"] = home?["source"]?.GetValue<string>() ?? "default",
                ["features"] = new JsonArray(),
                ["missing"] = new JsonArray(),
            });
        }
        return list;
    }
}
