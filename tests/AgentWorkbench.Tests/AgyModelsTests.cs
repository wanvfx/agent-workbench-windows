using System.Linq;
using System.Text.Json.Nodes;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// AgyModelsTests covers reading `agy models`: lines of model and effort
// grouped by base id, the first line the CLI default, efforts ordered.
public sealed class AgyModelsTests
{
    [Fact]
    public void Splits_a_model_id_into_model_and_effort()
    {
        Assert.Equal(("gemini-3-pro", "high"), Probe.SplitModelEffort("gemini-3-pro-high"));
        Assert.Equal(("gemini-3-pro", "xhigh"), Probe.SplitModelEffort("gemini-3-pro-xhigh"));
        Assert.Equal(("gemini-3-pro", ""), Probe.SplitModelEffort("gemini-3-pro"));
    }

    [Fact]
    public void Groups_efforts_under_the_base_model()
    {
        var raw = "Fetching models...\n" +
                  "\x1b[32mgemini-3-pro-high\x1b[0m   Gemini 3 Pro (High)\n" +
                  "gemini-3-pro-low    Gemini 3 Pro (Low)\n" +
                  "gemini-3-pro-medium Gemini 3 Pro (Medium)\n" +
                  "gemini-3-flash-high Gemini 3 Flash (High)\n";
        var models = Probe.ParseAgyModels(raw);
        Assert.Equal(2, models.Count);
        var pro = (JsonObject)models[0]!;
        Assert.Equal("gemini-3-pro", (string)pro["id"]!);
        Assert.Equal("Gemini 3 Pro", (string)pro["displayName"]!);
        Assert.True((bool)pro["isDefault"]!);
        Assert.Equal("high", (string)pro["defaultReasoningEffort"]!);
        Assert.Equal(["low", "medium", "high"], ((JsonArray)pro["supportedEffortLevels"]!).Select(x => (string)x!).ToArray());
        var flash = (JsonObject)models[1]!;
        Assert.Equal("gemini-3-flash", (string)flash["id"]!);
        Assert.False((bool)flash["isDefault"]!);
        Assert.Null(flash["defaultReasoningEffort"]);
    }

    [Fact]
    public void Default_effort_applies_only_when_the_model_supports_it()
    {
        var models = new JsonArray
        {
            new JsonObject { ["id"] = "a", ["defaultReasoningEffort"] = "high", ["supportedEffortLevels"] = new JsonArray { "low", "high" } },
            new JsonObject { ["id"] = "b", ["supportedEffortLevels"] = new JsonArray { "low" } },
        };
        Assert.Equal("high", Probe.AgyDefaultEffort(models, "a"));
        Assert.Equal("", Probe.AgyDefaultEffort(models, "b"));
    }

    [Fact]
    public void Garbage_lines_are_ignored()
    {
        var models = Probe.ParseAgyModels("not a model\n\n  warning: something\n");
        Assert.Empty(models);
    }
}