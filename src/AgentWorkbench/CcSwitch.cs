using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace AgentWorkbench;

// CcSwitch reads the CC Switch database (multi-tool plan §5.2), read-only:
// the provider presets and their models for each CLI. CC Switch owns the
// database; this client only looks at it, never writes it.
internal static class CcSwitch
{
    // The agent id -> CC Switch's app_type. Tools CC Switch does not manage
    // have no entry and read as no providers.
    private static readonly Dictionary<string, string> AppTypes = new()
    {
        ["claude"] = "claude",
        ["codex"] = "codex",
        ["gemini"] = "gemini",
        ["copilot"] = "copilot",
        ["grok"] = "grokbuild",
        ["dsh"] = "dsh",
        ["openclaw"] = "openclaw",
        ["workbuddy"] = "workbuddy",
        ["zcode"] = "zcode",
    };

    public static string DbPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".cc-switch", "cc-switch.db");

    public static string? AppType(string agent) =>
        AppTypes.TryGetValue(agent, out var t) ? t : null;

    public static bool Available => File.Exists(DbPath);

    // Models returns the model ids the providers for this agent name: Claude's
    // ANTHROPIC_*_MODEL env, Codex's model = "..." line, DSH/ZCode's models
    // map. Distinct, in order; an unreadable database is no models.
    public static List<string> Models(string agent)
    {
        var list = new List<string>();
        var app = AppType(agent);
        if (app == null || !File.Exists(DbPath))
        {
            return list;
        }
        try
        {
            using var db = new SqliteConnection($"Data Source=file:{DbPath}?mode=ro");
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT settings_config FROM providers WHERE app_type=$a ORDER BY is_current DESC, sort_index";
            cmd.Parameters.AddWithValue("$a", app);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var cfg = r.IsDBNull(0) ? "" : r.GetString(0);
                foreach (var m in ModelsOf(app, cfg))
                {
                    if (!list.Contains(m))
                    {
                        list.Add(m);
                    }
                }
            }
        }
        catch (Exception)
        {
            // A missing or locked database is no models, not an error.
        }
        return list;
    }

    // ModelsOf parses one provider's settings_config for model names.
    public static List<string> ModelsOf(string appType, string settingsJson)
    {
        var list = new List<string>();
        JsonNode? cfg;
        try
        {
            cfg = JsonNode.Parse(settingsJson);
        }
        catch (Exception)
        {
            return list;
        }
        if (cfg is not JsonObject o)
        {
            return list;
        }
        switch (appType)
        {
            case "claude":
            case "claude-desktop":
                if (o["env"] is JsonObject env)
                {
                    foreach (var kv in env)
                    {
                        if (kv.Key.EndsWith("MODEL", StringComparison.Ordinal)
                            && kv.Value is JsonValue v
                            && v.TryGetValue<string>(out var s)
                            && s.Length > 0
                            && !list.Contains(s))
                        {
                            list.Add(s);
                        }
                    }
                }
                break;
            case "codex":
                if (o["config"] is JsonValue cv && cv.TryGetValue<string>(out var toml))
                {
                    foreach (Match m in Regex.Matches(toml, @"^\s*model\s*=\s*""([^""]+)""", RegexOptions.Multiline))
                    {
                        var s = m.Groups[1].Value;
                        if (s.Length > 0 && !list.Contains(s))
                        {
                            list.Add(s);
                        }
                    }
                }
                break;
            default:
                // dsh, zcode, openclaw: a models map, or a model field.
                if (o["models"] is JsonObject ms)
                {
                    foreach (var kv in ms)
                    {
                        if (!list.Contains(kv.Key))
                        {
                            list.Add(kv.Key);
                        }
                    }
                }
                if (o["model"] is JsonValue mv && mv.TryGetValue<string>(out var one)
                    && one.Length > 0 && !list.Contains(one))
                {
                    list.Add(one);
                }
                break;
        }
        return list;
    }

    // Capabilities is the agent's model menu: { models: [{id, value,
    // displayName, isDefault}], modes, skills, commands }.
    public static JsonObject Capabilities(string agent)
    {
        var models = new JsonArray();
        var ids = Models(agent);
        for (var i = 0; i < ids.Count; i++)
        {
            models.Add(new JsonObject
            {
                ["id"] = ids[i],
                ["value"] = ids[i],
                ["displayName"] = ids[i],
                ["isDefault"] = i == 0,
            });
        }
        return new JsonObject
        {
            ["models"] = models,
            ["modes"] = new JsonArray(),
            ["skills"] = new JsonArray(),
            ["commands"] = new JsonArray(),
        };
    }
}
