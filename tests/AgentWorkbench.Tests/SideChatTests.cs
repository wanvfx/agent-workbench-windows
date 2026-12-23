using System;
using System.IO;
using System.Text.Json.Nodes;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// SideChatTests covers the side chat bookkeeping: one is opened per parent,
// marked so the sidebar leaves it out, and the link follows the session when
// the engine names it. Driving the engine itself is exercised by the browser
// smoke, since it starts a real CLI.
public sealed class SideChatTests : IDisposable
{
    private readonly string dir;
    private readonly Manager m;
    private readonly string parent;

    public SideChatTests()
    {
        dir = Path.Combine(Path.GetTempPath(), "aw-side-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        m = new Manager(new Store(Path.Combine(dir, "workbench.db")));
        // A parent session, created the way a new conversation is.
        parent = m.Create("claude", dir, "Parent", "", null).ID;
    }

    [Fact]
    public void Opens_one_side_chat_per_parent()
    {
        var (chat, error) = SideChats.Open(m, parent);
        Assert.Null(error);
        Assert.NotNull(chat);
        Assert.Equal(parent, (string)chat!["parent"]!);
        Assert.Equal("claude", (string)chat["agent"]!);
        Assert.Equal("idle", (string)chat["status"]!);
        var again = SideChats.Open(m, parent);
        Assert.Equal((string)chat["id"]!, (string)again.chat!["id"]!);
    }

    [Fact]
    public void Lists_the_chat_under_its_parent()
    {
        var (chat, _) = SideChats.Open(m, parent);
        var list = SideChats.List(m, parent);
        Assert.Single(list);
        Assert.Equal((string)chat!["id"]!, (string)list[0]["id"]!);
        Assert.Empty(SideChats.List(m, "some-other-parent"));
    }

    [Fact]
    public void Marks_the_chat_so_the_sidebar_skips_it()
    {
        var (chat, _) = SideChats.Open(m, parent);
        var id = (string)chat!["id"]!;
        Assert.True(SideChats.IsSide(m.Store, id));
        Assert.False(SideChats.IsSide(m.Store, parent));
    }

    [Fact]
    public void Closing_marks_it_closed_and_keeps_the_record()
    {
        var (chat, _) = SideChats.Open(m, parent);
        var id = (string)chat!["id"]!;
        Assert.True(SideChats.Close(m, id, true));
        var after = SideChats.View(m, id);
        Assert.Equal("closed", (string)after!["status"]!);
        Assert.Single(SideChats.List(m, parent));
    }

    [Fact]
    public void The_link_follows_the_session_to_its_native_id()
    {
        var (chat, _) = SideChats.Open(m, parent);
        var id = (string)chat!["id"]!;
        var native = "claude:native-1";
        SideChats.Moved(m.Store, id, native);
        Assert.False(SideChats.IsSide(m.Store, id));
        Assert.True(SideChats.IsSide(m.Store, native));
        Assert.Equal(parent, m.Store.Get(SideChats.ParentKey(native)));
    }

    [Fact]
    public void Opening_for_a_missing_parent_is_an_error()
    {
        var (chat, error) = SideChats.Open(m, "no-such-session");
        Assert.Null(chat);
        Assert.NotNull(error);
    }

    [Fact]
    public async System.Threading.Tasks.Task Sending_to_a_closed_chat_is_refused()
    {
        var (chat, _) = SideChats.Open(m, parent);
        var id = (string)chat!["id"]!;
        SideChats.Close(m, id, true);
        var result = await SideChats.Send(m, id, "hi", "r1");
        Assert.False(result.ok);
        Assert.NotNull(result.error);
    }

    public void Dispose()
    {
        m.Dispose();
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }
}