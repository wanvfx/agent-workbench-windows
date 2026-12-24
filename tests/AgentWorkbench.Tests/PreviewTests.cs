using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// PreviewTests covers the preview service: a file preview's row in the store,
// the text check, and a session's preview tabs (what is kept and what is
// refused).
public sealed class PreviewTests : IDisposable
{
    private readonly string dir;
    private readonly string work;
    private readonly Manager m;
    private readonly Terminals terminals;

    public PreviewTests()
    {
        dir = Path.Combine(Path.GetTempPath(), "aw-preview-test-" + Guid.NewGuid().ToString("N"));
        work = Path.Combine(dir, "work");
        Directory.CreateDirectory(work);
        m = new Manager(new Store(Path.Combine(dir, "workbench.db")));
        terminals = new Terminals();
        Previews.SetStore(m.Store);
        Previews.CurrentUrl = "http://localhost:17890";
    }

    private Session NewSession()
    {
        return m.Create("claude", work, "Smoke", "", null);
    }

    [Fact]
    public void Text_is_valid_utf8_without_nul()
    {
        Assert.True(Previews.LooksText(Encoding.UTF8.GetBytes("# hello\n"), true));
        Assert.False(Previews.LooksText(new byte[] { 1, 2, 0, 3 }, true));
        Assert.False(Previews.LooksText(new byte[] { 0xC3, 0x28 }, true));
        // A head cut inside a character is still text when it is not the whole.
        Assert.True(Previews.LooksText(new byte[] { 0x61, 0xE4, 0xB8 }, false));
    }

    [Fact]
    public void A_file_preview_is_a_row_and_the_same_file_opens_the_same_preview()
    {
        File.WriteAllText(Path.Combine(work, "a.html"), "<html><body><h1>Hello preview</h1></body></html>");
        var s = NewSession();
        var (p1, g1, e1) = Previews.Create(m, s.ID, "file", "a.html", "", "", 0, Previews.CurrentUrl, dir);
        Assert.Null(e1);
        Assert.NotNull(p1);
        Assert.Equal("/a.html", p1!.Entry);
        Assert.EndsWith("/__preview/" + p1.ID, p1.URL, StringComparison.Ordinal);
        Assert.True(p1.Text);
        var (p2, _, e2) = Previews.Create(m, s.ID, "file", "a.html", "", "", 0, Previews.CurrentUrl, dir);
        Assert.Null(e2);
        Assert.Equal(p1.ID, p2!.ID);
        Assert.NotNull(Previews.Find(p1.ID));
        var resp = Previews.Response(p1);
        Assert.Contains("/__files/", Json.Str(resp["fileUrl"]), StringComparison.Ordinal);
        Assert.Contains("/a.html", Json.Str(resp["fileUrl"]), StringComparison.Ordinal);
        Assert.Null(Previews.Remove(p1.ID, m.Store));
        Assert.Null(Previews.Find(p1.ID));
        Assert.NotNull(Previews.Remove(p1.ID, m.Store));
    }

