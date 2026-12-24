using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// Session is a native conversation. Cwd is the directory the session was
// launched from: it decides the project grouping and where a resume runs;
// later working-directory changes inside the session are ignored (store.go).
//
// Status: sleeping | starting | running | waiting | stopping | stopped |
// error. Attention is what the session waits for from the user (approval,
// question or plan), computed, never stored (attention.go).
internal sealed class Session
{
    public required string ID { get; set; }
    public required string Agent { get; set; }
    public required string Cwd { get; set; }
    public string Title { get; set; } = "";
    public string NativeID { get; set; } = "";
    public string Status { get; set; } = "sleeping";
    public string Attention { get; set; } = "";
    public int Background { get; set; }
    public string Updated { get; set; } = "";
    public string Workspace { get; set; } = "";
    public string Origin { get; set; } = "project";
    public bool ReadOnly { get; set; }
    public bool Archived { get; set; }
    // ExplicitName: the user typed a name, so it is written as the native
    // name.
    public bool ExplicitName { get; set; }
    // A fork's source until its own native session exists (fork.go).
    public Fork? Fork { get; set; }
    // Where and how the engine was started, set as it starts.
    public AgentRun? Run { get; set; }

    public string Key => NativeKey(Agent, NativeID);

    // CanForget: this client may drop the row even when the CLI's own record
    // could not be removed. True for the engines it drives itself (Claude,
    // Codex, Antigravity, CodeBuddy — their sessions are this client's to
    // list) and for a tool it only detected. False where the record belongs
    // to another product the user keeps using (DeepSeek Harness), so a
    // failure is reported instead of the row vanishing from the list.
    public bool CanForget => Agent != "dsh";

    public static string NativeKey(string agent, string id) => agent + ":" + id;

    // Clean turns a folder a native record names into the one the page shows
    // and groups by. Two things have to go: the \\?\ prefix .NET's
    // Path.GetFullPath adds for a long path (the same folder read by two
    // readers then looks like two projects), and a trailing separator. The
    // case is left alone: Windows paths are case-insensitive, but the project
    // label is the user's own, and lowercasing it would show "c:\users\...".
    public static string Clean(string folder)
    {
        if (string.IsNullOrEmpty(folder))
        {
            return "";
        }
        var f = folder;
        if (f.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            f = f[4..];
        }
        // \\?\UNC\server\share is the long form of a network path; put the
        // ordinary form back so it groups with the same folder read elsewhere.
        if (f.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase))
        {
            f = @"\\" + f[4..];
        }
        if (f.Length > 3 && (f.EndsWith('\\') || f.EndsWith('/')))
        {
            f = f[..^1];
        }
        return f;
    }

    public JsonObject ToJson() => new()
    {
        ["id"] = ID,
        ["agent"] = Agent,
        ["cwd"] = Cwd,
        ["title"] = Title,
        ["nativeId"] = NativeID,
        ["status"] = Status,
        ["attention"] = Attention.Length == 0 ? null : Attention,
        ["background"] = Background == 0 ? null : Background,
        ["updated"] = Updated,
        ["workspace"] = Workspace,
        ["origin"] = Origin,
        ["readOnly"] = ReadOnly,
        ["archived"] = Archived ? true : null,
    };
}

internal sealed record Fork(string From, string Session);

// Event is one thing that happened to a session, as the page gets it. Seq is
// the delivery cursor: appended in order, and a page resumes after the last
// one it saw (store.go's events table, server.go's SSE).
internal sealed class Event
{
    public long Seq { get; init; }
    public string Session { get; init; } = "";
    public string Kind { get; init; } = "";
    public JsonNode? Data { get; init; }
    public string Time { get; init; } = "";

    public JsonObject ToJson() => new()
    {
        ["seq"] = Seq,
        ["session"] = Session,
        ["kind"] = Kind,
        ["data"] = Data,
        ["time"] = Time,
    };
}

// Options are a session's settings: model, effort, mode (default or plan) and
// permissions (manual, acceptEdits, auto, auto-review, full-access, and
// Codex's :read-only / :workspace / :danger-full-access). Empty means the
// agent's defaults (options.go).
internal sealed class Options
{
    public string Model { get; set; } = "";
    public string Effort { get; set; } = "";
    public string Mode { get; set; } = "";
    public string Permissions { get; set; } = "";
    public string Speed { get; set; } = "";

    public static Options From(JsonObject? o)
    {
        if (o == null)
        {
            return new Options();
        }
        return new Options
        {
            Model = Json.Str(o["model"]),
            Effort = Json.Str(o["effort"]),
            Mode = Json.Str(o["mode"]),
            Permissions = Json.Str(o["permissions"]),
            Speed = Json.Str(o["speed"]),
        };
    }

    public static Options FromStored(string? json)
    {
        if (string.IsNullOrEmpty(json) || Json.Parse(json) is not JsonObject o)
        {
            return new Options();
        }
        return From(o);
    }

    public JsonObject ToJson() => new()
    {
        ["model"] = Model,
        ["effort"] = Effort,
        ["mode"] = Mode,
        ["permissions"] = Permissions,
        ["speed"] = Speed,
    };

    public Options With(Options other) => new()
    {
        Model = other.Model.Length > 0 ? other.Model : Model,
        Effort = other.Effort.Length > 0 ? other.Effort : Effort,
        Mode = other.Mode.Length > 0 ? other.Mode : Mode,
        Permissions = other.Permissions.Length > 0 ? other.Permissions : Permissions,
        Speed = other.Speed.Length > 0 ? other.Speed : Speed,
    };
}

// SteerResult says what became of a message sent into a running turn: steered
// into it, queued for the next step, or sent as a turn of its own
// (steer.go).
internal sealed record SteerResult(bool Steered, bool Queued, bool Sent, string Reason);

// Queued is a follow-up typed while a turn was running. The client owns the
// queue so all three engines behave the same and other browsers see it
// (queue.go).
internal sealed class Queued
{
    public required string ID { get; init; }
    public required string Text { get; init; }
    public List<string> Images { get; init; } = [];
    // What the message is for (queue.go's routine): a routine's run
    // ("routine:<run>") or an agent message ("msg:<id>" / "rep:<id>"), so the
    // turn that handles it is known.
    public string Tag { get; init; } = "";

    public JsonObject ToJson() => new()
    {
        ["id"] = ID,
        ["text"] = Text,
        ["images"] = Images.Count == 0 ? null : new JsonArray([.. Images.ConvertAll(i => (JsonNode?)i)]),
    };
}
