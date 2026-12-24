using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace AgentWorkbench;

// A background run of an assistant (assistant_background.go): nobody is
// there to answer it, so it is told so first and runs once without a session
// the sidebar shows, limited to reading and editing files in the repository
// of assistants (Claude with only the file tools and no MCP servers; Codex in
// its workspace-write sandbox; agy's non-interactive print). When it ends,
// what it wrote in its own state/, drafts/ and log.md (and the shared wiki)
// is committed, anything it changed outside those is put back, and a change
// that made a commit can be undone with git revert.
internal static class Background
{
    // What every background run is told first: nobody is there to answer.
    public const string Preamble =
        "You are running in the background: no one reads this conversation or can answer a question. Do not ask; do what you can and leave the rest in state/loops.md for the user. Only change your own state/, drafts/ and log.md (and the shared wiki, if you keep it): the workbench undoes changes to any other file. It commits your changes when you finish. End your answer with one line, starting \"Summary:\", that says what you changed.\n\n";

    // How long a background run may take.
    public const int TimeoutMinutes = 15;

    // The only tools a background Claude has: --tools takes the others away
    // (acceptEdits and allow rules would still let Bash run simple commands).
    public const string Tools = "Read,Edit,Write,Glob,Grep";

    // The tools that change files: a background Claude has Edit and Write of
    // these; the others are named in case that changes.
    private static readonly HashSet<string> WriteTools = new(StringComparer.Ordinal) { "Edit", "Write", "MultiEdit", "NotebookEdit" };

    // Where a background run may write.
    public static List<string> Allowed(string dir) =>
        [$"{dir}/state/", $"{dir}/drafts/", $"{dir}/log.md", "shared/wiki/"];

    private static bool IsAllowed(string rel, List<string> allowed) =>
        allowed.Any(a => rel == a || (a.EndsWith('/') && rel.StartsWith(a, StringComparison.Ordinal)));

