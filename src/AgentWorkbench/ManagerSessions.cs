using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace AgentWorkbench;

// Manager, part two: sessions. A session is created from the page, started
// when it is first needed, and slept when idle; the engine is the CLI in the
// session's launch directory, driven over stdin and stdout
//.
internal sealed partial class Manager
{
    private readonly Dictionary<string, Runtime> byNative = [];

    // CreateSession registers a new session: a workbench token is its id
    // until the CLI names it, and the first message starts it. A title the
    // user typed becomes the native name; otherwise the display title comes
    // from the first message and the CLI keeps its own automatic title
    // (manager.go CreateSession).
    public Session Create(string agent, string cwd, string title, string first, Options? options)
    {
        if (string.IsNullOrWhiteSpace(cwd) || !Directory.Exists(cwd))
        {
            throw new ArgumentException("the folder does not exist: " + cwd);
        }
        // A spare engine started while the message was written is taken over
        // here, so the session does not start a second one (warm.go's
        // takeSpare). The spare's own id is replaced by the session's.
        Runtime? warm = Warm.Take(agent, cwd, options);
        var s = new Session
        {
            ID = Id.Next(),
            Agent = agent,
            Cwd = Path.GetFullPath(cwd),
            Title = title.Length > 0 ? title : FirstLine(first),
            Status = "sleeping",
            Updated = LastUpdated(),
            ExplicitName = title.Length > 0,
            Run = Agents.RunFor(agent) ?? throw new ArgumentException($"the {agent} CLI is not on PATH"),
        };
        s.Workspace = WorkspaceOf(s.Cwd);
        lock (mu)
        {
            var r = new Runtime { Session = s, Options = options ?? new Options() };
            if (warm != null)
            {
                sessions.Remove(warm.Session.ID);
                warm.Session.ID = s.ID;
                warm.Session.Title = s.Title;
                warm.Session.Status = "sleeping";
                warm.Session.Updated = s.Updated;
                warm.Session.Workspace = s.Workspace;
                warm.Session.ExplicitName = s.ExplicitName;
                warm.Options = r.Options;
                r = warm;
            }
            sessions[s.ID] = r;
            Store.Save(s);
            // The settings a session starts with are its own from the first
            // moment: kept beside the row, so a restart still has them.
            Store.Set("options:" + s.Key, r.Options.ToJson().ToJsonString());
            Emit(s.ID, "status", s.ToJson());
        }
        return s;
    }

    // Find looks a session up by its id, or by the native id it was given. A
    // session this client has a row for but does not hold in memory (the app
    // was restarted, or the row came from a native record) is taken back into
    // memory here, so a send after a restart reaches it.
    private Runtime? Find(string id)
    {
        if (sessions.TryGetValue(id, out var r))
        {
            return r;
        }
        foreach (var x in sessions.Values)
        {
            if (x.Session.ID == id || x.Session.NativeID == id)
            {
                return x;
            }
        }
        return Reattach(id);
    }

    // Reattach is Find's second half: the saved row (or a native record under
    // this id) becomes a runtime again, asleep, ready to take a message.
    private Runtime? Reattach(string id)
    {
        Session? s = null;
        foreach (var row in manager_SavedRows())
        {
            if (row.ID == id || (row.NativeID.Length > 0 && row.NativeID == id))
            {
                s = row;
                break;
            }
        }
        if (s == null)
        {
            // A native identity the CLIs wrote (a session the page opened
            // from a record this client never listed): the catalog knows it.
            s = FindNative?.Invoke(id);
        }
        if (s == null)
        {
            return null;
        }
        // An engine is not running for it: it starts on the next message.
        s.Status = s.Status is "running" or "waiting" or "starting" ? "idle" : s.Status;
        var r = new Runtime { Session = s, Options = Options.FromStored(Store.Get("options:" + s.Key)) };
        sessions[s.ID] = r;
        if (s.NativeID.Length > 0)
        {
            sessions.TryAdd(Session.NativeKey(s.Agent, s.NativeID), r);
        }
        return r;
    }

    private List<Session> manager_SavedRows() => Store.Saved();

    public Session? Get(string id)
    {
        lock (mu)
        {
            return Find(id)?.Session;
        }
    }

    // PendingOf lists what a session's engine waits on (an approval), as the
    // side chat's live answer reads it: [{id, request}]. Empty while nothing
    // waits or the session is not running.
    public List<JsonObject> PendingOf(string id)
    {
        var list = new List<JsonObject>();
        lock (mu)
        {
            var r = Find(id);
            if (r == null) return list;
            foreach (var kv in r.Pending)
            {
                list.Add(new JsonObject { ["id"] = kv.Key, ["request"] = kv.Value.DeepClone() });
            }
        }
        return list;
    }

