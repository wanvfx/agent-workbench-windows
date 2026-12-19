using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// A session the engine later names moves to its native id (manager.go's
// moveSessionRows). Its events move with it, or the page reading the new id
// sees a conversation that begins with the answer, no question and no
// thinking. Store.MoveEvents does the move; RepairMovedEvents redoes what
// earlier builds left behind.
public sealed class StoreMoveTests
{
    private static string PathFor() =>
        Path.Combine(Path.GetTempPath(), "awb-store-" + Guid.NewGuid().ToString("N") + ".db");

    [Fact]
    public void MoveEvents_takes_every_event_to_the_new_id()
    {
        var path = PathFor();
        try
        {
            using var store = new Store(path);
            store.Append("tok", "user", new JsonObject { ["text"] = "hello" });
            store.Append("tok", "turn_started", new JsonObject());
            store.Append("tok", "status", new JsonObject { ["status"] = "running" });
            store.MoveEvents("tok", "dsh:session-1");
            var events = store.EventsAfter(0, 100);
            Assert.Equal(3, events.Count);
            Assert.All(events, e => Assert.Equal("dsh:session-1", e.Session));
            Assert.Contains(events, e => e.Kind == "user");
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void MoveEvents_is_a_no_op_on_the_same_id()
    {
        var path = PathFor();
        try
        {
            using var store = new Store(path);
            store.Append("tok", "user", new JsonObject { ["text"] = "hello" });
            store.MoveEvents("tok", "tok");
            Assert.Single(store.EventsAfter(0, 100));
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void RepairMovedEvents_moves_what_an_earlier_build_left_behind()
    {
        var path = PathFor();
        try
        {
            {
                using var first = new Store(path);
                first.Append("tok", "user", new JsonObject { ["text"] = "deepseek msg" });
                first.Append("tok", "turn_started", new JsonObject());
                first.Append("native", "status", new JsonObject { ["id"] = "native", ["previousId"] = "tok" });
            }
            // Reopening is what runs the repair: it moves the rows the token
            // id still holds onto the session that named itself.
            using var second = new Store(path);
            var events = second.EventsAfter(0, 100);
            Assert.Equal(3, events.Count);
            Assert.All(events, e => Assert.Equal("native", e.Session));
            Assert.Contains(events, e => e.Kind == "user");
            Assert.Contains(events, e => e.Kind == "turn_started");
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }
}
