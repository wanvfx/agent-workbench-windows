using System.IO;
using System.Linq;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// CatalogTests covers the catalog reader: the assistant.toml fields the list
// shows, and which files of a catalog are part of an assistant's definition.
public sealed class CatalogTests
{
    [Fact]
    public void Reads_the_top_level_fields_of_an_assistant_toml()
    {
        var text = "name = \"Mail watch\"\n" +
                   "description = \"Watches the inbox\"\n" +
                   "agent = \"claude\"\n" +
                   "icon = \"bell\"\n" +
                   "capabilities = [\n  \"checks mail\",\n  \"sends a summary\",\n]\n" +
                   "requires = [\"gh\"]\n\n[options]\nname = \"ignored\"\n";
        var f = AssistantToml.Parse(text);
        Assert.Equal("Mail watch", f.Name);
        Assert.Equal("Watches the inbox", f.Description);
        Assert.Equal("claude", f.Agent);
        Assert.Equal("bell", f.Icon);
        Assert.Equal(["checks mail", "sends a summary"], f.Capabilities);
        Assert.Equal(["gh"], f.Requires);
    }

    [Fact]
    public void Reads_agents_list()
    {
        var f = AssistantToml.Parse("name = \"x\"\nagent = \"claude\"\nagents = [\"claude\", \"codex\"]\n");
        Assert.Equal(["claude", "codex"], f.Agents);
    }

    [Fact]
    public void Definition_files_are_the_assistants_own()
    {
        Assert.True(Catalogs.IsDefinitionFile("assistant.toml"));
        Assert.True(Catalogs.IsDefinitionFile("AGENTS.md"));
        Assert.True(Catalogs.IsDefinitionFile("tools/run.py"));
        Assert.True(Catalogs.IsDefinitionFile(".agents/skill.md"));
        Assert.True(Catalogs.IsDefinitionFile("examples/demo.md"));
        Assert.False(Catalogs.IsDefinitionFile("CLAUDE.md"));
        Assert.False(Catalogs.IsDefinitionFile("tools/__pycache__/x.pyc"));
        Assert.False(Catalogs.IsDefinitionFile("notes.txt"));
    }

    [Fact]
    public void Catalog_clones_go_under_the_data_dir()
    {
        var dir = Catalogs.Dir("https://github.com/example/assistants.git");
        Assert.Contains("catalogs", dir, System.StringComparison.Ordinal);
        Assert.Contains("assistants-", dir, System.StringComparison.Ordinal);
        Assert.NotEqual(dir, Catalogs.Dir("https://github.com/example/other.git"));
    }

    [Fact]
    public void Sources_default_to_the_official_catalog()
    {
        var dir = Path.Combine(Path.GetTempPath(), "aw-cat-test-" + System.Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var store = new Store(Path.Combine(dir, "workbench.db"));
        var list = Catalogs.Sources(store);
        Assert.Single(list);
        Assert.Equal(Catalogs.DefaultCatalog, (string)list[0]["url"]!);
        var (saved, error) = Catalogs.SetSources(store, new System.Text.Json.Nodes.JsonArray(
            new System.Text.Json.Nodes.JsonObject { ["url"] = "https://example.com/a.git" }));
        Assert.Null(error);
        Assert.Single(saved!);
        Assert.Equal("https://example.com/a.git", (string)Catalogs.Sources(store)[0]["url"]!);
        store.Dispose();
        try { Directory.Delete(dir, true); } catch (System.Exception) { }
    }
}
