using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    // HasKey says whether a provider for this agent carries credentials: a
    // token or key in its settings_config. A provider listed with no key (the
    // tool "installed" only through CC Switch) cannot start a conversation.
    public static bool HasKey(string agent)
    {
        var app = AppType(agent);
        if (app == null || !File.Exists(DbPath))
        {
            return false;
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
                if (KeyOf(app, cfg))
                {
                    return true;
                }
            }
        }
        catch (Exception)
        {
            // A missing or locked database is no key, not an error.
        }
        return false;
    }

    // KeyOf looks for a credential in one provider's settings_config: Claude's
    // env token, Codex's auth block, DSH/ZCode's apiKey option.
    public static bool KeyOf(string appType, string settingsJson)
    {
        JsonNode? cfg;
        try
        {
            cfg = JsonNode.Parse(settingsJson);
        }
        catch (Exception)
        {
            return false;
        }
        if (cfg is not JsonObject o)
        {
            return false;
        }
        static bool Filled(JsonNode? v) =>
            v is JsonValue j && j.TryGetValue<string>(out var s) && s.Trim().Length > 0;
        switch (appType)
        {
            case "claude":
            case "claude-desktop":
                if (o["env"] is JsonObject env)
                {
                    foreach (var kv in env)
                    {
                        if ((kv.Key.Contains("TOKEN", StringComparison.OrdinalIgnoreCase)
                             || kv.Key.Contains("KEY", StringComparison.OrdinalIgnoreCase)
                             || kv.Key.Contains("AUTH", StringComparison.OrdinalIgnoreCase))
                            && Filled(kv.Value))
                        {
                            return true;
                        }
                    }
                }
                return false;
            case "codex":
                if (o["auth"] is JsonObject auth)
                {
                    foreach (var kv in auth)
                    {
                        if (kv.Key.Contains("KEY", StringComparison.OrdinalIgnoreCase) && Filled(kv.Value))
                        {
                            return true;
                        }
                    }
                }
                // A config that names an API key in its TOML counts too.
                if (o["config"] is JsonValue cv && cv.TryGetValue<string>(out var toml)
                    && System.Text.RegularExpressions.Regex.IsMatch(toml, @"^\s*(api_key|apiKey)\s*=\s*""[^""]+""", System.Text.RegularExpressions.RegexOptions.Multiline))
                {
                    return true;
                }
                return false;
            default:
                if (o["options"] is JsonObject opt && Filled(opt["apiKey"]))
                {
                    return true;
                }
                if (Filled(o["apiKey"]) || Filled(o["api_key"]))
                {
                    return true;
                }
                if (o["env"] is JsonObject env2)
                {
                    foreach (var kv in env2)
                    {
                        if ((kv.Key.Contains("TOKEN", StringComparison.OrdinalIgnoreCase)
                             || kv.Key.Contains("KEY", StringComparison.OrdinalIgnoreCase))
                            && Filled(kv.Value))
                        {
                            return true;
                        }
                    }
                }
                return false;
        }
    }

    // EnvKeys is the model keys DSH needs in its environment: each provider's
    // apiKeyEnv names a variable, and CC Switch keeps that variable's value in
    // the Windows environment (or its own credentials file). The desktop app
    // starts DSH with them; this client starts it the same way, so a headless
    // run finds the key its providers expect.
    public static Dictionary<string, string> EnvKeys(string agent)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var app = AppType(agent);
        if (app == null || !File.Exists(DbPath))
        {
            return map;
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
                if (JsonNode.Parse(cfg) is not JsonObject o)
                {
                    continue;
                }
                var envName = o["apiKeyEnv"] is JsonValue ev && ev.TryGetValue<string>(out var e) ? e : "";
                if (envName.Length == 0)
                {
                    continue;
                }
                // The value lives in the Windows environment (the desktop app
                // put it there) or in DSH's own credentials file.
                var value = Environment.GetEnvironmentVariable(envName)
                    ?? Environment.GetEnvironmentVariable(envName, EnvironmentVariableTarget.User)
                    ?? CredentialValue(envName)
                    ?? "";
                if (value.Length > 0)
                {
                    map[envName] = value;
                }
            }
        }
        catch (Exception)
        {
            // No database, no extra variables.
        }
        return map;
    }

    // CredentialValue reads one variable's value from DSH's credentials file
    // (~/.dsh/.credentials.yaml, "<NAME>: <value>" under records).
    private static string? CredentialValue(string name)
    {
        var home = Environment.GetEnvironmentVariable("DSH_HOME");
        if (string.IsNullOrEmpty(home))
        {
            home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dsh");
        }
        var file = Path.Combine(home, ".credentials.yaml");
        if (!File.Exists(file))
        {
            return null;
        }
        try
        {
            foreach (var line in File.ReadLines(file))
            {
                var t = line.Trim();
                if (!t.StartsWith(name + ":", StringComparison.Ordinal))
                {
                    continue;
                }
                var v = t[(name.Length + 1)..].Trim().Trim('"', '\'');
                return v.Length > 0 ? v : null;
            }
        }
        catch (Exception)
        {
            // An unreadable file adds nothing.
        }
        return null;
    }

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
        // A tool that names its own models (OpenCode answers session/new with
        // the roster) uses that list; the rest read CC Switch's providers.
        var own = ToolModels.Models(agent);
        if (own.Count > 0)
        {
            for (var i = 0; i < own.Count; i++)
            {
                models.Add(new JsonObject
                {
                    ["id"] = own[i].Id,
                    ["value"] = own[i].Id,
                    ["displayName"] = own[i].Name,
                    ["isDefault"] = i == 0,
                });
            }
        }
        else
        {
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
        }
        var modes = new JsonArray();
        foreach (var (id, name) in AgentModes.Modes(agent))
        {
            modes.Add(new JsonObject { ["mode"] = id, ["name"] = name });
        }
        var permissions = new JsonArray();
        foreach (var (id, name) in AgentModes.Permissions(agent))
        {
            permissions.Add(new JsonObject
            {
                ["id"] = id,
                ["name"] = name,
                ["displayName"] = name,
                ["allowed"] = true,
            });
        }
        return new JsonObject
        {
            ["models"] = models,
            ["modes"] = modes,
            ["permissions"] = permissions,
            ["skills"] = new JsonArray(),
            ["commands"] = new JsonArray(),
        };
    }
}

