using System.Text.Json.Nodes;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// LoginTests covers the sign-in bookkeeping that does not need a CLI: a
// sign-in that was never started reads "none", a code with no sign-in under
// way is refused, and cancelling one that is not there is harmless. Running a
// real CLI sign-in is exercised by the browser smoke.
public sealed class LoginTests
{
    [Fact]
    public void No_sign_in_reads_none()
    {
        var l = new Logins();
        var st = l.Snapshot("claude");
        Assert.Equal("none", (string)st["state"]!);
    }

    [Fact]
    public void A_code_with_no_sign_in_is_refused()
    {
        var l = new Logins();
        var (state, error) = l.Code("claude", "abc");
        Assert.Null(state);
        Assert.NotNull(error);
    }

    [Fact]
    public void A_blank_code_is_refused()
    {
        var l = new Logins();
        var (_, error) = l.Code("claude", "   ");
        Assert.NotNull(error);
    }

    [Fact]
    public void Cancelling_what_is_not_running_is_harmless()
    {
        var l = new Logins();
        l.Cancel("codex");
        Assert.Equal("none", (string)l.Snapshot("codex")["state"]!);
    }

    [Fact]
    public void An_unknown_method_is_refused()
    {
        var l = new Logins();
        var (state, error) = l.Start("claude", "nonsense");
        Assert.Null(state);
        Assert.NotNull(error);
    }
}