using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// CodexRolloutTests covers Codex history from a rollout: completed items
// become item/completed events, a turn ends with turn/completed, and a
// subAgentActivity item is followed by that subagent thread's tool items.
public sealed class CodexRolloutTests : IDisposable
{
    private readonly string dir;
    private readonly string childRollout;

    public CodexRolloutTests()
    {
        dir = Path.Combine(Path.GetTempPath(), "aw-codex-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        childRollout = Path.Combine(dir, "rollout-child-1111.jsonl");
    }

    private static string Line(string type, string payload) => "{\"timestamp\":\"2026-12-23T10:00:00Z\",\"type\":\"" + type + "\",\"payload\":" + payload + "}";

    private List<JsonObject> Events(params string[] lines) =>
        CodexRollout.Events(lines, "codex:parent", child => child == "1111" ? childRollout : "");

    [Fact]
    public void Items_become_item_events_and_a_turn_ends_with_turn_completed()
    {
        var events = Events(
            Line("event_msg", "{\"type\":\"task_started\",\"turn_id\":\"turn1\"}"),
            Line("event_msg", "{\"type\":\"item_completed\",\"turn_id\":\"turn1\",\"item\":{\"type\":\"UserMessage\",\"id\":\"u1\",\"content\":[{\"type\":\"text\",\"text\":\"hello\"}]}}"),
            Line("event_msg", "{\"type\":\"item_completed\",\"turn_id\":\"turn1\",\"item\":{\"type\":\"AgentMessage\",\"id\":\"a1\",\"content\":[{\"type\":\"Text\",\"text\":\"hi there\"}]}}"),
            Line("event_msg", "{\"type\":\"task_complete\",\"turn_id\":\"turn1\",\"duration_ms\":1200}"));
        Assert.Equal(3, events.Count);
        Assert.Equal("item/completed", (string)events[0]["data"]!["method"]!);
        Assert.Equal("userMessage", (string)events[0]["data"]!["params"]!["item"]!["type"]!);
        Assert.Equal("hello", (string)events[0]["data"]!["params"]!["item"]!["content"]![0]!["text"]!);
        Assert.Equal("agentMessage", (string)events[1]["data"]!["params"]!["item"]!["type"]!);
        Assert.Equal("hi there", (string)events[1]["data"]!["params"]!["item"]!["text"]!);
        Assert.Equal("turn/completed", (string)events[2]["data"]!["method"]!);
        Assert.Equal(1200L, (long)events[2]["data"]!["params"]!["turn"]!["durationMs"]!);
    }

    [Fact]
    public void A_subagent_activity_is_followed_by_its_threads_tool_items()
    {
        File.WriteAllLines(childRollout,
        [
            Line("event_msg", "{\"type\":\"task_started\",\"turn_id\":\"ct1\"}"),
            Line("event_msg", "{\"type\":\"item_completed\",\"turn_id\":\"ct1\",\"item\":{\"type\":\"AgentMessage\",\"id\":\"cm1\",\"content\":[{\"type\":\"Text\",\"text\":\"hidden\"}]}}"),
            Line("event_msg", "{\"type\":\"item_completed\",\"turn_id\":\"ct1\",\"item\":{\"type\":\"CommandExecution\",\"id\":\"c1\",\"command\":\"dir\",\"aggregatedOutput\":\"a b c\",\"status\":\"completed\"}}"),
            Line("event_msg", "{\"type\":\"item_completed\",\"turn_id\":\"ct1\",\"item\":{\"type\":\"FileChange\",\"id\":\"c2\",\"changes\":[{\"path\":\"x.txt\",\"kind\":\"update\",\"diff\":\"@@\"}]}}"),
        ]);
        var events = Events(
            Line("event_msg", "{\"type\":\"task_started\",\"turn_id\":\"turn1\"}"),
            Line("event_msg", "{\"type\":\"item_completed\",\"turn_id\":\"turn1\",\"item\":{\"type\":\"SubAgentActivity\",\"id\":\"sa1\",\"agentThreadId\":\"1111\",\"kind\":\"started\"}}"));
        // parent item + head + two child items
        Assert.Equal(4, events.Count);
        var head = events[1]["data"]!;
        Assert.Equal("workbench/subagent", (string)head["method"]!);
        Assert.Equal("1111", (string)head["params"]!["threadId"]!);
        Assert.Equal(0, (int)head["params"]!["earlier"]!);
        var first = events[2]["data"]!;
        Assert.Equal("1111", (string)first["workbenchChild"]!);
        Assert.Equal("item/completed", (string)first["method"]!);
        var item = first["params"]!["item"]!;
        Assert.Equal("commandExecution", (string)item["type"]!);
        Assert.Equal("dir", (string)item["command"]!);
        Assert.Equal("a b c", (string)item["aggregatedOutput"]!);
        var second = events[3]["data"]!["params"]!["item"]!;
        Assert.Equal("fileChange", (string)second["type"]!);
        Assert.Null(second["changes"]![0]!["diff"]);
    }

    [Fact]
    public void A_subagent_with_no_rollout_still_gets_its_head()
    {
        var events = Events(
            Line("event_msg", "{\"type\":\"item_completed\",\"turn_id\":\"t1\",\"item\":{\"type\":\"SubAgentActivity\",\"agentThreadId\":\"9999\",\"kind\":\"started\"}}"));
        Assert.Equal(2, events.Count);
        Assert.Equal("workbench/subagent", (string)events[1]["data"]!["method"]!);
        Assert.Equal("9999", (string)events[1]["data"]!["params"]!["threadId"]!);
    }

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }
}