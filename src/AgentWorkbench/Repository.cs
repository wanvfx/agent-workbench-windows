using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentWorkbench;

// The user's own repository of assistants on a new computer (repo_clone.go).
// Setting up makes a fresh folder with Moss only; the user's assistants are in
// their private repository elsewhere. UseRepository makes that repository this
// computer's in place: the folder stays where it is, so sessions working in it
// carry on, and what was here is kept on a local branch. An empty remote gets
// this folder pushed to it instead.
//
// Windows keeps its assistant records in the store, so after a clone or a
// branch switch the folders of the repository are imported as records.
internal static class Repository
{
    // CloneUrl checks a repository's address: one line, not an option, and
    // without a password or token in it (it would be kept in .git/config and
    // shown in messages): git's sign-in holds those.
    public static string? CloneUrl(string raw)
    {
        raw = raw.Trim();
        if (raw.Length == 0 || raw.StartsWith('-') || raw.Contains(' ') || raw.Contains('\t') || raw.Contains('\n') || raw.Contains('\r'))
        {
            return "give the repository's git address, like https://github.com/you/assistants.git";
        }
        if ((raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                var u = new Uri(raw);
                if (u.UserInfo.Length > 0)
                {
                    return "leave the sign-in out of the address (git keeps it: gh auth login, then gh auth setup-git)";
                }
            }
            catch (UriFormatException)
            {
                return "that is not a git address";
            }
        }
        return null;
    }

