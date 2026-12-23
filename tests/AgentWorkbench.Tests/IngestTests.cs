using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// IngestTests covers the record an ingest writes: conversation turns read
// from native records, the Markdown record with secrets redacted.
public sealed class IngestTests
{
    private static JsonObject Native(string json) =>
        new() { ["seq"] = 0, ["session"] = "claude:s", ["kind"] = "native", ["data"] = JsonNode.Parse(json), ["time"] = "2026-12-23T10:00:00Z" };

    [Fact]
    public void Claude_turns_are_user_messages_and_assistant_replies()
    {
        var turns = new List<AssistantIngest.Turn>();
        AssistantIngest.AddExported(turns, Native("{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":\"please look\"}}"));
        AssistantIngest.AddExported(turns, Native("{\"type\":\"assistant\",\"message\":{\"role\":\"assistant\",\"content\":[{\"type\":\"text\",\"text\":\"looking now\"},{\"type\":\"tool_use\",\"id\":\"t1\",\"name\":\"Bash\",\"input\":{\"command\":\"dir\"}}]}}"));
        // A tool result is not a user turn.
        AssistantIngest.AddExported(turns, Native("{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":[{\"type\":\"tool_result\",\"tool_use_id\":\"t1\",\"content\":\"x\"}]}}"));
        Assert.Single(turns);
        Assert.Equal("please look", turns[0].User);
        Assert.Equal(2, turns[0].Reply.Count);
        Assert.Equal("looking now", turns[0].Reply[0]);
        Assert.Contains("`Bash`", turns[0].Reply[1], StringComparison.Ordinal);
    }

    [Fact]
    public void A_subagents_line_is_not_part_of_the_parent_turn()
    {
        var turns = new List<AssistantIngest.Turn>();
        AssistantIngest.AddExported(turns, Native("{\"type\":\"user\",\"message\":{\"content\":\"q\"}}"));
        AssistantIngest.AddExported(turns, Native("{\"type\":\"assistant\",\"parent_tool_use_id\":\"toolu_1\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"sub\"}]}}"));
        Assert.Single(turns);
        Assert.Empty(turns[0].Reply);
    }

    [Fact]
    public void The_record_redacts_secrets()
    {
        Assert.DoesNotContain("sk-abcdefghijklmnopqrstuvwx", AssistantIngest.Redact("key sk-abcdefghijklmnopqrstuvwx here"), StringComparison.Ordinal);
        Assert.Contains("[redacted]", AssistantIngest.Redact("password = hunter2hunter2"), StringComparison.Ordinal);
        Assert.Contains("https://[redacted]@", AssistantIngest.Redact("https://user:pass@example.com/x"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_markdown_record_names_the_turns_and_the_range()
    {
        var s = new Session { ID = "claude:abc", Agent = "claude", Cwd = "C:\\x", Title = "Notes" };
        var turns = new List<AssistantIngest.Turn>
        {
            new() { Time = "2026-12-23T10:00:00Z", User = "hello", Reply = { "hi" } },
            new() { Time = "2026-12-23T10:05:00Z", User = "second", Reply = { "ok" } },
        };
        var md = AssistantIngest.Markdown(s, turns, 1, new DateTime(2026, 12, 23, 11, 0, 0));
        Assert.Contains("# Notes", md, StringComparison.Ordinal);
        Assert.Contains("turns 2–2", md, StringComparison.Ordinal);
        Assert.Contains("## 2. User", md, StringComparison.Ordinal);
        Assert.Contains("second", md, StringComparison.Ordinal);
        Assert.DoesNotContain("hello", md, StringComparison.Ordinal);
    }
}