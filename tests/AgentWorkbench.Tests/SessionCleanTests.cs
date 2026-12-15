using System;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// Session.Clean is what keeps one folder from being listed as two projects:
// the .NET long-path prefix and a trailing separator both have to go, and
// nothing the user typed may change.
public sealed class SessionCleanTests
{
    [Theory]
    [InlineData(@"C:\Users\me\project", @"C:\Users\me\project")]
    [InlineData(@"\\?\C:\Users\me\project", @"C:\Users\me\project")]
    [InlineData(@"\\?\D:\我的文档\Documents\新项目", @"D:\我的文档\Documents\新项目")]
    [InlineData(@"C:\work\app\", @"C:\work\app")]
    [InlineData(@"C:\work\app/", @"C:\work\app")]
    [InlineData("", "")]
    public void Clean_removes_the_long_path_prefix_and_a_trailing_separator(string input, string want)
    {
        Assert.Equal(want, Session.Clean(input));
    }

    [Fact]
    public void Clean_keeps_a_drive_root()
    {
        // "C:\" is three characters and ends in a separator; trimming it would
        // leave "C:", which is not the same folder on Windows.
        Assert.Equal(@"C:\", Session.Clean(@"C:\"));
    }

    [Fact]
    public void Clean_keeps_the_users_case()
    {
        // Windows compares paths without case, but the label the page shows is
        // the user's own spelling; lowercasing it would read as a bug.
        Assert.Equal(@"C:\Users\Administrator\Downloads", Session.Clean(@"\\?\C:\Users\Administrator\Downloads"));
    }

    [Fact]
    public void Clean_turns_a_long_UNC_path_back_into_its_network_form()
    {
        // \\?\UNC\server\share is the long form of \\server\share, and the two
        // must group together.
        Assert.Equal(@"\\server\share", Session.Clean(@"\\?\UNC\server\share"));
    }

    [Fact]
    public void Clean_is_idempotent()
    {
        var once = Session.Clean(@"\\?\C:\a\b\");
        Assert.Equal(once, Session.Clean(once));
    }

    [Fact]
    public void Clean_leaves_a_name_that_merely_looks_like_a_prefix()
    {
        Assert.Equal(@"C:\a\?b", Session.Clean(@"C:\a\?b"));
    }
}