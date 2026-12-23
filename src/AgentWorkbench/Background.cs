using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// A background run of an assistant (assistant_background.go): nobody is
// there to answer it, so it is told so first; when it ends, what it wrote in
// its own state/, drafts/ and log.md (and the shared wiki) is committed in
// the repository of assistants, and anything it changed outside those is put
// back. A change that made a commit can be undone with git revert.
internal static class Background
{
    // What every background run is told first: nobody is there to answer.
    public const string Preamble =
        "You are running in the background: no one reads this conversation or can answer a question. Do not ask; do what you can and leave the rest in state/loops.md for the user. Only change your own state/, drafts/ and log.md (and the shared wiki, if you keep it): the workbench undoes changes to any other file. It commits your changes when you finish. End your answer with one line, starting \"Summary:\", that says what you changed.\n\n";

    // Where a background run may write.
    public static List<string> Allowed(string dir) =>
        [$"{dir}/state/", $"{dir}/drafts/", $"{dir}/log.md", "shared/wiki/"];

    private static (string output, string? error) Git(string root, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo("git")
            {
                WorkingDirectory = root,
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
            var err = errTask.GetAwaiter().GetResult().Trim();
            return p.ExitCode == 0 ? (output, null) : (output, err.Length > 0 ? err : "git failed");
        }
        catch (Exception ex)
        {
            return ("", ex.Message);
        }
    }

