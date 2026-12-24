using System;
using System.IO;
using System.Text.Json.Nodes;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// AssistantTopicsTests covers a continuous assistant's ongoing conversation:
// the state, the topic day, starting a new topic, and that a per-task
// assistant has none.
[Collection("wiki-home")]
public sealed class AssistantTopicsTests : IDisposable
{
    private readonly string dir;
    private readonly Manager m;
    private readonly Assistants assistants;

    public AssistantTopicsTests()
    {
        dir = Path.Combine(Path.GetTempPath(), "aw-topics-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        m = new Manager(new Store(Path.Combine(dir, "workbench.db")));
        assistants = new Assistants(m.Store);
    }

    [Fact]
    public void The_topic_day_starts_at_four()
    {
        var t = AssistantTopics.TopicDay(new DateTime(2026, 12, 24, 9, 0, 0));
        Assert.Equal(new DateTime(2026, 12, 24, 4, 0, 0), t);
        var early = AssistantTopics.TopicDay(new DateTime(2026, 12, 24, 2, 0, 0));
        Assert.Equal(new DateTime(2026, 12, 23, 4, 0, 0), early);
    }

    [Fact]
    public void A_topic_state_round_trips()
    {
        var st = new AssistantTopics.State { Current = "s1", Previous = ["s0"], RotateNext = true };
        AssistantTopics.SaveTopic(m.Store, "moss", st);
        var back = AssistantTopics.TopicState(m.Store, "moss");
        Assert.Equal("s1", back.Current);
        Assert.Equal(["s0"], back.Previous);
        Assert.True(back.RotateNext);
    }

    [Fact]
    public void A_new_topic_moves_the_current_one_to_previous()
    {
        AssistantTopics.SaveTopic(m.Store, "moss", new AssistantTopics.State { Current = "s1", Previous = ["s0"] });
        var ended = "";
        AssistantTopics.NewTopic(m.Store, "moss", AssistantTopics.TopicState(m.Store, "moss"), s => ended = s);
        var st = AssistantTopics.TopicState(m.Store, "moss");
        Assert.Equal("", st.Current);
        Assert.Equal(["s0", "s1"], st.Previous);
        Assert.Equal("s1", ended);
    }

    [Fact]
    public void A_moved_session_follows_in_the_topics()
    {
        AssistantTopics.SaveTopic(m.Store, "moss", new AssistantTopics.State { Current = "claude:tok", Previous = ["claude:old", "claude:tok2"] });
        AssistantTopics.TopicMoved(m.Store, "claude:tok", "claude:native");
        var st = AssistantTopics.TopicState(m.Store, "moss");
        Assert.Equal("claude:native", st.Current);
        Assert.Equal(["claude:old", "claude:tok2"], st.Previous);
    }

    [Fact]
    public void A_per_task_assistant_has_no_topic()
    {
        var (a, err) = assistants.New("Notes", "notes", "claude", "per-task");
        Assert.Null(err);
        Assert.Equal("", AssistantTopics.TopicNow(m, m.Store, assistants, "notes"));
        var nerr = AssistantTopics.NewTopicFor(m, m.Store, assistants, "notes");
        Assert.NotNull(nerr);
    }

    [Fact]
    public void A_continuous_assistant_with_no_topic_opens_fresh()
    {
        var (a, err) = assistants.New("Notes", "notes", "claude", "continuous");
        Assert.Null(err);
        var open = AssistantTopics.Open(m, m.Store, assistants, "notes");
        Assert.True(Json.Bool(open["fresh"]));
        Assert.Null(open["session"]);
    }

    [Fact]
    public void A_continuous_assistant_with_a_topic_opens_it()
    {
        var (a, err) = assistants.New("Notes", "notes", "claude", "continuous");
        Assert.Null(err);
        // A session that rests: its topic is current.
        var notesDir = Path.Combine(Agents.Home("assistants"), "notes");
        Directory.CreateDirectory(notesDir);
        var s = m.Create("claude", notesDir, "Topic", "", null);
        s.Status = "idle";
        s.Updated = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ssK");
        m.Store.Save(s);
        AssistantTopics.SaveTopic(m.Store, "notes", new AssistantTopics.State { Current = s.ID });
        var open = AssistantTopics.Open(m, m.Store, assistants, "notes");
        Assert.Equal(s.ID, Json.Str(open["session"]));
        Assert.Equal(s.ID, AssistantTopics.TopicNow(m, m.Store, assistants, "notes"));
    }


    [Fact]
    public void A_turn_past_the_context_limit_marks_the_topic_for_rotation()
    {
        var (a, err) = assistants.New("Notes", "notes", "claude", "continuous");
        Assert.Null(err);
        var notesDir = Path.Combine(Agents.Home("assistants"), "notes");
        Directory.CreateDirectory(notesDir);
        var s = m.Create("claude", notesDir, "Topic", "", null);
        AssistantTopics.SaveTopic(m.Store, "notes", new AssistantTopics.State { Current = s.ID });
        // Under the limit: nothing.
        AssistantTopics.TurnEnded(m, s.ID, notesDir, 100000, 200000);
        Assert.False(AssistantTopics.TopicState(m.Store, "notes").RotateNext);
        // Past it: the topic turns over on the next message.
        AssistantTopics.TurnEnded(m, s.ID, s.Cwd, 130000, 200000);
        Assert.True(AssistantTopics.TopicState(m.Store, "notes").RotateNext);
    }

    [Fact]
    public void Switching_to_continuous_starts_a_new_topic()
    {
        var (a, err) = assistants.New("Notes", "notes", "claude", "per-task");
        Assert.Null(err);
        AssistantTopics.SaveTopic(m.Store, "notes", new AssistantTopics.State { Current = "old", Previous = ["older"] });
        assistants.Patch("notes", new JsonObject { ["sessions"] = "continuous" });
        var st = AssistantTopics.TopicState(m.Store, "notes");
        Assert.Equal("", st.Current);
        Assert.Equal(["older", "old"], st.Previous);
    }
    public void Dispose()
    {
        m.Dispose();
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }
}