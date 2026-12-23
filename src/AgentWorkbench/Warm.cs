using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// Warm starts the engine a new session will use while its first message is
// still being written (upstream warm.go). One spare at most: another folder,
// agent or permission replaces it, and it expires unused. A session created
// afterwards takes the spare over instead of starting a second engine.
internal sealed class Warm
{
    // How an engine's program is found. Replaced by the tests, which run on
    // machines where no CLI is installed: warming is about the bookkeeping,
    // and a test of it must not need Codex.
    internal static Func<string, AgentRun?> Resolve = Agents.RunFor;

    // How long a spare waits for its message after the last change.
    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(2);

    private sealed class Spare
    {
        public required Runtime Runtime { get; init; }
        public DateTime Expires { get; set; }
    }

    private readonly Manager manager;
    private readonly object mu = new();
    private Spare? spare;

    public Warm(Manager manager)
    {
        this.manager = manager;
    }

    // Agents that warm: the engines that cost seconds to start and keep one
    // long-lived process. Claude starts on demand, and dsh runs per message.
    public static bool Warms(string agent) => agent is "codex" or "agy";

    // New starts (or keeps) the spare for a session being written. Any failure
    // is swallowed: warming is a speed-up, and the session still starts the
    // engine itself when the message is sent.
    public void New(string agent, string cwd, Options? options)
    {
        if (!Warms(agent))
        {
            return;
        }
        if (!Directory.Exists(cwd))
        {
            return;
        }
        var run = Resolve(agent);
        if (run == null)
        {
            return;
        }
        var abs = Path.GetFullPath(cwd);
        var chosen = options ?? new Options();
        lock (mu)
        {
            if (spare != null && Fits(spare, agent, abs, chosen, run))
            {
                spare.Expires = DateTime.UtcNow + Idle;
                return;
            }
            Drop(spare);
            spare = null;
            var session = new Session
            {
                ID = "warm-" + Guid.NewGuid().ToString("N")[..16],
                Agent = agent,
                Cwd = abs,
                Title = "",
                Status = "sleeping",
                Updated = DateTime.UtcNow.ToString("O"),
                Run = run,
                // A spare has no user message; its first line is the folder's
                // name, as a session started there would be.
                Workspace = "",
            };
            var r = new Runtime { Session = session, Options = chosen };
            manager.AttachWarm(r);
            spare = new Spare { Runtime = r, Expires = DateTime.UtcNow + Idle };
        }
    }

    private static bool Fits(Spare s, string agent, string cwd, Options options, AgentRun run)
    {
        var sSession = s.Runtime.Session;
        return sSession.Agent == agent
            && string.Equals(sSession.Cwd, cwd, StringComparison.OrdinalIgnoreCase)
            && string.Equals(sSession.Run?.Binary, run.Binary, StringComparison.OrdinalIgnoreCase);
    }

    // Take hands the spare over to the session being created, if it fits; null
    // when there is none, so the caller starts a fresh engine.
    public Runtime? Take(string agent, string cwd, Options? options)
    {
        if (!Warms(agent))
        {
            return null;
        }
        var abs = Path.GetFullPath(cwd);
        lock (mu)
        {
            if (spare == null)
            {
                return null;
            }
            if (!Fits(spare, agent, abs, options ?? new Options(), spare.Runtime.Session.Run!))
            {
                Drop(spare);
                spare = null;
                return null;
            }
            var taken = spare;
            spare = null;
            return taken.Runtime;
        }
    }

    // Drop stops a spare that is still waiting.
    private void Drop(Spare? s)
    {
        if (s == null)
        {
            return;
        }
        manager.DetachWarm(s.Runtime);
    }

    // Expire stops a spare that has waited too long.
    public void Expire()
    {
        lock (mu)
        {
            if (spare != null && DateTime.UtcNow > spare.Expires)
            {
                Drop(spare);
                spare = null;
            }
        }
    }

    // Starting reports the phase of the newest spare, so the new-session page
    // can say what the engine is still doing. Empty when there is none.
    public JsonObject Starting(string agent, string cwd)
    {
        lock (mu)
        {
            if (spare == null || !Warms(agent))
            {
                return new JsonObject();
            }
            var s = spare.Runtime.Session;
            if (s.Agent != agent || !string.Equals(s.Cwd, Path.GetFullPath(cwd), StringComparison.OrdinalIgnoreCase))
            {
                return new JsonObject();
            }
            return new JsonObject { ["phase"] = "starting" };
        }
    }
}
