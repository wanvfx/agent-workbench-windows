using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// The lock file of installed assistants (catalog.go's assistants.lock.toml):
// where each came from, at which commit, and the digest of each definition
// file as that commit has it. Kept beside the assistants, in the same TOML
// shape the Go workbench writes, so both read the same repository.
internal static class CatalogLock
{
    public const string FileName = "assistants.lock.toml";

    private const string Header =
        "# The assistants installed from a catalog (Agent Workbench): where\n" +
        "# each came from and the digest of each definition file there. A file that\n" +
        "# still matches is not committed in this repository; Agent Workbench puts it\n" +
        "# back from the catalog when it is missing.\n\n";

    public sealed class Entry
    {
        public string Catalog { get; set; } = "";
        public string Path { get; set; } = "";
        public string Commit { get; set; } = "";
        public Dictionary<string, string> Files { get; set; } = new(StringComparer.Ordinal);
    }

    public static Dictionary<string, Entry> Read(string root)
    {
        var map = new Dictionary<string, Entry>(StringComparer.Ordinal);
        if (root.Length == 0) return map;
        var file = System.IO.Path.Combine(root, FileName);
        if (!File.Exists(file)) return map;
        string[] lines;
        try { lines = File.ReadAllLines(file); }
        catch (Exception) { return map; }
        Entry? cur = null;
        var inFiles = false;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var name = line[1..^1].Trim();
                var parts = SplitKey(name);
                if (parts.Count >= 2 && parts[0] == "assistants")
                {
                    var dir = parts[1];
                    if (parts.Count == 2)
                    {
                        cur = new Entry();
                        map[dir] = cur;
                        inFiles = false;
                    }
                    else if (parts.Count == 3 && parts[2] == "files" && map.TryGetValue(dir, out var e))
                    {
                        cur = e;
                        inFiles = true;
                    }
                    else
                    {
                        cur = null;
                        inFiles = false;
                    }
                }
                else
                {
                    cur = null;
                    inFiles = false;
                }
                continue;
            }
            var eq = line.IndexOf('=');
            if (eq < 0 || cur == null) continue;
            var key = Unquote(line[..eq].Trim());
            var val = Unquote(line[(eq + 1)..].Trim());
            if (inFiles)
            {
                cur.Files[key] = val;
            }
            else
            {
                switch (key)
                {
                    case "catalog": cur.Catalog = val; break;
                    case "path": cur.Path = val; break;
                    case "commit": cur.Commit = val; break;
                }
            }
        }
        return map;
    }

    public static void Write(string root, Dictionary<string, Entry> map)
    {
        var sb = new StringBuilder(Header);
        foreach (var kv in map.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            var dir = Key(kv.Key);
            var e = kv.Value;
            sb.Append("[assistants.").Append(dir).Append("]\n");
            sb.Append("  catalog = ").Append(Quote(e.Catalog)).Append('\n');
            sb.Append("  path = ").Append(Quote(e.Path)).Append('\n');
            sb.Append("  commit = ").Append(Quote(e.Commit)).Append('\n');
            if (e.Files.Count > 0)
            {
                sb.Append("  [assistants.").Append(dir).Append(".files]\n");
                foreach (var f in e.Files.OrderBy(f => f.Key, StringComparer.Ordinal))
                {
                    sb.Append("    ").Append(Quote(f.Key)).Append(" = ").Append(Quote(f.Value)).Append('\n');
                }
            }
            sb.Append('\n');
        }
        Directory.CreateDirectory(root);
        File.WriteAllText(System.IO.Path.Combine(root, FileName), sb.ToString(), new UTF8Encoding(false));
    }

    private static string Key(string k) => k.All(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-') ? k : Quote(k);

    private static string Quote(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (var ch in s)
        {
            switch (ch)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default: sb.Append(ch); break;
            }
        }
        return sb.Append('"').ToString();
    }

    private static string Unquote(string s)
    {
        if (s.Length >= 2 && s[0] == '"' && s[^1] == '"')
        {
            var sb = new StringBuilder();
            for (var i = 1; i < s.Length - 1; i++)
            {
                if (s[i] == '\\' && i + 1 < s.Length - 1)
                {
                    i++;
                    sb.Append(s[i] switch { 'n' => '\n', 'r' => '\r', 't' => '\t', '\\' => '\\', '"' => '"', _ => s[i] });
                }
                else sb.Append(s[i]);
            }
            return sb.ToString();
        }
        if (s.Length >= 2 && s[0] == '\'' && s[^1] == '\'') return s[1..^1];
        return s;
    }

    private static List<string> SplitKey(string s)
    {
        var parts = new List<string>();
        var cur = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < s.Length; i++)
        {
            var ch = s[i];
            if (ch == '"' && (i == 0 || s[i - 1] != '\\')) { quoted = !quoted; continue; }
            if (ch == '.' && !quoted)
            {
                parts.Add(cur.ToString());
                cur.Clear();
                continue;
            }
            cur.Append(ch);
        }
        if (cur.Length > 0) parts.Add(cur.ToString());
        return parts;
    }
}

