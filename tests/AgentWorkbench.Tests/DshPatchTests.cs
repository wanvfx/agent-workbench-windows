using System;
using System.IO;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// DshPatchTests covers the web-profile engine's launch pieces (upstream dsh.go):
// the version check, the overlay patch and the bridge plugin written to disk.
public sealed class DshPatchTests : IDisposable
{
    private readonly string dir;

    public DshPatchTests()
    {
        dir = Path.Combine(Path.GetTempPath(), "aw-dshpatch-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }

    [Theory]
    [InlineData("0.3.0", true, true)]
    [InlineData("v0.3.12", true, true)]
    [InlineData("0.3.0-rc.4", true, true)]
    [InlineData("0.3.0-rc.10", true, true)]
    [InlineData("0.3.0-rc.3", true, false)]
    [InlineData("0.4.0", true, false)]
    [InlineData("1.2.3", true, false)]
    [InlineData("not a version", false, false)]
    public void Reads_dsh_versions(string version, bool known, bool supported)
    {
        var (k, s) = DshCli.Version(version);
        Assert.Equal(known, k);
        Assert.Equal(supported, s);
    }

    [Fact]
    public void Patch_writes_the_bridge_and_the_overlay()
    {
        var patch = DshCli.Patch(dir);
        var dsh = Path.Combine(dir, "dsh");
        Assert.Equal(Path.Combine(dsh, "patch.yml"), patch);
        Assert.Equal(DshBridge.Source, File.ReadAllText(Path.Combine(dsh, "bridge.mjs")));
        var yml = File.ReadAllText(patch);
        Assert.Contains("- id: magi-dock-bridge", yml);
        Assert.Contains("name: 'file:///", yml);
        Assert.Contains("bridge.mjs'", yml);
        Assert.Contains("- { id: webserver, disabled: true }", yml);
        Assert.Contains("- { id: config-editor, disabled: true }", yml);
        Assert.Contains("root: '", yml);
        Assert.Contains("storages'", yml);
        Assert.Equal(["--profile", "web", "--patch", patch], DshCli.WebArgs(patch));
    }

    [Fact]
    public void File_url_is_a_module_address()
    {
        var url = DshCli.FileUrl(@"C:\Users\me\AppData\Local\Temp\aw dsh\bridge.mjs");
        Assert.Equal("file:///C:/Users/me/AppData/Local/Temp/aw%20dsh/bridge.mjs", url);
    }
}
