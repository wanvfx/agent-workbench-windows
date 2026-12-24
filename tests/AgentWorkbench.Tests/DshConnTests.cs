using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// DshConnTests drives DshConn with recorded frames: what it sends to dsh, and
// what it tells the manager (the JSON-RPC answers and dsh/* notifications).
public sealed class DshConnTests
{
    private readonly List<JsonObject> sent = new();
    private readonly List<JsonObject> got = new();
    private readonly DshConn conn;

    public DshConnTests()
    {
        conn = new DshConn(
            v => { if (v is JsonObject o) sent.Add((JsonObject)o.DeepClone()); },
            m => got.Add((JsonObject)m.DeepClone()));
    }

    private static JsonObject Update(JsonObject data) => Json.Obj(Json.Obj(data["params"])["update"]);

    private static string UpdateKind(JsonObject data) => Json.Str(Update(data)["sessionUpdate"]);

    private void Ready()
    {
        conn.Input(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = "i1", ["method"] = "initialize", ["params"] = new JsonObject() });
        conn.Receive(new JsonObject { ["ready"] = true });
        conn.Receive(new JsonObject { ["id"] = "events", ["item"] = new JsonObject { ["type"] = "ready", ["clientId"] = "cli-1" } });
    }

    private void Open()
    {
        Ready();
        sent.Clear();
        got.Clear();
        conn.Input(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = "m1", ["method"] = "session/new", ["params"] = new JsonObject { ["cwd"] = "/work" } });
        var create = sent.First(s => Json.Str(s["call"]) == "session/create");
        conn.Receive(new JsonObject { ["id"] = Json.Str(create["id"]), ["value"] = new JsonObject { ["sessionId"] = "s1" } });
        conn.Receive(new JsonObject
        {
            ["id"] = "session",
            ["item"] = new JsonObject
            {
                ["type"] = "snapshot",
                ["projections"] = new JsonObject
                {
                    ["values"] = new JsonObject { ["workingDirectory"] = "/work", ["title"] = "T" },
                },
            },
        });
        got.Clear();
        sent.Clear();
    }

    private void Event(string type, JsonObject data)
    {
        conn.Receive(new JsonObject
        {
            ["id"] = "session",
            ["item"] = new JsonObject
            {
                ["type"] = "event",
                ["event"] = new JsonObject { ["type"] = type, ["seq"] = 1, ["time"] = 1000, ["data"] = data },
            },
        });
    }

    private void Stream(JsonObject frame) =>
        conn.Receive(new JsonObject { ["id"] = "session", ["item"] = new JsonObject { ["type"] = "assistant-stream", ["frame"] = frame } });

    [Fact]
    public void Initialize_is_answered_once_dsh_is_ready()
    {
        conn.Input(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = "i1", ["method"] = "initialize", ["params"] = new JsonObject() });
        Assert.Empty(got);
        conn.Receive(new JsonObject { ["ready"] = true });
        Assert.Contains(sent, s => Json.Str(s["open"]) == "$events");
        conn.Receive(new JsonObject { ["id"] = "events", ["item"] = new JsonObject { ["type"] = "ready", ["clientId"] = "cli-1" } });
        Assert.Contains(got, g => Json.Str(g["id"]) == "i1" && g["result"] != null);
    }

    [Fact]
    public void Opening_a_session_creates_it_and_follows_it()
    {
        Ready();
        sent.Clear();
        got.Clear();
        conn.Input(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = "m1", ["method"] = "session/new", ["params"] = new JsonObject { ["cwd"] = "/work" } });
        var create = sent.First(s => Json.Str(s["call"]) == "session/create");
        Assert.Equal("/work", Json.Str(Json.Obj(Json.Obj(create["args"])["request"])["cwd"]));
        conn.Receive(new JsonObject { ["id"] = Json.Str(create["id"]), ["value"] = new JsonObject { ["sessionId"] = "s1" } });
        Assert.Contains(sent, s => Json.Str(s["id"]) == "control" && Json.Str(s["open"]) == "session/control");
        Assert.Contains(sent, s => Json.Str(s["id"]) == "session" && Json.Str(s["open"]) == "session/follow");
        Assert.Contains(sent, s => Json.Str(s["id"]) == "jobs" && Json.Str(s["open"]) == "job/list");
        Assert.Empty(got);
        conn.Receive(new JsonObject
        {
            ["id"] = "session",
            ["item"] = new JsonObject
            {
                ["type"] = "snapshot",
                ["projections"] = new JsonObject { ["values"] = new JsonObject { ["workingDirectory"] = "/work", ["title"] = "T" } },
            },
        });
        var res = got.First(g => Json.Str(g["id"]) == "m1");
        Assert.Equal("s1", Json.Str(Json.Obj(res["result"])["sessionId"]));
        Assert.Contains(got, g => Json.Str(g["method"]) == "dsh/state" && Json.Bool(Json.Obj(g["params"])["opened"]));
    }

    [Fact]
    public void A_turn_streams_and_a_failed_attempt_is_dropped()
    {
        Open();
        Event("turn/start", new JsonObject());
        Assert.Contains(got, g => Json.Str(g["method"]) == "dsh/turn" && Json.Str(Json.Obj(g["params"])["state"]) == "started");
        got.Clear();
        Stream(new JsonObject { ["type"] = "start", ["attemptId"] = "a1", ["turn"] = 1, ["step"] = 1 });
        Stream(new JsonObject { ["type"] = "chunk", ["attemptId"] = "a1", ["chunk"] = new JsonObject { ["type"] = "text-delta", ["text"] = "Hel", ["index"] = 0 } });
        Stream(new JsonObject { ["type"] = "chunk", ["attemptId"] = "a1", ["chunk"] = new JsonObject { ["type"] = "text-delta", ["text"] = "lo", ["index"] = 0 } });
        var updates = got.Where(g => Json.Str(g["method"]) == "session/update").ToList();
        Assert.Equal(2, updates.Count);
        Assert.Equal("agent_message_chunk", UpdateKind(updates[0]));
        Assert.Equal("Hel", Json.Str(Json.Obj(Update(updates[0])["content"])["text"]));
        got.Clear();
        Stream(new JsonObject { ["type"] = "end", ["attemptId"] = "a1", ["outcome"] = new JsonObject { ["eventType"] = "error" } });
        Assert.Contains(got, g => UpdateKind(g) == "reply_dropped");
    }

    [Fact]
    public void An_approval_waits_for_the_manager_and_goes_back_to_dsh()
    {
        Open();
        conn.Receive(new JsonObject
        {
            ["id"] = "events",
            ["item"] = new JsonObject
            {
                ["type"] = "waterfall",
                ["eventId"] = "ev1",
                ["agentId"] = "s1",
                ["event"] = "approval/request",
                ["request"] = new JsonObject { ["callId"] = "", ["toolName"] = "bash", ["reason"] = "run ls" },
            },
        });
        var req = got.First(g => Json.Str(g["method"]) == "session/request_permission");
        Assert.Equal("ask:ev1", Json.Str(req["id"]));
        Assert.Equal("run ls", Json.Str(Json.Obj(req["params"])["reason"]));
        Assert.Equal("bash", Json.Str(Json.Obj(Json.Obj(req["params"])["toolCall"])["name"]));
        conn.Input(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = "ask:ev1",
            ["result"] = new JsonObject { ["outcome"] = new JsonObject { ["optionId"] = "allowed-once" } },
        });
        var call = sent.First(s => Json.Str(s["call"]) == "$events/result");
        Assert.Equal("allowed-once", Json.Str(Json.Obj(Json.Obj(call["args"])["outcome"])["value"]));
        Assert.Equal("ev1", Json.Str(Json.Obj(call["args"])["eventId"]));
    }

    [Fact]
    public void A_plan_review_question_is_asked_as_a_plan()
    {
        Open();
        conn.Receive(new JsonObject
        {
            ["id"] = "events",
            ["item"] = new JsonObject
            {
                ["type"] = "waterfall",
                ["eventId"] = "ev2",
                ["agentId"] = "s1",
                ["event"] = "user-questions/request",
                ["request"] = new JsonObject
                {
                    ["questions"] = new JsonArray
                    {
                        new JsonObject { ["intent"] = new JsonObject { ["kind"] = "plan-review" }, ["detail"] = "# Plan" },
                    },
                },
            },
        });
        Assert.Contains(got, g => Json.Str(g["method"]) == "dsh/plan" && Json.Str(Json.Obj(g["params"])["plan"]) == "# Plan");
    }
}
