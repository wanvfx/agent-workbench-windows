using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// AssistantTests covers the assistant records: Moss (main) is always there
// and first, an edit never invents an assistant, and a new one is checked.
public sealed class AssistantTests : IDisposable
{
    private readonly string dir;
    private readonly Store store;
    private readonly Assistants assistants;

    public AssistantTests()
    {
        dir = Path.Combine(Path.GetTempPath(), "aw-assistant-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        store = new Store(Path.Combine(dir, "workbench.db"));
        assistants = new Assistants(store);
    }

    [Fact]
    public void Moss_is_always_there_and_first()
    {
        var list = assistants.All();
        Assert.Single(list);
        Assert.Equal("main", (string)list[0]["dir"]!);
        Assert.Equal("Moss", (string)list[0]["name"]!);
        var (made, error) = assistants.New("Mail", "mail", "claude", "per-task");
        Assert.Null(error);
        Assert.NotNull(made);
        var after = assistants.All();
        Assert.Equal(2, after.Count);
        Assert.Equal("main", (string)after[0]["dir"]!);
        Assert.Equal("mail", (string)after[1]["dir"]!);
    }

    [Fact]
    public void Editing_an_unknown_assistant_changes_nothing()
    {
        var result = assistants.Patch("catalog", new JsonObject { ["name"] = "Moss" });
        Assert.Null(result);
        Assert.Single(assistants.All());
    }

    [Fact]
    public void A_new_assistant_needs_a_name_a_folder_an_agent_and_a_sessions_choice()
    {
        Assert.NotNull(assistants.New("", "x", "claude", "per-task").error);
        Assert.NotNull(assistants.New("X", "Bad Dir", "claude", "per-task").error);
        Assert.NotNull(assistants.New("X", "x", "nonsense-agent", "per-task").error);
        Assert.NotNull(assistants.New("X", "x", "claude", "nonsense").error);
        var (made, error) = assistants.New("Weekly report", "weekly-report", "claude", "continuous");
        Assert.Null(error);
        Assert.Equal("weekly-report", (string)made!["dir"]!);
        // The same folder again is refused.
        Assert.NotNull(assistants.New("Another", "weekly-report", "claude", "per-task").error);
        // A second assistant with Moss's name is refused.
        Assert.NotNull(assistants.New("Moss", "moss-two", "claude", "per-task").error);
    }

    [Fact]
    public void The_folder_defaults_to_the_names_slug()
    {
        var (made, error) = assistants.New("Weekly Report!", "", "claude", "per-task");
        Assert.Null(error);
        Assert.Equal("weekly-report", (string)made!["dir"]!);
    }

    public void Dispose()
    {
        store.Dispose();
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }
}