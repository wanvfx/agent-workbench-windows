using System;
using System.Collections.Generic;
using System.IO;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// CatalogLockTests covers the assistants.lock.toml reader and writer: the
// same TOML shape the Go workbench writes.
public sealed class CatalogLockTests : IDisposable
{
    private readonly string dir;

    public CatalogLockTests()
    {
        dir = Path.Combine(Path.GetTempPath(), "aw-lock-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
    }

    [Fact]
    public void Writes_and_reads_back_the_installed_assistants()
    {
        var map = new Dictionary<string, CatalogLock.Entry>
        {
            ["mail"] = new()
            {
                Catalog = "https://github.com/winkidney/agent-workbench-assistants.git",
                Path = "mail",
                Commit = "0123456789abcdef",
                Files = new Dictionary<string, string> { ["assistant.toml"] = "aaa", ["tools/fetch.py"] = "bbb" },
            },
        };
        CatalogLock.Write(dir, map);
        var text = File.ReadAllText(Path.Combine(dir, CatalogLock.FileName));
        Assert.Contains("[assistants.mail]", text, StringComparison.Ordinal);
        Assert.Contains("  [assistants.mail.files]", text, StringComparison.Ordinal);
        var read = CatalogLock.Read(dir);
        Assert.True(read.ContainsKey("mail"));
        Assert.Equal("0123456789abcdef", read["mail"].Commit);
        Assert.Equal("mail", read["mail"].Path);
        Assert.Equal("aaa", read["mail"].Files["assistant.toml"]);
        Assert.Equal("bbb", read["mail"].Files["tools/fetch.py"]);
    }

    [Fact]
    public void A_missing_lock_reads_empty()
    {
        Assert.Empty(CatalogLock.Read(dir));
        Assert.Empty(CatalogLock.Read(Path.Combine(dir, "nope")));
    }

    [Fact]
    public void Digest_is_sha256_hex()
    {
        var d = CatalogUpdate.Digest(System.Text.Encoding.UTF8.GetBytes("abc"));
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", d);
    }

    [Fact]
    public void Reads_a_lock_written_by_hand_with_quoted_keys()
    {
        File.WriteAllText(Path.Combine(dir, CatalogLock.FileName),
            "[assistants.\"my-mail\"]\n  catalog = \"https://x/y.git\"\n  path = \"mail\"\n  commit = \"c1\"\n  [assistants.\"my-mail\".files]\n    \"assistant.toml\" = \"d1\"\n");
        var read = CatalogLock.Read(dir);
        Assert.True(read.ContainsKey("my-mail"));
        Assert.Equal("https://x/y.git", read["my-mail"].Catalog);
        Assert.Equal("d1", read["my-mail"].Files["assistant.toml"]);
    }

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }
}