using System;
using System.IO;
using System.Text.Json.Nodes;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// AgentMessagesTests covers what agents say to each other: the message record,
// its header and reply text, and what is refused (an empty message, an unknown
// target, a reply to your own message, too many messages at once).
public sealed class AgentMessagesTests : IDisposable
{
    private readonly string dir;
    private readonly Manager m;
    private readonly Assistants assistants;

    public AgentMessagesTests()
    {
        dir = Path.Combine(Path.GetTempPath(), "aw-agentmsg-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        m = new Manager(new Store(Path.Combine(dir, "workbench.db")));
        assistants = new Assistants(m.Store);
    }

    [Fact]
    public void An_empty_message_is_refused()
    {
        var (res, error) = AgentMessages.Ask(m, assistants, "", "main", "   ");
        Assert.Null(res);
        Assert.Contains("empty", error!, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_target_is_refused()
    {
        var (_, error) = AgentMessages.Ask(m, assistants, "", "no-such-assistant", "hello");
        Assert.NotNull(error);
        Assert.Contains("no assistant", error!, StringComparison.Ordinal);
    }

    [Fact]
    public void A_message_to_itself_is_refused()
    {
        // A session asking its own session is refused.
        var s = m.Create("claude", dir, "Chat", "", null);
        var (_, e2) = AgentMessages.Ask(m, assistants, s.ID, s.ID, "hello");
        Assert.NotNull(e2);
        Assert.Contains("that is this session", e2!, StringComparison.Ordinal);
    }

    [Fact]
    public void A_message_keeps_its_sender_and_text_and_the_header_names_the_reply()
    {
        var v = new AgentMessage
        {
            ID = "m-12345678", From = "claude:abc", FromLabel = "Mail: Check", To = "main", ToLabel = "Moss",
            Text = "check the mail", Created = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
        };
        m.Store.SaveMessage(v.ToJson());
        var read = AgentMessages.Get(m.Store, "m-12345678");
        Assert.NotNull(read);
        Assert.Equal("check the mail", read!.Text);
        Assert.Equal("claude:abc", read.From);
        var header = AgentMessages.Header(v);
        Assert.Contains("[From another session: Mail: Check · message m-12345678]", header, StringComparison.Ordinal);
        Assert.Contains("agent-workbench reply m-12345678", header, StringComparison.Ordinal);
        Assert.Contains("check the mail", header, StringComparison.Ordinal);
        var reply = AgentMessages.ReplyText(v, "claude:zzz", "done", false);
        Assert.Contains("[Reply from Moss · session claude:zzz · to your message m-12345678]", reply, StringComparison.Ordinal);
        Assert.Contains("done", reply, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reply_needs_a_message_and_text()
    {
        Assert.Contains("empty", AgentMessages.Reply(m, assistants, "", "m-12345678", "  ").error!, StringComparison.Ordinal);
        Assert.Contains("no such message", AgentMessages.Reply(m, assistants, "", "m-nope", "hi").error!, StringComparison.Ordinal);
    }

    [Fact]
    public void A_sender_cannot_reply_to_its_own_message()
    {
        var s = m.Create("claude", dir, "Chat", "", null);
        var v = new AgentMessage { ID = "m-aaaaaaaa", From = s.ID, FromLabel = "Chat", To = "main", ToLabel = "Moss", Text = "hi", Created = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") };
        m.Store.SaveMessage(v.ToJson());
        var (_, error) = AgentMessages.Reply(m, assistants, s.ID, "m-aaaaaaaa", "answer");
        Assert.NotNull(error);
        Assert.Contains("sent that message", error!, StringComparison.Ordinal);
    }

    [Fact]
    public void At_most_30_messages_in_ten_minutes_from_one_session()
    {
        var s = m.Create("claude", dir, "Chat", "", null);
        for (var i = 0; i < AgentMessages.RateMax; i++)
        {
            var v = new AgentMessage { ID = "m-rate" + i, From = s.ID, FromLabel = "Chat", To = "main", ToLabel = "Moss", Text = "hi", Created = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") };
            m.Store.SaveMessage(v.ToJson());
        }
        var (_, error) = AgentMessages.Ask(m, assistants, s.ID, "main", "one more");
        Assert.NotNull(error);
        Assert.Contains("refused", error!, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        m.Dispose();
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }
}