    private static (string output, string? error) Git(string dir, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo("git")
            {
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
                return ("", "git timed out");
            }
            var output = outTask.GetAwaiter().GetResult();
            var error = errTask.GetAwaiter().GetResult().Trim();
            return p.ExitCode == 0 ? (output, null) : (output, error.Length > 0 ? error : "git failed");
        }
        catch (Exception ex)
        {
            return ("", ex.Message);
        }
    }

    // UseRepository makes the repository at url this computer's repository of
    // assistants. Not set up yet: it is cloned to ~/assistants. Set up: it
    // becomes the remote, and its default branch replaces what is here, which
    // a local branch keeps. An empty remote gets this folder instead. A
    // repository that already has another remote is left alone.
    public static (JsonObject? result, string? error) Use(Manager m, Assistants assistants, string rawUrl)
    {
        var url = CloneUrl(rawUrl);
        if (url != null) return (null, url);
        var root = Agents.Home("assistants");
        var outObj = new JsonObject { ["root"] = root };
        var hasFiles = Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any();
        if (!hasFiles)
        {
            var (cloned, cerr) = CloneAndSetUp(m, assistants, rawUrl, root, outObj);
            if (cerr != null) return (null, cerr);
            return (cloned, null);
        }
        if (!Directory.Exists(root)) return (null, $"the assistants folder {root} is missing: set assistants up again");
        var (have, herr) = Git(root, "remote", "get-url", "origin");
        if (herr == null)
        {
            if (!string.Equals(have.Trim(), rawUrl.Trim(), StringComparison.Ordinal))
            {
                return (null, $"the assistants repository already uses {have.Trim()}: bring that one's changes in with git pull there");
            }
            outObj["already"] = true;
            return (After(m, assistants, root, outObj), null);
        }
        var (_, addErr) = Git(root, "remote", "add", "origin", rawUrl);
        if (addErr != null) return (null, addErr);
        var (_, fetchErr) = Git(root, "fetch", "-q", "origin");
        if (fetchErr != null)
        {
            Git(root, "remote", "remove", "origin");
            return (null, $"could not fetch {rawUrl} (a private repository needs git's sign-in on this computer: gh auth login, then gh auth setup-git): {fetchErr}");
        }
        var (branch, branchErr) = RemoteBranch(root);
        if (branchErr != null)
        {
            Git(root, "remote", "remove", "origin");
            return (null, branchErr);
        }
        if (branch.Length == 0)
        {
            // An empty repository: it becomes this one's backup.
            var (_, pushErr) = Git(root, "push", "-u", "origin", "HEAD");
            if (pushErr != null)
            {
                Git(root, "remote", "remove", "origin");
                return (null, pushErr);
            }
            outObj["pushed"] = true;
            return (After(m, assistants, root, outObj), null);
        }
        var (kept, switchErr) = SwitchTo(root, rawUrl, branch);
        if (switchErr != null)
        {
            Git(root, "remote", "remove", "origin");
            return (null, switchErr);
        }
        outObj["kept"] = kept;
        outObj["branch"] = branch;
        return (After(m, assistants, root, outObj), null);
    }

    // CloneAndSetUp clones url to the assistants folder; the folders it brings
    // are imported as records.
    private static (JsonObject? result, string? error) CloneAndSetUp(Manager m, Assistants assistants, string url, string root, JsonObject outObj)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(root)!);
        var (_, cloneErr) = Git(Path.GetDirectoryName(root)!, "clone", "-q", "--", url, root);
        if (cloneErr != null)
        {
            return (null, $"could not clone {url} (a private repository needs git's sign-in on this computer: gh auth login, then gh auth setup-git): {cloneErr}");
        }
        var (branch, _) = RemoteBranch(root);
        if (branch.Length > 0) outObj["branch"] = branch;
        return (After(m, assistants, root, outObj), null);
    }

    // SwitchTo keeps what the repository has on a local branch and checks out
    // origin's branch in its place; on failure it puts the repository back as
    // it was.
    private static (string kept, string? error) SwitchTo(string root, string url, string branch)
    {
        var (wasOut, _) = Git(root, "symbolic-ref", "-q", "--short", "HEAD");
        var was = wasOut.Trim();
        var (headOut, _) = Git(root, "rev-parse", "-q", "--verify", "HEAD");
        var head = headOut.Trim();
        var (kept, committed, keepErr) = KeepLocal(root, url);
        if (keepErr != null) return ("", keepErr);
        var (_, coErr) = Git(root, "checkout", "-q", "-f", "-B", branch, "origin/" + branch);
        string? err = coErr;
        if (err == null) (_, err) = Git(root, "branch", "-q", "--set-upstream-to", "origin/" + branch);
        if (err == null || kept.Length == 0 || was.Length == 0) return (kept, err);
        // The old branch at what was kept, then the commit keepLocal made
        // undone (its changes stay in the folder), and no kept branch.
        Git(root, "checkout", "-q", "-f", "-B", was, kept);
        if (committed && head.Length > 0) Git(root, "reset", "-q", head);
        Git(root, "branch", "-q", "-D", kept);
        return ("", err);
    }

    // RemoteBranch is origin's default branch, "" for an empty repository.
    private static (string branch, string? error) RemoteBranch(string root)
    {
        var (refs, err) = Git(root, "ls-remote", "--symref", "origin", "HEAD");
        if (err != null) return ("", err);
        foreach (var line in refs.Split('\n'))
        {
            var t = line.Trim();
            if (!t.StartsWith("ref: refs/heads/", StringComparison.Ordinal)) continue;
            var rest = t["ref: refs/heads/".Length..];
            var tab = rest.IndexOf('\t');
            if (tab > 0) return (rest[..tab], null);
        }
        var (heads, _) = Git(root, "branch", "-r", "--list", "origin/*");
        if (heads.Trim().Length > 0) return ("", "the repository has branches but no default branch");
        return ("", null);
    }

    // KeepLocal commits what the repository has and keeps it on a local
    // branch, which is never pushed.
    private static (string kept, bool committed, string? error) KeepLocal(string root, string url)
    {
        var (_, addErr) = Git(root, "add", "-A");
        if (addErr != null) return ("", false, addErr);
        var committed = false;
        var (_, diffErr) = Git(root, "diff", "--cached", "--quiet");
        if (diffErr != null)
        {
            var (_, commitErr) = Git(root, "-c", "user.name=Agent Workbench", "-c", "user.email=agent-workbench@localhost", "commit", "-q", "-m", "Assistants on this computer before using " + url);
            if (commitErr != null)
            {
                Git(root, "reset", "-q");
                return ("", false, commitErr);
            }
            committed = true;
        }
        var (_, verifyErr) = Git(root, "rev-parse", "-q", "--verify", "HEAD");
        if (verifyErr != null) return ("", committed, null);
        var kept = "before-clone-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var (_, branchErr) = Git(root, "branch", kept, "HEAD");
        if (branchErr != null)
        {
            if (committed) Git(root, "reset", "-q", "HEAD~1");
            return ("", false, branchErr);
        }
        return (kept, committed, null);
    }

    // After imports the folders of the repository as assistant records (this
    // client keeps them in the store, not in files), then names what is there
    // and which installed assistants miss a definition file.
    private static JsonObject After(Manager m, Assistants assistants, string root, JsonObject outObj)
    {
        Import(assistants, root);
        var names = new JsonArray();
        foreach (var a in assistants.All())
        {
            var name = Json.Str(a["name"]);
            if (name.Length > 0) names.Add(name);
        }
        outObj["assistants"] = names;
        var missing = MissingDefinitions(root);
        if (missing.Count > 0) outObj["missing"] = new JsonArray([.. missing.Select(x => (JsonNode)JsonValue.Create(x))]);
        outObj["root"] = root;
        return outObj;
    }

    // Import makes a record for each assistant folder the repository has
    // (assistant.toml), leaving records already here as the user has them.
    public static void Import(Assistants assistants, string root)
    {
        if (!Directory.Exists(root)) return;
        var existing = new HashSet<string>(assistants.All().Select(a => Json.Str(a["dir"])), StringComparer.OrdinalIgnoreCase);
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            var name = Path.GetFileName(dir);
            if (name.Length == 0 || name.StartsWith('.')) continue;
            var toml = Path.Combine(dir, "assistant.toml");
            if (!File.Exists(toml)) continue;
            if (existing.Contains(name)) continue;
            AssistantToml f;
            try { f = AssistantToml.Parse(File.ReadAllText(toml)); }
            catch (Exception) { continue; }
            if (f.Name.Length == 0) continue;
            var patch = new JsonObject
            {
                ["name"] = f.Name,
                ["agent"] = f.Agent,
                ["sessions"] = "per-task",
                ["memory"] = "state",
                ["enabled"] = true,
                ["ready"] = true,
                ["icon"] = f.Icon.Length > 0 ? f.Icon : "moss",
            };
            if (f.Description.Length > 0) patch["description"] = f.Description;
            if (f.Capabilities.Count > 0) patch["capabilities"] = new JsonArray([.. f.Capabilities.Select(x => (JsonNode)JsonValue.Create(x))]);
            if (f.Requires.Count > 0) patch["requires"] = new JsonArray([.. f.Requires.Select(x => (JsonNode)JsonValue.Create(x))]);
            assistants.Ensure(name);
            assistants.Patch(name, patch);
        }
    }

    // MissingDefinitions: installed assistants whose definition file is gone
    // (the repository on another computer carries only the user's files).
    public static List<string> MissingDefinitions(string root)
    {
        var outList = new List<string>();
        if (root.Length == 0) return outList;
        var lockMap = CatalogLock.Read(root);
        foreach (var kv in lockMap)
        {
            var dir = Path.Combine(root, kv.Key);
            if (!Directory.Exists(dir)) continue;
            foreach (var rel in kv.Value.Files.Keys)
            {
                if (!File.Exists(Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar))))
                {
                    outList.Add(kv.Key);
                    break;
                }
            }
        }
        outList.Sort(StringComparer.Ordinal);
        return outList;
    }
}