    // RepoRel turns a path a run wrote (absolute, or relative to the folder
    // it ran in) into one relative to the repository root; null when it is
    // outside the repository.
    public static string? RepoRel(string root, string path)
    {
        try
        {
            var full = path;
            if (!Path.IsPathRooted(full))
            {
                // A relative path is first tried beside the root, then inside it.
                var rootFull = Path.GetFullPath(root);
                var first = Path.GetFullPath(Path.Combine(rootFull, path));
                var rel1 = Path.GetRelativePath(rootFull, first).Replace('\\', '/');
                if (!rel1.StartsWith("..", StringComparison.Ordinal) && rel1 != ".") return rel1;
                return null;
            }
            var r = Path.GetRelativePath(root, Path.GetFullPath(full)).Replace('\\', '/');
            if (r == "." || r.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(r)) return null;
            return r;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // OnChange is told of every change saved (started, ended, undone): the
    // Server sets it to tell the page (the "assistant" event the page's
    // changes list reloads on).
    public static Action<JsonObject>? OnChange;

    // Save writes a change and tells the page about it.
    public static void Save(Store store, JsonObject change)
    {
        store.SaveChange(change);
        try { OnChange?.Invoke(change.DeepClone().AsObject()); }
        catch (Exception)
        {
            // Telling the page is best-effort.
        }
    }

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

    // What a background agent answered and the files it wrote.
    public sealed record AgentOut(string Text, List<string> Wrote, bool Known, string? Error);

    // RunAgent runs the assistant's agent once. Claude: stream-json names
    // every file its Edit and Write calls touch (Known); Codex: its output is
    // the last message, in the workspace-write sandbox (no network, writes
    // not named); agy: its non-interactive print.
    public static AgentOut RunAgent(string agent, string assistantDir, string root, string prompt, Options o)
    {
        var run = Agents.RunFor(agent);
        if (run == null) return new AgentOut("", [], false, $"{agent} is not installed");
        if (!Directory.Exists(assistantDir)) return new AgentOut("", [], false, "the assistant's folder is missing: " + assistantDir);
        var args = new List<string>();
        var codexOut = "";
        switch (agent)
        {
            case "codex":
                codexOut = Path.Combine(Path.GetTempPath(), "aw-background-" + Guid.NewGuid().ToString("N")[..10] + ".txt");
                args.AddRange(["exec", "--ephemeral", "--sandbox", "workspace-write", "--skip-git-repo-check", "--color", "never", "-C", assistantDir, "--add-dir", root, "-o", codexOut]);
                if (o.Model.Length > 0) { args.Add("-m"); args.Add(o.Model); }
                if (o.Effort.Length > 0) { args.Add("-c"); args.Add("model_reasoning_effort=" + JsonSerializerQuote(o.Effort)); }
                args.Add("-");
                break;
            case "agy":
                if (prompt.Length > 120 * 1024) return new AgentOut("", [], false, $"agy background prompt too large for --print ({prompt.Length} bytes, max {120 * 1024})");
                args.Add("--print=" + prompt);
                args.AddRange(["--output-format", "json", "--mode", "accept-edits", "--sandbox"]);
                if (!string.IsNullOrEmpty(root)) { args.Add("--add-dir"); args.Add(root); }
                if (o.Model.Length > 0) { args.Add("--model"); args.Add(o.Model); }
                if (o.Effort.Length > 0) { args.Add("--effort"); args.Add(o.Effort); }
                break;
            default:
                args.AddRange(["-p", "--no-session-persistence", "--output-format", "stream-json", "--verbose",
                    "--permission-mode", "acceptEdits", "--strict-mcp-config", "--mcp-config", "{\"mcpServers\":{}}",
                    "--add-dir", root, "--tools", Tools, "--allowedTools", Tools]);
                if (o.Model.Length > 0) { args.Add("--model"); args.Add(o.Model); }
                if (o.Effort.Length > 0) { args.Add("--effort"); args.Add(o.Effort); }
                break;
        }
        var psi = new ProcessStartInfo(run.Binary)
        {
            WorkingDirectory = assistantDir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (!string.IsNullOrEmpty(run.Env))
        {
            var eq = run.Env!.IndexOf('=');
            psi.Environment[run.Env[..eq]] = run.Env[(eq + 1)..];
        }
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        Process? p = null;
        try
        {
            p = Process.Start(psi);
        }
        catch (Exception ex)
        {
            return new AgentOut("", [], false, ex.Message);
        }
        if (p == null) return new AgentOut("", [], false, "could not start " + run.Binary);
        using var proc = p;
        if (agent != "agy")
        {
            try
            {
                proc.StandardInput.Write(prompt);
                proc.StandardInput.Close();
            }
            catch (Exception)
            {
                // The process ended before taking the prompt.
            }
        }
        var wrote = new List<string>();
        var last = "";
        var answer = "";
        var done = false;
        var raw = new StringBuilder();
        var errTask = Task.Run(() =>
        {
            try { return proc.StandardError.ReadToEnd(); } catch (Exception) { return ""; }
        });
        var readTask = Task.Run(() =>
        {
            try
            {
                if (agent is "claude" or "codebuddy")
                {
                    for (var line = proc.StandardOutput.ReadLine(); line != null; line = proc.StandardOutput.ReadLine())
                    {
                        if (line.Trim().Length == 0) continue;
                        if (Json.Parse(line) is not { } rec) continue;
                        switch (Json.Str(rec["type"]))
                        {
                            case "assistant":
                                if (rec["message"]?["content"] is not JsonArray items) break;
                                foreach (var item in items)
                                {
                                    var t = Json.Str(item?["type"]);
                                    if (t == "text" && Json.Str(item?["text"]).Trim().Length > 0) last = Json.Str(item!["text"]);
                                    else if (t == "tool_use" && WriteTools.Contains(Json.Str(item?["name"])))
                                    {
                                        var f = Json.Str(item?["input"]?["file_path"]) + Json.Str(item?["input"]?["notebook_path"]);
                                        if (f.Length > 0) wrote.Add(f);
                                    }
                                }
                                break;
                            case "result":
                                answer = Json.Str(rec["result"]);
                                done = true;
                                break;
                        }
                    }
                }
                else
                {
                    raw.Append(proc.StandardOutput.ReadToEnd());
                }
            }
            catch (Exception)
            {
                // The process ended while being read.
            }
        });
        var exited = proc.WaitForExit(TimeoutMinutes * 60_000);
        if (!exited)
        {
            try { proc.Kill(true); } catch (Exception) { }
        }
        try { readTask.Wait(8000); } catch (Exception) { }
        string err;
        try { err = errTask.Wait(5000) ? errTask.Result : ""; } catch (Exception) { err = ""; }
        var text = agent == "codex" ? CodexAnswer(codexOut, raw.ToString(), err) : agent == "agy" ? AgyAnswer(raw.ToString(), err) : ClaudeAnswer(answer, done, last, err);
        if (agent == "codex")
        {
            try { if (File.Exists(codexOut)) File.Delete(codexOut); } catch (Exception) { }
        }
        string? error = null;
        if (!exited) error = $"stopped after {TimeoutMinutes} minutes";
        else if (proc.ExitCode != 0) error = $"{agent}: exited with {proc.ExitCode}: {Clip(resumable(text, err), 500)}";
        return new AgentOut(text, wrote, agent is "claude" or "codebuddy", error);
    }

    private static string resumable(string text, string err) => text.Trim().Length > 0 ? text : err;

    private static string Clip(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    private static string JsonSerializerQuote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static string ClaudeAnswer(string answer, bool done, string last, string err)
    {
        var text = done ? answer : last;
        if (text.Trim().Length == 0) text = err;
        return text;
    }

    private static string CodexAnswer(string outFile, string stdout, string err)
    {
        try
        {
            if (File.Exists(outFile))
            {
                var b = File.ReadAllText(outFile);
                if (b.Trim().Length > 0) return b;
            }
        }
        catch (Exception)
        {
            // The output file could not be read: the streams say it.
        }
        return stdout.Trim().Length > 0 ? stdout : err;
    }

    private static string AgyAnswer(string stdout, string err)
    {
        var t = stdout.Trim();
        if (t.Length > 0 && Json.Parse(t) is { } res)
        {
            var r = Json.Str(res["response"]);
            if (r.Trim().Length > 0) return r;
            var e = Json.Str(res["error"]);
            if (e.Trim().Length > 0) return e;
        }
        return t.Length > 0 ? stdout : err;
    }

    // SnapshotOutside records what the files a run may not change hold now:
    // their content, or null for a file that is new (untracked). After the
    // run, restoring them puts back an edit made before the run, not the
    // last commit.
    public static Dictionary<string, byte[]?> SnapshotOutside(string root, JsonObject change)
    {
        var dir = Json.Str(change["assistant"]);
        var allowed = Allowed(dir);
        var source = Json.Str(change["source"]);
        if (source.Length > 0) allowed.Add($"{dir}/{source}");
        var saved = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
        var (statusOut, _) = Git(root, "status", "--porcelain=v1", "-z", "--untracked-files=all");
        foreach (var e in statusOut.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (e.Length < 4) continue;
            var code = e[..2].Trim();
            var path = e[3..];
            if (path.Contains(" -> ")) path = path[(path.IndexOf(" -> ", StringComparison.Ordinal) + 4)..];
            var rel = path.Replace('\\', '/');
            if (IsAllowed(rel, allowed)) continue;
            var full = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
            saved[rel] = code == "??" || !File.Exists(full) ? null : File.ReadAllBytes(full);
        }
        return saved;
    }

    // Run carries a change out as a background run: the agent runs once (see
    // RunAgent), then Finish commits what it may, puts back what it may not
    // change, and the change keeps the answer's Summary.
    public static void Run(Store store, string root, JsonObject change, string agent, string assistantDir, string prompt, Options? options = null, Action? after = null)
    {
        Save(store, change);
        var saved = SnapshotOutside(root, change);
        var output = RunAgent(agent, assistantDir, root, prompt, options ?? new Options());
        change["summary"] = SummaryOf(output.Text);
        if (output.Error != null && output.Text.Trim().Length == 0)
        {
            change["status"] = "failed";
            change["error"] = output.Error;
            change["finished"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
            Save(store, change);
            return;
        }
        Finish(store, change, root, output.Known ? output.Wrote : null, saved);
        if (output.Error != null && Json.Str(change["status"]) == "done")
        {
            change["status"] = "failed";
            change["error"] = output.Error;
            Save(store, change);
        }
        after?.Invoke();
    }

    // OptionsOf is the model and effort the assistant's own record names for
    // this agent (what backgroundModel passes; its mode and permissions never
    // apply to a background run).
    public static (string model, string effort) OptionsOf(JsonObject assistant, string agent)
    {
        var model = "";
        var effort = "";
        if (assistant["options"] is JsonObject opts && opts[agent] is JsonObject one)
        {
            model = Json.Str(one["model"]);
            effort = Json.Str(one["effort"]);
        }
        return (model, effort);
    }

    // Finish ends a background run: what it wrote where it may is committed,
    // what it changed elsewhere is put back and named in blocked. The change
    // is saved. claimed: the files the run itself wrote (Claude names them),
    // null when that is not known - then everything changed counts. saved: the
    // content those files had before the run (null: they did not exist), so a
    // change made before the run is put back, not the last commit.
    public static void Finish(Store store, JsonObject change, string? rootOverride = null, IReadOnlyList<string>? claimed = null, IReadOnlyDictionary<string, byte[]?>? saved = null)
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
                Save(store, change);
                return;
            }
            var allowed = Allowed(dir);
            // The record an ingest reads, written for it just before, is part
            // of what its commit includes (assistant_background.go's extra).
            var source = Json.Str(change["source"]);
            if (source.Length > 0) allowed.Add($"{dir}/{source}");
            var (statusOut, _) = Git(root, "status", "--porcelain=v1", "-z", "--untracked-files=all");
            var changed = new List<(string rel, bool untracked)>();
            foreach (var e in statusOut.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                if (e.Length < 4) continue;
                var code = e[..2].Trim();
                var path = e[3..];
                if (path.Contains(" -> ")) path = path[(path.IndexOf(" -> ", StringComparison.Ordinal) + 4)..];
                changed.Add((path.Replace('\\', '/'), code == "??"));
            }
            var own = new List<string>();
            var outside = new List<(string rel, bool untracked)>();
            // The record an ingest reads is always the run's own change, even
            // when the agent wrote nothing (assistant_background.go's extra):
            // it is committed on the failed run too, so it can be seen.
            if (source.Length > 0)
            {
                var sourceRel = $"{dir}/{source}";
                if (changed.Any(c => c.rel == sourceRel)) own.Add(sourceRel);
            }
            if (claimed != null)
            {
                // Known writes: only the files the run wrote are its own; an
                // edit made meanwhile in a session stays.
                foreach (var written in claimed)
                {
                    var rel = RepoRel(root, written);
                    if (rel == null) continue;
                    if (own.Contains(rel)) continue;
                    if (IsAllowed(rel, allowed))
                    {
                        if (!own.Contains(rel)) own.Add(rel);
                    }
                    else if (!outside.Any(o => o.rel == rel))
                    {
                        var unknown = changed.FirstOrDefault(c => c.rel == rel);
                        outside.Add((rel, unknown.untracked));
                    }
                }
            }
            else
            {
                foreach (var (rel, untracked) in changed)
                {
                    if (IsAllowed(rel, allowed))
                    {
                        if (!own.Contains(rel)) own.Add(rel);
                    }
                    else outside.Add((rel, untracked));
                }
            }
            // Put back what a background run may not change.
            var blocked = new List<string>();
            foreach (var (rel, untracked) in outside)
            {
                var full = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
                try
                {
                    if (saved != null && saved.TryGetValue(rel, out var before))
                    {
                        if (before == null)
                        {
                            if (File.Exists(full)) File.Delete(full);
                        }
                        else
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                            File.WriteAllBytes(full, before);
                        }
                        blocked.Add(rel);
                        continue;
                    }
                    if (untracked)
                    {
                        if (File.Exists(full)) { File.Delete(full); blocked.Add(rel); }
                    }
                    else
                    {
                        var (_, err) = Git(root, "checkout", "--", rel);
                        if (err == null) blocked.Add(rel);
                    }
                }
                catch (Exception)
                {
                    // A file that could not be put back is not called undone.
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
            Save(store, change);
        }
        catch (Exception ex)
        {
            change["status"] = "failed";
            change["error"] = ex.Message;
            change["finished"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
            Save(store, change);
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
        Save(store, change);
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
            Save(store, change);
        }
    }
}