// Updating an installed assistant from its catalog (catalog_update.go): what
// updating would do, file by file, and with apply, doing it. A file the user
// changed is merged with the catalog's change (git merge-file, the locked
// version as the base); what does not merge is theirs to decide.
internal static class CatalogUpdate
{
    public sealed record FileInCatalog(string Rel, byte[] Data, bool Exec);

    public static string Digest(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    // Files reads an assistant's definition files from a catalog clone at a
    // commit.
    public static List<FileInCatalog> Files(string clone, string commit, string path)
    {
        var list = new List<FileInCatalog>();
        var (tree, err) = Catalogs.GitOut(clone, ["ls-tree", "-r", "-z", commit, "--", path + "/"]);
        if (err != null) throw new InvalidOperationException(err);
        foreach (var entry in tree.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = entry.IndexOf('\t');
            if (tab < 0) continue;
            var meta = entry[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var name = entry[(tab + 1)..];
            if (meta.Length < 3 || meta[1] != "blob" || meta[0] == "120000") continue;
            var rel = name.StartsWith(path + "/", StringComparison.Ordinal) ? name[(path.Length + 1)..] : name;
            if (rel.Contains("..", StringComparison.Ordinal) || System.IO.Path.IsPathRooted(rel)) continue;
            if (!Catalogs.IsDefinitionFile(rel)) continue;
            var data = Catalogs.GitBytesOut(clone, ["show", commit + ":" + name]);
            if (data == null) continue;
            list.Add(new FileInCatalog(rel, data, meta[0] == "100755"));
        }
        return list;
    }

    // Update says what updating dir from its catalog does and, with apply,
    // does it. choices maps a conflicting file to "theirs" (take the
    // catalog's) or "mine" (keep the user's). expect, when set, is the commit
    // the user was shown: a catalog that moved on since is refused.
    public static JsonObject Run(string dir, bool apply, JsonObject? choices, string expect)
    {
        var root = Agents.Home("assistants");
        var lockMap = CatalogLock.Read(root);
        if (!lockMap.TryGetValue(dir, out var e))
        {
            throw new InvalidOperationException($"{dir} was not installed from a catalog");
        }
        var u = new JsonObject { ["dir"] = dir, ["catalog"] = e.Catalog, ["from"] = e.Commit };
        var (clone, head, error) = Catalogs.Fetch(e.Catalog);
        if (error != null) throw new InvalidOperationException(error);
        if (head == e.Commit) return u;
        if (apply && expect.Length > 0 && expect != head)
        {
            throw new InvalidOperationException($"the catalog has changed since you looked (now {Short(head)}): check for updates again");
        }
        List<FileInCatalog> theirs;
        try { theirs = Files(clone, head, e.Path); }
        catch (Exception ex) { throw new InvalidOperationException($"the catalog no longer has {e.Path}: {ex.Message}"); }
        if (theirs.Count == 0) throw new InvalidOperationException($"the catalog no longer has {e.Path}");
        var baseline = Files(clone, e.Commit, e.Path);
        var baseOf = baseline.ToDictionary(f => f.Rel, StringComparer.Ordinal);
        var theirsOf = theirs.ToDictionary(f => f.Rel, StringComparer.Ordinal);
        var names = baseOf.Keys.Union(theirsOf.Keys).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var path = System.IO.Path.Combine(root, dir);
        var steps = new List<(string rel, byte[]? write, bool exec, bool remove)>();
        var files = new JsonArray();
        foreach (var rel in names)
        {
            baseOf.TryGetValue(rel, out var b);
            theirsOf.TryGetValue(rel, out var t);
            var inBase = b != null;
            var inNew = t != null;
            if (inBase && inNew && b!.Data.AsSpan().SequenceEqual(t!.Data) && b.Exec == t.Exec) continue;
            var minePath = System.IO.Path.Combine(path, rel.Replace('/', System.IO.Path.DirectorySeparatorChar));
            byte[]? mine = null;
            try { if (File.Exists(minePath)) mine = File.ReadAllBytes(minePath); } catch (Exception) { }
            var changed = mine != null && e.Files.TryGetValue(rel, out var lockedDigest) && Digest(mine) != lockedDigest;
            var f = new JsonObject { ["rel"] = rel, ["runs"] = RunsCode(rel) || (rel == "assistant.toml" && inBase && inNew && CommandsChanged(b!.Data, t!.Data)) };
            string result;
            if (inNew && !inBase)
            {
                if (mine == null)
                {
                    result = "add";
                    steps.Add((rel, t!.Data, t.Exec, false));
                }
                else if (mine.AsSpan().SequenceEqual(t!.Data))
                {
                    result = "same";
                }
                else
                {
                    result = "conflict";
                    if (choices?[rel] is JsonValue cv && cv.TryGetValue<string>(out var pick) && pick == "theirs")
                        steps.Add((rel, t!.Data, t.Exec, false));
                }
            }
            else if (inBase && !inNew)
            {
                if (changed)
                {
                    result = "kept";
                }
                else
                {
                    result = "delete";
                    steps.Add((rel, null, false, true));
                }
            }
            else if (!changed)
            {
                result = "update";
                steps.Add((rel, t!.Data, t.Exec, false));
            }
            else
            {
                byte[] merged;
                int conflicts;
                try
                {
                    (merged, conflicts) = Merge(mine!, b!.Data, t!.Data);
                    if (mine!.Contains((byte)0) || t!.Data.Contains((byte)0)) conflicts = 1;
                }
                catch (Exception)
                {
                    merged = [];
                    conflicts = 1;
                }
                if (conflicts == 0)
                {
                    result = "merge";
                    steps.Add((rel, merged, t!.Exec, false));
                }
                else
                {
                    result = "conflict";
                    if (choices?[rel] is JsonValue cv2 && cv2.TryGetValue<string>(out var pick2) && pick2 == "theirs")
                        steps.Add((rel, t!.Data, t.Exec, false));
                }
            }
            f["result"] = result;
            if (result == "conflict")
            {
                var (baseRel, theirsRel) = SaveVersions(dir, rel, b?.Data, t?.Data);
                f["base"] = baseRel;
                f["theirs"] = theirsRel;
            }
            files.Add(f);
        }
        u["commit"] = head;
        if (files.Count > 0) u["files"] = files;
        if (!apply) return u;
        foreach (var (rel, write, exec, remove) in steps)
        {
            var to = System.IO.Path.Combine(path, rel.Replace('/', System.IO.Path.DirectorySeparatorChar));
            if (remove)
            {
                try { if (File.Exists(to)) File.Delete(to); } catch (Exception) { }
                continue;
            }
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(to)!);
            File.WriteAllBytes(to, write!);
        }
        // The catalog's new versions are the base of the next update.
        e.Commit = head;
        e.Files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in theirs) e.Files[f.Rel] = Digest(f.Data);
        lockMap[dir] = e;
        CatalogLock.Write(root, lockMap);
        Pending.TryRemove(dir, out _);
        u["applied"] = true;
        return u;
    }