    // SummaryOf: the last line starting "Summary:", else the last line.
    public static string SummaryOf(string output)
    {
        var lines = output.Trim().Split('\n');
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            var l = lines[i].Trim();
            if (l.StartsWith("Summary:", StringComparison.Ordinal))
            {
                var s = l["Summary:".Length..].Trim();
                return s.Length > 300 ? s[..300] + "…" : s;
            }
        }
        var last = lines.Length > 0 ? lines[^1].Trim() : "";
        return last.Length > 300 ? last[..300] + "…" : last;
    }

    // Finish ends a background run: what it wrote where it may is committed,
    // what it changed elsewhere is put back and named in blocked. The change
    // is saved.
    public static void Finish(Store store, JsonObject change, string? rootOverride = null)
    {
        var root = rootOverride ?? Agents.Home("assistants");
        var dir = Json.Str(change["assistant"]);
        var title = Json.Str(change["title"]);
        var kind = Json.Str(change["kind"]);
        try
        {
            var (inside, _) = Git(root, "rev-parse", "--is-inside-work-tree");
            if (!inside.Trim().Equals("true", StringComparison.OrdinalIgnoreCase))
            {
                // No repository of assistants: nothing to commit or undo.
                change["status"] = "done";
                change["finished"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
                store.SaveChange(change);
                return;
            }
            var allowed = Allowed(dir);
            // The record an ingest reads, written for it just before, is part
            // of what its commit includes (assistant_background.go's extra).
            var source = Json.Str(change["source"]);
            if (source.Length > 0) allowed.Add($"{dir}/{source}");
            var (statusOut, _) = Git(root, "status", "--porcelain=v1", "-z", "--untracked-files=all");
            var entries = statusOut.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            var own = new List<string>();
            var outside = new List<string>();
            foreach (var e in entries)
            {
                if (e.Length < 4) continue;
                var code = e[..2];
                var path = e[3..];
                if (path.Contains(" -> ")) path = path[(path.IndexOf(" -> ", StringComparison.Ordinal) + 4)..];
                var rel = path.Replace('\\', '/');
                var ok = allowed.Any(a => rel == a || (a.EndsWith('/') && rel.StartsWith(a, StringComparison.Ordinal)));
                if (ok) own.Add(rel); else outside.Add((code.Trim() == "??" ? "??" : "M") + "\n" + rel);
            }
            // Put back what a background run may not change.
            var blocked = new List<string>();
            foreach (var item in outside)
            {
                var nl = item.IndexOf('\n');
                var code = item[..nl];
                var rel = item[(nl + 1)..];
                if (code == "??")
                {
                    try { File.Delete(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))); blocked.Add(rel); } catch (Exception) { }
                }
                else
                {
                    var (_, err) = Git(root, "checkout", "--", rel);
                    if (err == null) blocked.Add(rel);
                }
            }
            string? error = null;
            if (blocked.Count > 0)
            {
                error = "it changed files a background run may not change, which were undone: " + string.Join(", ", blocked);
            }
            // Commit what it wrote where it may.
            if (own.Count > 0)
            {
                var addArgs = new List<string> { "add", "--" };
                addArgs.AddRange(own);
                var (_, addErr) = Git(root, [.. addArgs]);
                if (addErr == null)
                {
                    var (_, commitErr) = Git(root, "-c", "user.name=Agent Workbench", "-c", "user.email=agent-workbench@localhost", "commit", "-q", "-m", $"{kind}: {title}");
                    if (commitErr == null)
                    {
                        var (head, _) = Git(root, "rev-parse", "HEAD");
                        change["commit"] = head.Trim();
                        var (names, _) = Git(root, "show", "--name-only", "--format=", "HEAD");
                        var files = names.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                        if (files.Count > 0) change["files"] = new JsonArray([.. files.Select(x => (JsonNode)JsonValue.Create(x))]);
                    }
                    else if (error == null)
                    {
                        error = "commit: " + commitErr;
                    }
                }
            }
            if (blocked.Count > 0) change["blocked"] = new JsonArray([.. blocked.Select(x => (JsonNode)JsonValue.Create(x))]);
            change["status"] = error == null ? "done" : "failed";
            if (error != null) change["error"] = error;
            change["finished"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
            store.SaveChange(change);
        }
        catch (Exception ex)
        {
            change["status"] = "failed";
            change["error"] = ex.Message;
            change["finished"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
            store.SaveChange(change);
        }
    }

    // Undo reverts a change's commit (git revert): only its own files are
    // reverted; other work stays as it is, uncommitted.
    public static (JsonObject? change, string? error) Undo(Store store, string id, string? rootOverride = null)
    {
        var change = store.GetChange(id);
        if (change == null) return (null, "no such change");
        var status = Json.Str(change["status"]);
        var commit = Json.Str(change["commit"]);
        if ((status != "done" && status != "failed") || commit.Length == 0)
        {
            return (change, "this change made no commit to undo");
        }
        var root = rootOverride ?? Agents.Home("assistants");
        if (change["files"] is JsonArray files && files.Count > 0)
        {
            var paths = files.Select(f => Json.Str(f)).Where(p => p.Length > 0).ToArray();
            var (porcelain, _) = Git(root, ["status", "--porcelain", "--", .. paths]);
            if (porcelain.Trim().Length > 0)
            {
                var first = porcelain.Trim().Split('\n')[0].Trim();
                var space = first.IndexOf(' ');
                var name = space >= 0 ? first[(space + 1)..].Trim() : first;
                return (change, $"could not undo it: {name} changed since and is not committed");
            }
        }
        var (_, revertErr) = Git(root, "-c", "user.name=Agent Workbench", "-c", "user.email=agent-workbench@localhost", "revert", "--no-edit", commit);
        if (revertErr != null)
        {
            Git(root, "revert", "--abort");
            return (change, $"could not undo it: later changes touch the same lines ({revertErr})");
        }
        var (head, _) = Git(root, "rev-parse", "HEAD");
        change["status"] = "undone";
        change["reverted"] = head.Trim();
        store.SaveChange(change);
        return (change, null);
    }

    // EndOpen fails the runs a stop of the workbench cut short.
    public static void EndOpen(Store store)
    {
        foreach (var change in store.Changes(50))
        {
            if (Json.Str(change["status"]) != "running") continue;
            change["status"] = "failed";
            change["error"] = "the workbench stopped during the run";
            change["finished"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
            store.SaveChange(change);
        }
    }
}
