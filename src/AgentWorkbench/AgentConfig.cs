using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentWorkbench;

// AgentConfig writes the model a user picks into the CLI's own config file
// (multi-tool plan §5.2), backing the file up first. Only the key field is
// changed; everything else in the file stays as it was.
internal static class AgentConfig
{
    public static (bool Ok, string? Error, string? Backup) SetModel(string agent, string model)
    {
        model = model.Trim();
        if (model.Length == 0)
        {
            return (false, "empty model", null);
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        switch (agent)
        {
            case "claude":
                {
                    var path = Path.Combine(home, ".claude", "settings.json");
                    var backup = Backup(path);
                    var j = File.Exists(path)
                        ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject()
                        : new JsonObject();
                    var env = j["env"] as JsonObject ?? new JsonObject();
                    env["ANTHROPIC_MODEL"] = model;
                    j["env"] = env;
                    Write(path, j.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                    return (true, null, backup);
                }
            case "codex":
                {
                    var path = Path.Combine(home, ".codex", "config.toml");
                    var backup = Backup(path);
                    var text = File.Exists(path) ? File.ReadAllText(path) : "";
                    var re = new Regex(@"^(\s*model\s*=\s*"")[^""]*("")(\s*)$", RegexOptions.Multiline);
                    if (re.IsMatch(text))
                    {
                        text = re.Replace(text, m => m.Groups[1].Value + model + m.Groups[2].Value + m.Groups[3].Value);
                    }
                    else
                    {
                        text = "model = \"" + model + "\"\n" + text;
                    }
                    Write(path, text);
                    return (true, null, backup);
                }
            default:
                return (false, $"setting the model for {agent} is not supported yet", null);
        }
    }

    private static string? Backup(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }
        var b = path + ".bak-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        File.Copy(path, b, true);
        return b;
    }

    private static void Write(string path, string text)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, true);
    }
}
