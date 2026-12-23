using System;
using System.IO;
using System.Linq;
using System.Text;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// WikiTests covers the read-only wiki browser's backend (upstream wiki.go):
// the page lists Markdown, refuses a path that leaves the wiki, and never
// writes. The fixtures are a temporary assistants repository, so a test never
// touches the user's own ~/assistants.
// One collection: USERPROFILE is process-wide, so these fixtures must not run
// beside each other.
[Collection("wiki-home")]
public sealed class WikiTests : IDisposable
{
    private readonly string home;
    private readonly string root;
    private readonly string wiki;
    private readonly string originalHome;

    public WikiTests()
    {
        originalHome = Environment.GetEnvironmentVariable("AGENT_WORKBENCH_HOME") ?? "";
        home = Path.Combine(Path.GetTempPath(), "aw-wiki-test-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(home, "assistants");
        wiki = Path.Combine(root, "shared", "wiki");
        Directory.CreateDirectory(Path.Combine(wiki, "topics"));
        Directory.CreateDirectory(Path.Combine(wiki, "assets"));
        Directory.CreateDirectory(Path.Combine(wiki, ".hidden"));
        Environment.SetEnvironmentVariable("AGENT_WORKBENCH_HOME", home);
        Write("index.md", "# 索引\n\n- [路由](topics/routing.md)\n");
        Write("topics/routing.md", "# 路由说明\n\n参见[测试](testing.md)。\n");
        Write("topics/testing.md", "# 测试策略\n\n返回[路由](routing.md)。\n");
        Write("assets/pixel.png", "");
        Write("readme.txt", "not markdown\n");
        Write(".hidden/secret.md", "# hidden\n");
    }

    private void Write(string rel, string text)
    {
        var full = Path.Combine(wiki, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        if (rel.EndsWith(".png", StringComparison.Ordinal))
        {
            File.WriteAllBytes(full, Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
            return;
        }
        File.WriteAllText(full, text, new UTF8Encoding(false));
    }

    [Fact]
    public void Lists_every_markdown_page_once()
    {
        var root = Wiki.Root(out var error);
        Assert.Null(error);
        Assert.NotNull(root);
        var result = Wiki.Read(root!);
        var paths = result.Pages.Select(p => (string)p!["path"]!).ToList();
        Assert.Contains("index.md", paths);
        Assert.Contains("topics/routing.md", paths);
        Assert.Contains("topics/testing.md", paths);
        Assert.DoesNotContain("readme.txt", paths);
        Assert.DoesNotContain(paths, p => p.StartsWith('.'));
        Assert.All(paths, p => Assert.DoesNotContain('\\', p));
        Assert.False(result.Truncated);
    }

    [Fact]
    public void KeepsChineseTextAndTrailingNewlines()
    {
        var root = Wiki.Root(out _)!;
        var page = Wiki.Read(root).Pages.First(p => (string)p!["path"]! == "topics/routing.md");
        var text = (string)page!["text"]!;
        Assert.Contains("路由说明", text, StringComparison.Ordinal);
        Assert.EndsWith("\n", text, StringComparison.Ordinal);
        Assert.True((long)page["size"]! > 0L);
    }

    [Fact]
    public void Refuses_a_path_that_leaves_the_wiki()
    {
        var root = Wiki.Root(out _)!;
        Assert.Null(Wiki.Resolve(root, "../../outside.png", out var climbing));
        Assert.Equal("outside", climbing);
        Assert.Null(Wiki.Resolve(root, "/etc/passwd.png", out _));
        Assert.Null(Wiki.Resolve(root, @"C:\Windows\win.png", out _));
    }

    [Fact]
    public void Resolves_a_page_inside_the_wiki()
    {
        var root = Wiki.Root(out _)!;
        var full = Wiki.Resolve(root, "topics/routing.md", out var error);
        Assert.Null(error);
        Assert.NotNull(full);
        Assert.True(File.Exists(full));
    }

    [Fact]
    public void Names_the_media_type_by_extension()
    {
        Assert.Equal("image/png", Wiki.Mime("a/b/pixel.png"));
        Assert.Equal("image/webp", Wiki.Mime("x.WEBP"));
        Assert.Equal("", Wiki.Mime("notes/plain.txt"));
        Assert.Equal("", Wiki.Mime("topics"));
    }

    [Fact]
    public void Tag_changes_when_a_page_changes()
    {
        var root = Wiki.Root(out _)!;
        var before = Wiki.Tag(root);
        Assert.StartsWith("\"w-", before, StringComparison.Ordinal);
        Assert.EndsWith("\"", before, StringComparison.Ordinal);
        File.AppendAllText(Path.Combine(wiki, "index.md"), "more\n", new UTF8Encoding(false));
        var after = Wiki.Tag(root);
        Assert.NotEqual(before, after);
    }

    [Fact]
    public void Tag_is_stable_while_nothing_changes()
    {
        var root = Wiki.Root(out _)!;
        Assert.Equal(Wiki.Tag(root), Wiki.Tag(root));
    }

    [Fact]
    public void MissingWikiIsEmptyNotAnError()
    {
        Directory.Delete(wiki, true);
        var root = Wiki.Root(out var error);
        Assert.Null(root);
        Assert.Null(error);
    }

    [Fact]
    public void Leaves_the_repository_alone()
    {
        // The browser only reads: a page's bytes are identical before and
        // after a read, and no file appears beside them.
        var root = Wiki.Root(out _)!;
        var path = Path.Combine(wiki, "topics", "routing.md");
        var before = File.ReadAllBytes(path);
        _ = Wiki.Read(root);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(wiki, "topics")).Length);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("AGENT_WORKBENCH_HOME", originalHome);
        try
        {
            Directory.Delete(home, true);
        }
        catch (Exception)
        {
            // A leftover temp folder is not a test failure.
        }
    }
}