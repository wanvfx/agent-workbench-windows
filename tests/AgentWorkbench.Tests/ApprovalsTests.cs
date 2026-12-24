using System;
using System.Collections.Generic;
using System.IO;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// ApprovalsTests covers the standing-approval file: the auto-approve marker
// line and the routine rules read from shared/approvals.toml.
public sealed class ApprovalsTests : IDisposable
{
    private readonly string dir;

    public ApprovalsTests()
    {
        dir = Path.Combine(Path.GetTempPath(), "aw-approvals-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "shared"));
    }

    [Fact]
    public void The_marker_must_be_the_first_line()
    {
        Assert.True(Approvals.AutoApproveSaid("auto-approve\n3 new mails"));
        Assert.False(Approvals.AutoApproveSaid("3 new mails\nauto-approve"));
        Assert.False(Approvals.AutoApproveSaid("auto-approve-now\n"));
        Assert.Equal("3 new mails", Approvals.WithoutAutoApprove("auto-approve\n3 new mails"));
        Assert.Equal("plain", Approvals.WithoutAutoApprove("plain"));
    }

    [Fact]
    public void A_rule_with_no_computers_runs_everywhere()
    {
        Assert.True(Approvals.RunsHere([]));
        Assert.True(Approvals.RunsHere([Environment.MachineName]));
        Assert.False(Approvals.RunsHere(["some-other-computer-xyz"]));
    }

    [Fact]
    public void Reads_the_routine_rules_of_approvals_toml()
    {
        File.WriteAllText(Path.Combine(dir, "shared", "approvals.toml"),
            "# rules\n[[rule]]\nid = \"r1\"\nkind = \"routine\"\nroutine = \"mail/Check mail\"\n\n[[rule]]\nid = \"r2\"\nkind = \"tool\"\ntool = \"Bash\"\n");
        var rules = Approvals.Read(dir);
        Assert.Equal(2, rules.Count);
        Assert.Equal("routine", rules[0].Kind);
        Assert.Equal("mail/Check mail", rules[0].Routine);
        Assert.Empty(rules[0].Computers);
    }

    [Fact]
    public void A_file_routine_is_auto_approved_only_with_a_rule_and_the_marker()
    {
        File.WriteAllText(Path.Combine(dir, "shared", "approvals.toml"),
            "[[rule]]\nid = \"r1\"\nkind = \"routine\"\nroutine = \"mail/Check mail\"\n");
        var v = new Routine { Name = "Check mail", CreatedBy = "file:mail" };
        Assert.True(Approvals.RoutineAutoApproved(dir, v, "auto-approve\nhello"));
        Assert.False(Approvals.RoutineAutoApproved(dir, v, "hello"));
        // A routine made in the page is never auto-approved.
        var page = new Routine { Name = "Check mail", CreatedBy = "page" };
        Assert.False(Approvals.RoutineAutoApproved(dir, page, "auto-approve\nhello"));
        // No rule for this routine: not approved.
        var other = new Routine { Name = "Other", CreatedBy = "file:mail" };
        Assert.False(Approvals.RoutineAutoApproved(dir, other, "auto-approve\nhello"));
    }

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }
}