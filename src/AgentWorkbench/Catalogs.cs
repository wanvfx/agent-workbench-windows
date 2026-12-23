using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentWorkbench;

// Catalogs are git repositories of assistant definitions, one folder with an
// assistant.toml each, that the user installs assistants from (catalog.go).
// The client keeps a clone of each catalog under the data directory, lists
// what it offers at its newest commit, and installs one by copying its
// definition files into the assistants folder.
internal static class Catalogs
{
    public const string DefaultCatalog = "https://github.com/winkidney/agent-workbench-assistants.git";
    private const string SourcesKey = "catalogs";

    // Sources is the catalog addresses the user reads from; the default one
    // until they name their own.
    public static List<JsonObject> Sources(Store store)
    {
        var raw = store.Get(SourcesKey);
        if (raw != null && JsonNode.Parse(raw) is JsonArray arr && arr.Count > 0)
        {
            var list = new List<JsonObject>();
            foreach (var v in arr)
            {
                var url = Json.Str(v?["url"]);
                if (url.Length > 0) list.Add(new JsonObject { ["url"] = url });
            }
            if (list.Count > 0) return list;
        }
        return [new JsonObject { ["url"] = DefaultCatalog }];
    }

    public static (List<JsonObject>? list, string? error) SetSources(Store store, JsonArray body)
    {
        var list = new List<JsonObject>();
        foreach (var v in body)
        {
            var url = Json.Str(v?["url"]).Trim();
            if (url.Length == 0) return (null, "a catalog needs its git address");
            list.Add(new JsonObject { ["url"] = url });
        }
        store.Set(SourcesKey, new JsonArray([.. list.Select(x => (JsonNode)x.DeepClone())]).ToJsonString());
        return (list, null);
    }

