using System;
using System.IO;
using System.Net;
using AgentWorkbench;
using Xunit;

namespace AgentWorkbench.Tests;

// RemoteTests covers who may reach the workbench: this computer, or another
// device while access is on and it signs in with the pairing code.
public sealed class RemoteTests : IDisposable
{
    private readonly string dir;
    private readonly Store store;
    private readonly Remote remote;

    public RemoteTests()
    {
        dir = Path.Combine(Path.GetTempPath(), "aw-remote-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        store = new Store(Path.Combine(dir, "workbench.db"));
        remote = new Remote(store);
    }

    [Fact]
    public void Loopback_names_and_private_addresses()
    {
        Assert.True(Remote.LoopbackName("localhost"));
        Assert.True(Remote.LoopbackName("agent.localhost"));
        Assert.True(Remote.LoopbackName("127.0.0.1"));
        Assert.False(Remote.LoopbackName("10.0.0.5"));
        Assert.True(Remote.PrivateClient(IPAddress.Parse("10.0.0.5")));
        Assert.True(Remote.PrivateClient(IPAddress.Parse("192.168.1.9")));
        Assert.False(Remote.PrivateClient(IPAddress.Parse("8.8.8.8")));
    }

    [Fact]
    public void Off_serves_only_this_computer()
    {
        Assert.Equal("off", remote.Mode);
        Assert.True(remote.AllowedHost("localhost", IPAddress.Loopback, "agent.localhost"));
        Assert.False(remote.AllowedHost("10.0.0.5", IPAddress.Parse("10.0.0.5"), "agent.localhost"));
    }

    [Fact]
    public void Pairing_admits_a_private_device_and_refuses_a_public_host()
    {
        store.Set("pref.remoteAccess", "pairing");
        Assert.True(remote.AllowedHost("10.0.0.5", IPAddress.Parse("10.0.0.5"), "agent.localhost"));
        Assert.False(remote.AllowedHost("8.8.8.8", IPAddress.Parse("8.8.8.8"), "agent.localhost"));
        Assert.True(remote.AllowedHost("agent.localhost", IPAddress.Parse("8.8.8.8"), "agent.localhost"));
    }

    [Fact]
    public void The_pairing_code_signs_in_once_and_a_wrong_one_does_not()
    {
        store.Set("pref.remoteAccess", "pairing");
        var code = remote.PairingCode();
        Assert.True(code.Length >= 16);
        Assert.Equal("", remote.SignInFrom("10.0.0.5", "wrong", "", ""));
        var token = remote.SignInFrom("10.0.0.5", code, "", "");
        Assert.True(token.Length >= 16);
        Assert.Equal(1, remote.SignedIn());
        // Another wrong code does not end the session.
        Assert.Equal("", remote.SignInFrom("10.0.0.5", "wrong", "", ""));
        Assert.Equal(1, remote.SignedIn());
    }

    [Fact]
    public void Too_many_wrong_codes_block_the_address()
    {
        store.Set("pref.remoteAccess", "pairing");
        var code = remote.PairingCode();
        for (var i = 0; i < 10; i++) remote.SignInFrom("10.0.0.9", "wrong", "", "");
        Assert.Equal("", remote.SignInFrom("10.0.0.9", code, "", ""));
        // Another address is not blocked.
        Assert.True(remote.SignInFrom("10.0.0.10", code, "", "").Length > 0);
    }

    [Fact]
    public void Password_mode_checks_the_credentials()
    {
        store.Set("pref.remoteAccess", "password");
        remote.SaveCredentials("workbench", "s3cret-pass");
        Assert.Equal("", remote.SignInFrom("10.0.0.5", "", "workbench", "nope"));
        Assert.True(remote.SignInFrom("10.0.0.5", "", "workbench", "s3cret-pass").Length > 0);
        var (u, p) = remote.Credentials();
        Assert.Equal("workbench", u);
        Assert.Equal("s3cret-pass", p);
    }

    public void Dispose()
    {
        store.Dispose();
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }
}