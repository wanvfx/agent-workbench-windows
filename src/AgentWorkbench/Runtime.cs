using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace AgentWorkbench;

// Runtime is one session's state while this client is open: the engine
// process, whether a turn runs, the requests waiting for the user, the queue
// of follow-ups and the last thing the agent said. Fields are grouped the way
// manager.go groups them, and every one of them is touched under
// Manager.mu.
internal sealed class Runtime
{
    public required Session Session { get; set; }
    public IProcess? Proc { get; set; }
    public bool Ready { get; set; }
    public bool Turn { get; set; }
    public string TurnId { get; set; } = "";
    // pending is every request the agent waits on, by its own id; an approval
    // is one of its kinds (attention.go's pendingKind).
    public Dictionary<string, JsonObject> Pending { get; } = [];
    public List<Queued> Queue { get; } = [];
    public bool QueuePaused { get; set; }
    // The tag of the message the current turn started for (a routine's run,
    // an agent message), and the tags steered into it: what the turn handles
    // when it ends (queue.go's routineRun / steeredTags).
    public string TurnTag { get; set; } = "";
    public List<string> SteeredTags { get; } = [];
    // How much context the last turn was given, and the model's window: a
    // continuous assistant's topic turns over when a turn leaves its context
    // past topicContext (telemetry.go's r.context, queue.go's turnEnded).
    public double ContextUsed { get; set; }
    public double ContextWindow { get; set; }
    public Options Options { get; set; } = new();
    public Options Effective { get; set; } = new();
    // The goal, as the agent reports it: active until met or cancelled
    // (goal.go, agy_markers.go).
    public Goal? Goal { get; set; }
    public string Reply { get; set; } = "";
    public DateTime Last { get; set; } = DateTime.UtcNow;
    // agy: the turn's prompt ids in order; the last one's answer ends it.
    public List<string> AgyPrompts { get; } = [];
    // Codex: a stop asked before the turn was named, sent once it is.
    public bool StopAsked { get; set; }
    public bool Interrupted { get; set; }
    // The engine started this turn itself (a Codex goal), not the page.
    public bool SelfTurn { get; set; }
    // dsh: the headless run already reported its "final" event, so a non-zero
    // exit after it is not a second error.
    public bool DshFinal { get; set; }
    // dsh: the turn already showed text blocks of its own, so the final
    // event must not show the last message a second time.
    public bool DshSawText { get; set; }
    // agy: the streaming delta's segment and channel. A new channel (a thought
    // then a reply) starts a new block: thought and reply must not share one
    // key, or the first kind is kept and both texts merge into it.
    public int AgyDeltaSeg { get; set; }
    public string AgyDeltaChan { get; set; } = "";
    // What the page last saw as the turn's blocks; the status event carries a
    // count so a page can tell a stale tail from a live one.
    public int Generation { get; set; }
}

// Goal is a session's /goal.
internal sealed class Goal
{
    public string Objective { get; set; } = "";
    public string Status { get; set; } = "active";
    public string Updated { get; set; } = "";

    public JsonObject ToJson() => new()
    {
        ["objective"] = Objective,
        ["status"] = Status,
        ["updated"] = Updated,
    };
}