// AgentModes is what each CLI takes as its mode and its permission choice,
// in the CLI's own words (its --help lists them): Claude and CodeBuddy share
// one vocabulary, Antigravity its own, Codex a sandbox. What a tool does not
// have is an empty list, so the composer offers nothing it cannot take.
internal static class AgentModes
{
    // Modes: the execution mode a session starts in, read from each tool
    // itself (ToolModes asks the CLI; DshPresets reads its preset roster).
    public static List<(string Id, string Name)> Modes(string agent) => agent switch
    {
        // DSH's modes are its agent presets: the shipped five and whatever the
        // user made, read from the install and ~/.dsh/.agent-presets.
        "dsh" => [.. DshPresets.All().Select(p => (p.Id, p.Name))],
        // OpenCode's Session Mode: build and plan, as its configOptions list.
        "opencode" => [("build", "Build"), ("plan", "Plan")],
        _ => ToolModes.Modes(agent),
    };

    // Permissions: how far the CLI may act without asking. The ids are the
    // values ManagerTurns sends the engine (ClaudeMode, agy's thought level,
    // Codex's sandbox policy).
    public static List<(string Id, string Name)> Permissions(string agent) => agent switch
    {
        "claude" or "codebuddy" =>
        [
            ("default", "Ask every time"),
            ("acceptEdits", "Accept edits"),
            ("plan", "Plan"),
            ("auto", "Auto"),
            ("dontAsk", "Don't ask"),
            ("bypassPermissions", "Bypass permissions"),
        ],
        "agy" =>
        [
            ("default", "Ask every time"),
            ("acceptEdits", "Accept edits"),
            ("plan", "Plan"),
            ("auto", "Auto"),
            ("bypassPermissions", "Bypass permissions"),
        ],
        "codex" =>
        [
            ("read-only", "Read only"),
            ("workspace-write", "Workspace write"),
            ("danger-full-access", "Full access"),
        ],
        // DSH's headless --permission-mode takes the same three presets its
        // permission-presets plugin defines.
        "dsh" =>
        [
            ("read-only", "Read only"),
            ("workspace-write", "Workspace write"),
            ("danger-full-access", "Full access"),
        ],
        // OpenCode's permission is one action for every tool, taken from its
        // config schema (ask / allow / deny); the chosen one rides in the
        // inline config the run starts with.
        "opencode" =>
        [
            ("ask", "Ask every time"),
            ("allow", "Allow all"),
            ("deny", "Deny all"),
        ],
        _ => [],
    };
}