    public static string Short(string commit) => commit.Length > 7 ? commit[..7] : commit;

    // SaveVersions keeps a conflicting file's two catalog versions in the
    // data directory, where the user or an agent merges them.
    private static (string baseRel, string theirsRel) SaveVersions(string dir, string rel, byte[]? baseData, byte[]? theirsData)
    {
        var merges = System.IO.Path.Combine(Paths.DataDir, "merges", dir);
        var relBase = rel + ".base";
        var relTheirs = rel + ".theirs";
        var basePath = System.IO.Path.Combine(merges, relBase.Replace('/', System.IO.Path.DirectorySeparatorChar));
        var theirsPath = System.IO.Path.Combine(merges, relTheirs.Replace('/', System.IO.Path.DirectorySeparatorChar));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(basePath)!);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(theirsPath)!);
        if (baseData != null) File.WriteAllBytes(basePath, baseData);
        if (theirsData != null) File.WriteAllBytes(theirsPath, theirsData);
        return ("merges/" + dir + "/" + relBase, "merges/" + dir + "/" + relTheirs);
    }

    // Merge is git merge-file: the user's file with the catalog's change
    // applied, the locked version as the base; conflicts is how many hunks
    // did not merge.
    private static (byte[] merged, int conflicts) Merge(byte[] mine, byte[] baseData, byte[] theirs)
    {
        var tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aw-merge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            var m = System.IO.Path.Combine(tmp, "mine");
            var b = System.IO.Path.Combine(tmp, "base");
            var t = System.IO.Path.Combine(tmp, "theirs");
            File.WriteAllBytes(m, mine);
            File.WriteAllBytes(b, baseData);
            File.WriteAllBytes(t, theirs);
            var psi = new ProcessStartInfo("git")
            {
                WorkingDirectory = tmp,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in new[] { "merge-file", "-p", "--quiet", m, b, t }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            using var ms = new MemoryStream();
            var copy = p.StandardOutput.BaseStream.CopyToAsync(ms);
            p.WaitForExit();
            copy.Wait();
            var code = p.ExitCode;
            if (code < 0) throw new InvalidOperationException("git merge-file failed");
            return (ms.ToArray(), code);
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch (Exception) { }
        }
    }

    private static bool RunsCode(string rel)
    {
        var r = rel.ToLowerInvariant();
        if (r.StartsWith("tools/", StringComparison.Ordinal)) return true;
        return r.EndsWith(".py", StringComparison.Ordinal) || r.EndsWith(".ps1", StringComparison.Ordinal)
            || r.EndsWith(".sh", StringComparison.Ordinal) || r.EndsWith(".bat", StringComparison.Ordinal)
            || r.EndsWith(".cmd", StringComparison.Ordinal) || r.EndsWith(".js", StringComparison.Ordinal)
            || r.EndsWith(".mjs", StringComparison.Ordinal) || r.EndsWith(".ts", StringComparison.Ordinal);
    }

    // CommandsChanged: a routine's command in assistant.toml changed, so the
    // update makes something run that did not before.
    private static bool CommandsChanged(byte[] a, byte[] b)
    {
        static string Commands(byte[] d)
        {
            var sb = new StringBuilder();
            foreach (var line in Encoding.UTF8.GetString(d).Replace("\r\n", "\n").Split('\n'))
            {
                var t = line.Trim();
                if (t.StartsWith("command", StringComparison.Ordinal) || t.StartsWith("run", StringComparison.Ordinal))
                    sb.Append(t).Append('\n');
            }
            return sb.ToString();
        }
        return Commands(a) != Commands(b);
    }

    // Pending holds what a background check found could be updated, per
    // assistant (checkUpdates).
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, JsonObject> Pending = new();

    // CheckUpdates fetches every catalog an assistant was installed from and
    // keeps what each could update.
    public static void CheckUpdates()
    {
        try
        {
            var root = Agents.Home("assistants");
            var lockMap = CatalogLock.Read(root);
            if (lockMap.Count == 0) return;
            foreach (var dir in lockMap.Keys)
            {
                try
                {
                    var u = Run(dir, false, null, "");
                    var commit = Json.Str(u["commit"]);
                    if (commit.Length > 0 && u["files"] is JsonArray { Count: > 0 })
                    {
                        Pending[dir] = u;
                    }
                    else
                    {
                        Pending.TryRemove(dir, out _);
                    }
                }
                catch (Exception)
                {
                    // A catalog that cannot be reached leaves the others be.
                }
            }
        }
        catch (Exception)
        {
            // A broken check must not take the client down.
        }
    }
}