    // Start makes sure the engine runs: it resumes the native session when
    // there is one, and waits until the CLI is ready (manager.go Start).
    // Start makes sure the engine runs and answers with the session's runtime,
    // which stays the same object even when the CLI names the session (the id
    // the caller holds is then stale, but the runtime is not).
    public async Task<Runtime?> Start(string id, CancellationToken ct = default)
    {
        Runtime r;
        bool launched = false;
        lock (mu)
        {
            r = Find(id) ?? throw new ArgumentException("no such session: " + id);
            if (r.Proc != null && r.Ready)
            {
                return r;
            }
            // DeepSeek Harness runs one process per message (headless mode):
            // there is no long-lived engine to start before the first message.
            if (r.Session.Agent == "dsh")
            {
                r.Ready = true;
                if (r.Session.Status is "sleeping" or "stopped" or "starting")
                {
                    r.Session.Status = "idle";
                }
                Store.Save(r.Session);
                Emit(r.Session.ID, "status", r.Session.ToJson());
                return r;
            }
            r.Ready = false;
            r.Session.Status = "starting";
            Store.Save(r.Session);
            if (r.Proc == null)
            {
                var run = r.Session.Run ?? Agents.RunFor(r.Session.Agent);
                if (run == null)
                {
                    r.Session.Status = "error";
                    Emit(r.Session.ID, "error", new JsonObject { ["message"] = $"the {r.Session.Agent} CLI is not on PATH" });
                    return null;
                }
                var protocol = Protocols.For(r.Session.Agent);
                DirectProcess? started = null;
                try
                {
                    started = DirectProcess.Start(
                        run.Binary, run.Args(r.Session, r.Options), r.Session.Cwd, run.Env,
                        AgentRoutes.WithEnv(ToolModes.RunEnv(r.Session.Agent, r.Options), r.Session.ID),
                        msg => OnMessage(r, msg),
                        err => OnExit(r, err, started));
                    r.Proc = started;
                    launched = true;
                }
                catch (Exception ex)
                {
                    r.Session.Status = "error";
                    Emit(r.Session.ID, "error", new JsonObject { ["message"] = ex.Message });
                    return null;
                }
                Initialize(r, protocol);
            }
        }
        if (!launched && r.Proc == null)
        {
            return null;
        }
        // Ready is the CLI's own answer: initialize for Claude, the thread for
        // Codex, the session for agy. Up to 30 s, as manager.go waits.
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            lock (mu)
            {
                if (r.Ready)
                {
                    Log.Info("Start: " + r.Session.Agent + " ready");
                    return r;
                }
                if (r.Proc == null)
                {
                    Log.Info("Start: " + r.Session.Agent + " process gone");
                    return null;
                }
            }
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
        lock (mu)
        {
            r.Session.Status = "error";
            Log.Info("Start: " + r.Session.Agent + " init timed out");
            Emit(r.Session.ID, "error", new JsonObject { ["message"] = "agent initialization timed out; inspect session errors" });
        }
        return null;
    }

