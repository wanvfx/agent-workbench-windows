using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// RepositoryTests covers the checks on a repository address before any git
// runs: one line, not an option, and no sign-in kept in the address.
public sealed class RepositoryTests
{
    [Fact]
    public void A_plain_git_address_is_accepted()
    {
        Assert.Null(Repository.CloneUrl("https://github.com/you/assistants.git"));
        Assert.Null(Repository.CloneUrl("git@github.com:you/assistants.git"));
        Assert.Null(Repository.CloneUrl(@"C:\work\assistants-repo"));
    }

    [Fact]
    public void An_address_with_a_password_or_token_is_refused()
    {
        Assert.NotNull(Repository.CloneUrl("https://user:secret@github.com/you/assistants.git"));
        Assert.NotNull(Repository.CloneUrl("https://ghp_token@github.com/you/assistants.git"));
    }

    [Fact]
    public void An_empty_option_like_or_multiline_address_is_refused()
    {
        Assert.NotNull(Repository.CloneUrl(""));
        Assert.NotNull(Repository.CloneUrl("--upload-pack=evil"));
        Assert.NotNull(Repository.CloneUrl("https://github.com/a/b\nrm -rf"));
        Assert.NotNull(Repository.CloneUrl("https://github.com/a b"));
    }
}