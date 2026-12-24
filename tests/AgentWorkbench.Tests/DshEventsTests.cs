using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// DshEventsTests feeds a recorded dsh 0.3.0-rc.4 session (upstream
// testdata/dsh) through DshTranscript.Show: the rows the page draws, in the
// ACP session/update shapes the merged frontend's reader (applyAgy) expects.
public sealed class DshEventsTests
{
    private static List<DshShown> Shown(string name, string session = "session-test")
    {
        var path = Path.Combine(AppContext.BaseDirectory, "testdata", "dsh", name);
        var t = new DshTranscript(session);
        var res = new List<DshShown>();
        foreach (var line in File.ReadAllLines(path))
        {
            if (line.Trim().Length == 0) continue;
            var ev = JsonNode.Parse(line)!.AsObject();
            if (Json.Str(ev["type"]) == "session") continue; // the record header
            res.AddRange(t.Show(ev));
        }
        return res;
    }

    private static JsonObject Upd(JsonObject data) => Json.Obj(Json.Obj(data["params"])["update"]);

    private static string Update(JsonObject data) => Json.Str(Upd(data)["sessionUpdate"]);

    private static string Summary(List<DshShown> shown) =>
        string.Join(", ", shown.GroupBy(s => s.Kind == "notice" ? "notice" : Update(s.Data)).Select(g => g.Key + "=" + g.Count()));

    [Fact]
    public void A_recorded_session_shows_the_rows_the_page_draws()
    {
        var shown = Shown("session.record.jsonl");
        var summary = Summary(shown);
        Assert.True(shown.Count > 20, summary);
        var native = shown.Where(s => s.Kind == "native").ToList();
        Assert.All(native, s => Assert.Equal("session/update", Json.Str(s.Data["method"])));
        Assert.All(native, s => Assert.Equal("session-test", Json.Str(Json.Obj(s.Data["params"])["sessionId"])));
        var kinds = native.Select(s => Update(s.Data)).ToHashSet();
        foreach (var want in new[] { "user_message_chunk", "agent_message_chunk", "tool_call", "tool_call_update", "plan_proposal", "plan" })
        {
            Assert.True(kinds.Contains(want), "missing " + want + " in " + summary);
        }
        var names = native.Where(s => Update(s.Data) == "tool_call").Select(s => Json.Str(Upd(s.Data)["name"])).ToHashSet();
        Assert.Contains("Shell", names);
        Assert.Contains("Task", names);
        // exit_plan_mode is shown as a plan proposal, not a tool call.
        Assert.DoesNotContain("exit_plan_mode", names);
        // A subagent call is tied to the child session it started.
        Assert.Contains(native, s => Update(s.Data) == "tool_call_update" && Upd(s.Data)["childSession"] != null);
    }

    [Fact]
    public void A_recorded_subagent_shows_its_rows()
    {
        var shown = Shown("subagent.record.jsonl", "child-test");
        var summary = Summary(shown);
        Assert.True(shown.Count > 0, summary);
        var native = shown.Where(s => s.Kind == "native").ToList();
        Assert.All(native, s => Assert.Equal("child-test", Json.Str(Json.Obj(s.Data["params"])["sessionId"])));
        Assert.Contains(native, s => Update(s.Data) == "tool_call");
    }

    [Fact]
    public void Tool_output_keeps_its_exit_code_and_unwraps_file_content()
    {
        Assert.Equal("hello", DshEvents.Output("<path>a.txt</path>\n<type>file</type>\n<content>\nhello\n</content>"));
        var (code, rest, ok) = DshEvents.ExitCode("boom\n[exit code: 2]");
        Assert.True(ok);
        Assert.Equal(2, code);
        Assert.Equal("boom", rest);
        Assert.False(DshEvents.ExitCode("no marker here").Ok);
        var args = DshEvents.Arguments("{\"command\":\"ls\"}");
        Assert.Equal("ls", Json.Str(args["command"]));
        Assert.Equal("not json", Json.Str(DshEvents.Arguments("not json")["arguments"]));
        Assert.Equal("dsh reported an error.", DshEvents.Failure(new JsonObject()));
        Assert.Equal("E_X", DshEvents.Failure(new JsonObject { ["code"] = "E_X" }));
    }
}
