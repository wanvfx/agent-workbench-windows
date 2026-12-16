using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AgentWorkbench;

// DshPresets reads DeepSeek Harness's agent presets — what its UI calls modes.
// The shipped ones live as patch files in the installed SDK bundle
// (dsh-sdk-preset/presets/<id>.patch.yml); a user's own live under
// ~/.dsh/.agent-presets/<id>/preset.yml with their plugins beside them.
// A preset is a list of plugin rows, so a headless run takes one by applying
// those rows as a patch (the launcher has no --preset flag).
internal static class DshPresets
{
    // One preset: its id, the name to show, and the plugin rows to apply.
    internal sealed record Preset(string Id, string Name, int Order, string Rows);

    private static List<Preset>? cached;
    private static DateTime cachedAt;

    // All is the roster, shipped presets first then the user's own, each in
    // its declared order. Re-read when the folders change (a preset added or
    // edited in the app shows up on the next page load).
    public static List<Preset> All()
    {
        if (cached != null && DateTime.UtcNow - cachedAt < TimeSpan.FromSeconds(30))
        {
            return cached;
        }
        var list = new List<Preset>();
        list.AddRange(Shipped());
        list.AddRange(Custom());
        cached = [.. list.OrderBy(p => p.Order).ThenBy(p => p.Id, StringComparer.Ordinal)];
        cachedAt = DateTime.UtcNow;
        return cached;
    }

    public static Preset? Find(string id) =>
        All().Find(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    // Shipped reads the SDK bundle's preset patches. Each declares one
    // agent-preset row whose config carries id, order and plugins.
    private static IEnumerable<Preset> Shipped()
    {
        var dir = ShippedDir();
        if (dir == null || !Directory.Exists(dir))
        {
            yield break;
        }
        foreach (var file in Directory.EnumerateFiles(dir, "*.patch.yml"))
        {
            var id = Path.GetFileName(file)[..^".patch.yml".Length];
            if (id is "cordis.patch" or "cordis")
            {
                // cordis.patch.yml is the bundle's own layer, not a preset.
            }
            string text;
            try
            {
                text = File.ReadAllText(file);
            }
            catch (Exception)
            {
                continue;
            }
            if (PluginRows(text) is not { Length: > 0 } rows)
            {
                continue;
            }
            var order = IntAfter(text, "order:") ?? 100;
            yield return new Preset(id, ShippedName(id), order, rows);
        }
    }

    // ShippedName is what the app calls each shipped preset. The ids are the
    // bundle's own; the labels are the ones its picker shows.
    private static string ShippedName(string id) => id switch
    {
        "standard" => "标准模式",
        "chat" => "聊天模式",
        "ptc" => "PTC 模式",
        "minimal" => "极简模式",
        "cordis" => "创造模式",
        _ => id,
    };

    private static string? ShippedDir()
    {
        // The CLI script is .../@deepseek-ai/dsh/lib/bin.js; the presets sit
        // beside it in dsh-sdk-preset/presets.
        var bin = DshCli.BinJs;
        if (bin == null)
        {
            return null;
        }
        var pkg = Path.GetDirectoryName(Path.GetDirectoryName(bin)); // @deepseek-ai/dsh
        var scope = pkg == null ? null : Path.GetDirectoryName(pkg);  // @deepseek-ai
        return scope == null ? null : Path.Combine(scope, "dsh-sdk-preset", "presets");
    }

    // Custom reads the presets a user made: preset.yml names it, and
    // agent.cordis.yml holds the plugin rows.
    private static IEnumerable<Preset> Custom()
    {
        var dir = Path.Combine(DshCli.Home, ".agent-presets");
        if (!Directory.Exists(dir))
        {
            yield break;
        }
        foreach (var folder in Directory.EnumerateDirectories(dir))
        {
            var id = Path.GetFileName(folder);
            var meta = Path.Combine(folder, "preset.yml");
            if (!File.Exists(meta))
            {
                continue;
            }
            string text;
            string rows;
            try
            {
                text = File.ReadAllText(meta);
                var agent = Path.Combine(folder, "agent.cordis.yml");
                rows = File.Exists(agent) ? Dedent(File.ReadAllText(agent)) : "";
            }
            catch (Exception)
            {
                continue;
            }
            var name = StringAfter(text, "name:") ?? id;
            var order = IntAfter(text, "order:") ?? 200;
            yield return new Preset(id, name, order, rows);
        }
    }

    // PluginRows pulls the `plugins:` list out of a shipped preset patch and
    // re-indents it to the top level, so it can be applied as a patch itself.
    private static string PluginRows(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var start = Array.FindIndex(lines, l => l.TrimEnd() is { } t && t.Trim() == "plugins:");
        if (start < 0)
        {
            return "";
        }
        var indent = lines[start].Length - lines[start].TrimStart().Length;
        var body = new List<string>();
        for (var i = start + 1; i < lines.Length; i++)
        {
            var l = lines[i];
            if (l.Trim().Length == 0)
            {
                continue;
            }
            var here = l.Length - l.TrimStart().Length;
            if (here <= indent)
            {
                break;
            }
            body.Add(l[Math.Min(indent + 2, l.Length)..]);
        }
        return string.Join("\n", body);
    }

    // Dedent removes the common leading indentation of a plugin list.
    private static string Dedent(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').Where(l => l.Trim().Length > 0).ToList();
        if (lines.Count == 0)
        {
            return "";
        }
        var min = lines.Min(l => l.Length - l.TrimStart().Length);
        return string.Join("\n", lines.Select(l => l[Math.Min(min, l.Length)..]));
    }

    private static string? StringAfter(string text, string key)
    {
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            var t = line.Trim();
            if (!t.StartsWith(key, StringComparison.Ordinal))
            {
                continue;
            }
            var v = t[key.Length..].Trim().Trim('"', '\'');
            return v.Length > 0 ? v : null;
        }
        return null;
    }

    private static int? IntAfter(string text, string key) =>
        StringAfter(text, key) is { } s && int.TryParse(s, out var n) ? n : null;
}