    [Fact]
    public void A_file_outside_the_session_folder_is_served_from_its_own_folder()
    {
        var other = Path.Combine(dir, "other");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "b.html"), "<html></html>");
        var s = NewSession();
        var (p, _, e) = Previews.Create(m, s.ID, "file", Path.Combine(other, "b.html"), "", "", 0, Previews.CurrentUrl, dir);
        Assert.Null(e);
        Assert.Equal(other, p!.Root);
        Assert.Equal("/b.html", p.Entry);
    }

    [Fact]
    public void A_preview_of_a_missing_file_is_refused()
    {
        var s = NewSession();
        var (p, _, e) = Previews.Create(m, s.ID, "file", "nope.html", "", "", 0, Previews.CurrentUrl, dir);
        Assert.Null(p);
        Assert.Contains("not found", e!, StringComparison.Ordinal);
    }

    [Fact]
    public void A_service_target_must_be_a_loopback_http_url()
    {
        var s = NewSession();
        var (_, _, e1) = Previews.Create(m, s.ID, "service", "", "http://example.com:80", "", 0, Previews.CurrentUrl, dir);
        Assert.NotNull(e1);
        var (_, _, e2) = Previews.Create(m, s.ID, "service", "", "http://127.0.0.1", "", 0, Previews.CurrentUrl, dir);
        Assert.NotNull(e2);
        var (_, _, e3) = Previews.Create(m, s.ID, "service", "", "", "x", 80, Previews.CurrentUrl, dir);
        Assert.Contains("between 1024 and 65535", e3!, StringComparison.Ordinal);
    }

    [Fact]
    public void Preview_tabs_keep_the_six_most_recent_files_and_validate_targets()
    {
        File.WriteAllText(Path.Combine(work, "a.html"), "<html></html>");
        var s = NewSession();
        var body = new JsonObject
        {
            ["tabs"] = new JsonArray(
                new JsonObject { ["kind"] = "file", ["path"] = "a.html" },
                new JsonObject { ["kind"] = "file", ["path"] = "missing.html" },
                new JsonObject { ["kind"] = "service", ["target"] = "http://127.0.0.1:3000" }),
            ["active"] = 0,
        };
        var (tabs, error) = PreviewTabsStore.Set(m, terminals, s.ID, body);
        Assert.Null(error);
        var arr = (JsonArray)tabs!["tabs"]!;
        Assert.Equal(3, arr.Count);
        Assert.NotNull(Json.Str(arr[0]!["stamp"]));
        Assert.True(Json.Bool(arr[1]!["missing"]));
        // A non-loopback target is refused.
        var bad = new JsonObject { ["tabs"] = new JsonArray(new JsonObject { ["kind"] = "service", ["target"] = "http://example.com:3000" }), ["active"] = -1 };
        Assert.NotNull(PreviewTabsStore.Set(m, terminals, s.ID, bad).error);
        // An unknown kind is refused.
        var bad2 = new JsonObject { ["tabs"] = new JsonArray(new JsonObject { ["kind"] = "weird" }), ["active"] = -1 };
        Assert.NotNull(PreviewTabsStore.Set(m, terminals, s.ID, bad2).error);
        // Past six, the rest is dropped.
        var many = new JsonObject { ["tabs"] = new JsonArray([.. Enumerable.Range(0, 8).Select(i => (JsonNode)new JsonObject { ["kind"] = "file", ["path"] = $"f{i}.html" })]), ["active"] = 99 };
        var (kept, kerr) = PreviewTabsStore.Set(m, terminals, s.ID, many);
        Assert.Null(kerr);
        Assert.Equal(PreviewTabsStore.MaxTabs, ((JsonArray)kept!["tabs"]!).Count);
        Assert.Equal(-1, (int)Json.Num(kept["active"]));
    }

    [Fact]
    public void A_terminal_tab_names_a_terminal()
    {
        var s = NewSession();
        var good = new JsonObject { ["tabs"] = new JsonArray(new JsonObject { ["kind"] = "terminal", ["terminal"] = "t" + new string('a', 32) }), ["active"] = -1 };
        Assert.Null(PreviewTabsStore.Set(m, terminals, s.ID, good).error);
        var bad = new JsonObject { ["tabs"] = new JsonArray(new JsonObject { ["kind"] = "terminal", ["terminal"] = "nope" }), ["active"] = -1 };
        Assert.NotNull(PreviewTabsStore.Set(m, terminals, s.ID, bad).error);
    }

    [Fact]
    public void Tabs_round_trip_through_the_store()
    {
        var s = NewSession();
        var body = new JsonObject { ["tabs"] = new JsonArray(new JsonObject { ["kind"] = "file", ["path"] = "a.html" }), ["active"] = 0 };
        PreviewTabsStore.Set(m, terminals, s.ID, body);
        var of = PreviewTabsStore.Of(m, terminals, s.ID);
        Assert.Single((JsonArray)of["tabs"]!);
        Assert.Equal("a.html", Json.Str(of["tabs"]![0]!["path"]));
        // Empty removes the row; the next read is the default.
        PreviewTabsStore.Set(m, terminals, s.ID, new JsonObject { ["tabs"] = new JsonArray(), ["active"] = -1 });
        var empty = PreviewTabsStore.Of(m, terminals, s.ID);
        Assert.Empty((JsonArray)empty["tabs"]!);
        Assert.Equal(-1, (int)Json.Num(empty["active"]));
    }


    [Fact]
    public void A_preview_origin_is_a_subdomain_of_the_page_host_when_the_listener_takes_every_host()
    {
        try
        {
            Previews.CurrentUrl = "http://agent.localhost:17890";
            Previews.SubdomainOrigins = true;
            Assert.Equal("http://p-abc123.agent.localhost:17890", Previews.UrlFor("abc123"));
            Previews.SubdomainOrigins = false;
            Assert.Equal("http://agent.localhost:17890/__preview/abc123", Previews.UrlFor("abc123"));
        }
        finally
        {
            Previews.SubdomainOrigins = false;
            Previews.CurrentUrl = "http://localhost:17890";
        }
    }

    [Fact]
    public void A_preview_host_names_the_preview_and_the_page_host()
    {
        Assert.True(Previews.TryPreviewHost("p-abc123.localhost:17890", out var id, out var page));
        Assert.Equal("abc123", id);
        Assert.Equal("localhost:17890", page);
        Assert.True(Previews.TryPreviewHost("p-abc123.agent.localhost:17890", out id, out page));
        Assert.Equal("agent.localhost:17890", page);
        Assert.False(Previews.TryPreviewHost("localhost:17890", out _, out _));
        Assert.False(Previews.TryPreviewHost("p-xyz.localhost:17890", out _, out _));
        Assert.False(Previews.TryPreviewHost("p-.localhost:17890", out _, out _));
    }
    public void Dispose()
    {
        terminals.Dispose();
        m.Dispose();
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }
}