    // Initialize sends what each agent needs before its first turn.
    private void Initialize(Runtime r, IAgentClient protocol)
    {
        var s = r.Session;
        switch (s.Agent)
        {
            case "codex":
                r.Proc!.Input(new JsonObject { ["id"] = "init", ["method"] = "initialize", ["params"] = new JsonObject { ["clientInfo"] = new JsonObject { ["name"] = "agent-workbench-windows", ["version"] = About.Version } } });
                r.Proc.Input(new JsonObject { ["method"] = "initialized", ["params"] = new JsonObject() });
                StartThread(r);
                break;
            case "agy":
                r.Proc!.Input(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = "init", ["method"] = "initialize", ["params"] = new JsonObject { ["clientInfo"] = new JsonObject { ["name"] = "agent-workbench", ["version"] = About.Version }, ["capabilities"] = new JsonObject { ["elicitation"] = new JsonObject { ["form"] = new JsonObject() } } } });
                break;
            case "opencode":
                // OpenCode's ACP validates protocolVersion and rejects the call
                // without it (agy tolerates its absence).
                r.Proc!.Input(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = "init", ["method"] = "initialize", ["params"] = new JsonObject { ["protocolVersion"] = 1, ["clientInfo"] = new JsonObject { ["name"] = "agent-workbench", ["version"] = About.Version }, ["capabilities"] = new JsonObject { ["elicitation"] = new JsonObject { ["form"] = new JsonObject() } } } });
                break;
            default:
                // Claude's initialize is recognized by its fixed request id:
                // the response to it is what marks the engine ready, and the
                // CLI names the id it answers (manager.go sends "init").
                r.Proc!.Input(new JsonObject
                {
                    ["type"] = "control_request",
                    ["request_id"] = "init",
                    ["request"] = new JsonObject { ["subtype"] = "initialize" },
                });
                break;
        }
    }

    // StartThread asks Codex for the thread: resume the native one (settings
    // only; history comes from thread/turns/list), or start a new one
    // (manager.go's Codex branch).
    private void StartThread(Runtime r)
    {
        var s = r.Session;
        if (!string.IsNullOrEmpty(s.NativeID))
        {
            r.Proc!.Input(new JsonObject
            {
                ["id"] = "thread",
                ["method"] = "thread/resume",
                ["params"] = new JsonObject { ["threadId"] = s.NativeID, ["excludeTurns"] = true, ["approvalsReviewer"] = "user" },
            });
            return;
        }
        r.Proc!.Input(new JsonObject
        {
            ["id"] = "thread",
            ["method"] = "thread/start",
            ["params"] = new JsonObject { ["cwd"] = s.Cwd, ["approvalsReviewer"] = "user" },
        });
    }

    // Sleep stops the engine when nothing waits on it, and keeps the session
    // resumable: the next message starts it again (manager.go Sweep).
    public void Sleep(string id)
    {
        lock (mu)
        {
            if (Find(id) is not { } r)
            {
                return;
            }
            if (r.Turn || r.Pending.Count > 0 || r.Queue.Count > 0)
            {
                throw new InvalidOperationException("the session is working or waiting; stop it first");
            }
            StopLocked(r, "sleeping");
        }
    }

    public void Stop(string id)
    {
        lock (mu)
        {
            if (Find(id) is { } r)
            {
                StopLocked(r, "stopped");
            }
        }
    }

    private void StopLocked(Runtime r, string status)
    {
        // A stop ends what was queued for the session's turns and keeps its
        // last words for the messages it never answered (queue.go's stop).
        var stoppedTags = r.Queue.Select(q => q.Tag).Where(t => t.Length > 0).ToList();
        var sessionId = r.Session.ID;
        var hadWork = r.Turn || stoppedTags.Count > 0 || r.SteeredTags.Count > 0;
        r.Proc?.Stop();
        r.Proc = null;
        r.Ready = false;
        r.Turn = false;
        r.TurnTag = "";
        r.SteeredTags.Clear();
        r.Pending.Clear();
        r.AgyPrompts.Clear();
        r.Session.Status = status;
        Store.Save(r.Session);
        Emit(r.Session.ID, "status", r.Session.ToJson());
        if (hadWork)
        {
            _ = Task.Run(() =>
            {
                foreach (var tag in stoppedTags) AgentMessages.EndTagged(this, tag, sessionId, "its session was stopped");
                AgentMessages.NoteLastWords(this, sessionId, "", "its session was stopped", [], true);
            });
        }
    }

    // OnExit is the engine ending: what waits for the user is released, and
    // a stop the client asked for is a sleep, not a failure (manager.go's
    // stoppedOnRequest).
    private void OnExit(Runtime r, Exception? err, IProcess? from = null)
    {
        lock (mu)
        {
            // A process that has been replaced by a newer one (DeepSeek
            // Harness runs one per message) must not clear the new one.
            if (from != null && r.Proc != null && !ReferenceEquals(r.Proc, from))
            {
                return;
            }
            // dsh's "final" event already reported the outcome; a non-zero
            // exit code after it is not a second error.
            if (r.Session.Agent == "dsh" && r.DshFinal)
            {
                err = null;
            }
            r.Proc = null;
            r.Ready = false;
            r.Turn = false;
            r.Pending.Clear();
            var clean = err == null || r.Session.Status == "stopping" || r.Session.Status == "stopped" || r.Session.Status == "sleeping";
            r.Session.Status = clean ? (r.Session.Status == "stopping" ? "sleeping" : r.Session.Status) : "error";
            if (!clean)
            {
                Emit(r.Session.ID, "error", new JsonObject { ["message"] = err!.Message });
            }
            r.Session.Status = r.Session.Status == "starting" ? "error" : r.Session.Status;
            Store.Save(r.Session);
            Emit(r.Session.ID, "status", r.Session.ToJson());
        }
    }

    // FirstLine names a session by what the user first typed: the first line,
    // at most 60 characters (title.go).
    private static string FirstLine(string text)
    {
        var t = (text ?? "").Trim();
        var nl = t.IndexOfAny(['\r', '\n']);
        if (nl >= 0)
        {
            t = t[..nl];
        }
        return t.Length > 60 ? t[..60].TrimEnd() + "…" : t;
    }

    public static string LastUpdated() => DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");

    // WorkspaceOf groups a session under its project: the top of its git
    // repository, else its folder (native.go).
    private static string WorkspaceOf(string cwd)
    {
        var dir = new DirectoryInfo(cwd);
        for (var i = 0; dir != null && i < 12; i++, dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, ".git")))
            {
                return dir.FullName;
            }
        }
        return cwd;
    }
}
