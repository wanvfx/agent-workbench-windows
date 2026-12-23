using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// SubagentTests covers the Claude subagent reader: a parent's Agent call is
// linked to the subagent's own records through its meta file, and only the
// bounded tool calls and their results are shown under it.
public sealed class SubagentTests : IDisposable
{
    private readonly string dir;

    public SubagentTests()
    {
        dir = Path.Combine(Path.GetTempPath(), "aw-sub-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
    }

    [Fact]
    public void Maps_an_agent_call_to_its_subagent()
    {
        File.WriteAllText(Path.Combine(dir, "agent-abc.meta.json"),
            "{\"toolUseId\":\"toolu_1\",\"description\":\"look\",\"agentType\":\"general\"}");
        var map = ClaudeSubagent.ByTool(dir);
        Assert.Equal("abc", map["toolu_1"]);
    }

    [Fact]
    public void Reads_the_subagents_tool_calls_under_the_parent_call()
    {
        File.WriteAllText(Path.Combine(dir, "agent-abc.meta.json"), "{\"toolUseId\":\"toolu_1\"}");
        File.WriteAllLines(Path.Combine(dir, "agent-abc.jsonl"),
        [
            "{\"type\":\"assistant\",\"uuid\":\"u1\",\"timestamp\":\"2026-12-23T10:00:00Z\",\"message\":{\"role\":\"assistant\",\"content\":[{\"type\":\"tool_use\",\"id\":\"t1\",\"name\":\"Bash\",\"input\":{\"command\":\"dir\"}}]}}",
            "{\"type\":\"user\",\"uuid\":\"u2\",\"timestamp\":\"2026-12-23T10:00:01Z\",\"message\":{\"role\":\"user\",\"content\":[{\"type\":\"tool_result\",\"tool_use_id\":\"t1\",\"is_error\":false,\"content\":\"a b c\"}]}}",
        ]);
        var budget = ClaudeSubagent.PageBudget;
        var events = ClaudeSubagent.Tail(dir, "abc", "toolu_1", ref budget);
        Assert.Equal(2, events.Count);
        var first = events[0]["data"] as JsonObject;
        Assert.Equal("toolu_1", (string)first!["parent_tool_use_id"]!);
        Assert.StartsWith("sub:", (string)first["uuid"]!, StringComparison.Ordinal);
        var content = (JsonArray)first["message"]!["content"]!;
        Assert.Equal("tool_use", (string)content[0]!["type"]!);
        Assert.Equal("Bash", (string)content[0]!["name"]!);
        var second = (JsonArray)events[1]["data"]!["message"]!["content"]!;
        Assert.Equal("tool_result", (string)second[0]!["type"]!);
        Assert.Equal("a b c", (string)second[0]!["content"]!);
    }

    [Fact]
    public void A_missing_subagent_has_no_events()
    {
        var budget = ClaudeSubagent.PageBudget;
        Assert.Empty(ClaudeSubagent.Tail(dir, "nope", "toolu_x", ref budget));
        Assert.Empty(ClaudeSubagent.ByTool(dir));
    }

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }
}