    // Dir is where the client keeps its clone of a catalog: its name and a
    // digest of its address, short enough for Windows' path limit.
    public static string Dir(string url)
    {
        var baseName = url.TrimEnd('/', '\\');
        if (baseName.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) baseName = baseName[..^4];
        var cut = baseName.LastIndexOfAny(['/', '\\', ':']);
        if (cut >= 0) baseName = baseName[(cut + 1)..];
        baseName = Regex.Replace(baseName, @"[^A-Za-z0-9._-]+", "_").Trim('_');
        if (baseName.Length > 32) baseName = baseName[..32];
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url))).ToLowerInvariant()[..8];
        return Path.Combine(Paths.DataDir, "catalogs", baseName + "-" + hash);
    }

    // Fetch brings the clone up to date and returns it and its newest commit.
    public static (string dir, string commit, string? error) Fetch(string url)
    {
        var dir = Dir(url);
        try
        {
            if (!Directory.Exists(Path.Combine(dir, ".git")))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dir)!);
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                var (_, err) = GitOut(Path.GetDirectoryName(dir)!, ["clone", "-q", "--no-checkout", "--", url, dir]);
                if (err != null) return (dir, "", $"could not fetch the catalog {url}: {err}");
            }
            else
            {
                var (_, ferr) = GitOut(dir, ["fetch", "-q", "origin"]);
                if (ferr != null) return (dir, "", $"could not fetch the catalog {url}: {ferr}");
            }
            var (outHead, herr) = GitOut(dir, ["rev-parse", "origin/HEAD"]);
            if (herr != null) (outHead, _) = GitOut(dir, ["rev-parse", "FETCH_HEAD"]);
            // A local catalog (a path) or a repository without origin/HEAD:
            // the clone's own HEAD is the branch it was cloned at.
            if (string.IsNullOrWhiteSpace(outHead)) (outHead, _) = GitOut(dir, ["rev-parse", "HEAD"]);
            if (string.IsNullOrWhiteSpace(outHead)) return (dir, "", "could not read the catalog's newest commit");
            return (dir, outHead.Trim(), null);
        }
        catch (Exception ex)
        {
            return (dir, "", ex.Message);
        }
    }

    // Entries lists what a catalog offers at its newest commit.
    public static (List<JsonObject> entries, string? error) List(Manager m, string url)
    {
        var (dir, commit, error) = Fetch(url);
        if (error != null) return ([], error);
        var (outNames, err) = GitOut(dir, ["ls-tree", "-z", "--name-only", commit]);
        if (err != null) return ([], err);
        var list = new List<JsonObject>();
        var assistantsRoot = Agents.Home("assistants");
        foreach (var name in outNames.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (name.StartsWith('.')) continue;
            var (toml, terr) = GitOut(dir, ["show", commit + ":" + name + "/assistant.toml"]);
            if (terr != null) continue;
            var f = AssistantToml.Parse(toml);
            if (f.Name.Length == 0) continue;
            var o = new JsonObject
            {
                ["catalog"] = url,
                ["path"] = name,
                ["commit"] = commit,
                ["name"] = f.Name,
                ["agent"] = f.Agent,
            };
            if (f.Description.Length > 0) o["description"] = f.Description;
            if (f.Capabilities.Count > 0) o["capabilities"] = new JsonArray([.. f.Capabilities.Select(x => (JsonNode)JsonValue.Create(x))]);
            if (f.Requires.Count > 0) o["requires"] = new JsonArray([.. f.Requires.Select(x => (JsonNode)JsonValue.Create(x))]);
            if (f.Agents.Count > 0) o["agents"] = new JsonArray([.. f.Agents.Select(x => (JsonNode)JsonValue.Create(x))]);
            if (f.Icon.Length > 0) o["icon"] = f.Icon;
            // Already installed under its own folder name: the page shows
            // that instead of an Install button.
            if (Directory.Exists(Path.Combine(assistantsRoot, name))) o["installed"] = name;
            list.Add(o);
        }
        list.Sort((a, b) => string.CompareOrdinal(Json.Str(a["path"]), Json.Str(b["path"])));
        return (list, null);
    }

    // Install copies one assistant from a catalog into the assistants folder
    // and records it so the page lists it.
    public static (JsonObject? assistant, string? error) Install(Manager m, Assistants store, string url, string path, string dir, string agent)
    {
        var root = Agents.Home("assistants");
        if (dir.Length == 0) dir = path;
        if (!Regex.IsMatch(dir, "^[a-z0-9][a-z0-9-]*$"))
        {
            return (null, "folder: lowercase letters, digits and dashes");
        }
        var target = Path.Combine(root, dir);
        if (Directory.Exists(target)) return (null, $"{dir} already exists");
        var (clone, commit, error) = Fetch(url);
        if (error != null) return (null, error);
        var (tree, terr) = GitOut(clone, ["ls-tree", "-r", "-z", commit, "--", path + "/"]);
        if (terr != null) return (null, terr);
        var files = new List<(string rel, byte[] data)>();
        foreach (var entry in tree.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = entry.IndexOf('\t');
            if (tab < 0) continue;
            var meta = entry[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var name = entry[(tab + 1)..];
            if (meta.Length < 3 || meta[1] != "blob" || meta[0] == "120000") continue;
            var rel = name.StartsWith(path + "/", StringComparison.Ordinal) ? name[(path.Length + 1)..] : name;
            if (rel.Contains("..") || Path.IsPathRooted(rel)) return (null, "the catalog names a file outside the assistant's folder");
            if (!IsDefinitionFile(rel)) continue;
            var bytes = GitBytesOut(clone, ["show", commit + ":" + name]);
            if (bytes == null) continue;
            files.Add((rel, bytes));
        }
        if (files.Count == 0) return (null, $"the catalog has no assistant \"{path}\"");
        var tomlFile = files.FirstOrDefault(f => f.rel == "assistant.toml");
        var f = tomlFile.data != null ? AssistantToml.Parse(Encoding.UTF8.GetString(tomlFile.data)) : new AssistantToml();
        if (agent.Length > 0 && f.Agents.Count > 0 && !f.Agents.Contains(agent))
        {
            return (null, $"its author made it for {string.Join(" and ", f.Agents)}");
        }
        Directory.CreateDirectory(target);
        foreach (var (rel, data) in files)
        {
            var to = Path.Combine(target, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.WriteAllBytes(to, data);
        }
        if (!File.Exists(Path.Combine(target, "CLAUDE.md")))
        {
            File.WriteAllText(Path.Combine(target, "CLAUDE.md"), "@AGENTS.md\n");
        }
        var chosen = agent.Length > 0 ? agent : f.Agent;
        var patch = new JsonObject
        {
            ["name"] = f.Name,
            ["agent"] = chosen,
            ["sessions"] = "per-task",
            ["memory"] = "state",
            ["enabled"] = true,
            ["ready"] = true,
            ["icon"] = f.Icon.Length > 0 ? f.Icon : "moss",
        };
        if (f.Description.Length > 0) patch["description"] = f.Description;
        if (f.Capabilities.Count > 0) patch["capabilities"] = new JsonArray([.. f.Capabilities.Select(x => (JsonNode)JsonValue.Create(x))]);
        if (f.Requires.Count > 0) patch["requires"] = new JsonArray([.. f.Requires.Select(x => (JsonNode)JsonValue.Create(x))]);
        // The record is made first: Patch only edits an assistant that is there.
        store.Ensure(dir);
        store.Patch(dir, patch);
        // The lock names where it came from and the digest of each file as
        // that commit has it: the base of the next update and of "changed
        // here" (catalog.go's writeLock).
        try
        {
            var lockRoot = Agents.Home("assistants");
            var lockMap = CatalogLock.Read(lockRoot);
            var entry = new CatalogLock.Entry { Catalog = url, Path = path, Commit = commit };
            foreach (var (rel, data) in files) entry.Files[rel] = CatalogUpdate.Digest(data);
            lockMap[dir] = entry;
            CatalogLock.Write(lockRoot, lockMap);
        }
        catch (Exception)
        {
            // The assistant is installed; a lock that could not be written
            // only means its update cannot be checked.
        }
        return (store.Ensure(dir), null);
    }

    // IsDefinitionFile: the files an assistant's definition is made of, the
    // ones a catalog distributes (defs.go's definitionFile/generatedFile).
    public static bool IsDefinitionFile(string rel)
    {
        rel = rel.Replace('\\', '/');
        if (rel.StartsWith("./", StringComparison.Ordinal)) rel = rel[2..];
        if (rel.Contains("/__pycache__/", StringComparison.Ordinal) || rel.EndsWith(".pyc", StringComparison.Ordinal) || rel.EndsWith("/.DS_Store", StringComparison.Ordinal)) return false;
        if (rel is "CLAUDE.md" or "AGENTS.override.md" or ".claude/skills" or ".claude/SKILLS.md") return false;
        if (rel.StartsWith(".claude/skills/", StringComparison.Ordinal)) return false;
        if (rel is "assistant.toml" or "AGENTS.md" or "config.example.toml" or "icon.png" or ".gitignore" or ".claude/settings.json") return true;
        return rel.StartsWith("tools/", StringComparison.Ordinal)
            || rel.StartsWith(".agents/", StringComparison.Ordinal)
            || rel.StartsWith("examples/", StringComparison.Ordinal);
    }

    internal static (string output, string? error) GitOut(string dir, string[] args)
    {
        var (ok, outText, errText) = Run(dir, args);
        return ok ? (outText, null) : (outText, errText.Length > 0 ? errText : "git failed");
    }

    internal static byte[]? GitBytesOut(string dir, string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "git",
                WorkingDirectory = dir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
            using var p = Process.Start(psi)!;
            using var ms = new MemoryStream();
            p.StandardOutput.BaseStream.CopyTo(ms);
            p.WaitForExit();
            return p.ExitCode == 0 ? ms.ToArray() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static (bool ok, string output, string error) Run(string dir, string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "git",
                WorkingDirectory = dir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
            using var p = Process.Start(psi)!;
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(120_000))
            {
                try { p.Kill(true); } catch (Exception) { }
                return (false, "", "git timed out");
            }
            return (p.ExitCode == 0, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
        }
        catch (Exception ex)
        {
            return (false, "", ex.Message);
        }
    }
}

// AssistantToml reads the top-level fields of an assistant.toml that the
// catalog listing shows: name, description, agent(s), icon, capabilities,
// requires. A small reader, not a general TOML parser: it reads the leading
// key/value block and stops at the first [section].
internal sealed class AssistantToml
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Agent { get; set; } = "";
    public string Icon { get; set; } = "";
    public List<string> Agents { get; set; } = [];
    public List<string> Capabilities { get; set; } = [];
    public List<string> Requires { get; set; } = [];

    public static AssistantToml Parse(string text)
    {
        var f = new AssistantToml();
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var i = 0;
        while (i < lines.Length)
        {
            var line = lines[i].Trim();
            i++;
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith('[')) break;
            var eq = line.IndexOf('=');
            if (eq < 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            // A multi-line array: gather until the closing bracket.
            if (value.StartsWith('[') && !value.Contains(']'))
            {
                var sb = new StringBuilder(value);
                while (i < lines.Length && !sb.ToString().Contains(']'))
                {
                    sb.Append(' ').Append(lines[i].Trim());
                    i++;
                }
                value = sb.ToString();
            }
            switch (key)
            {
                case "name": f.Name = Str(value); break;
                case "description": f.Description = Str(value); break;
                case "agent": f.Agent = Str(value); break;
                case "icon": f.Icon = Str(value); break;
                case "agents": f.Agents = List(value); break;
                case "capabilities": f.Capabilities = List(value); break;
                case "requires": f.Requires = List(value); break;
            }
        }
        return f;
    }

    private static string Str(string v)
    {
        v = v.Trim();
        if (v.StartsWith('"'))
        {
            var end = v.LastIndexOf('"');
            return end > 0 ? v[1..end].Replace("\\\"", "\"").Replace("\\\\", "\\") : v[1..];
        }
        if (v.StartsWith('\''))
        {
            var end = v.LastIndexOf('\'');
            return end > 0 ? v[1..end] : v[1..];
        }
        return v;
    }

    private static List<string> List(string v)
    {
        var outList = new List<string>();
        v = v.Trim();
        if (v.StartsWith('[')) v = v[1..];
        if (v.EndsWith(']')) v = v[..^1];
        foreach (var part in v.Split(','))
        {
            var s = part.Trim();
            if (s.Length == 0) continue;
            outList.Add(Str(s));
        }
        return outList;
    }
}
