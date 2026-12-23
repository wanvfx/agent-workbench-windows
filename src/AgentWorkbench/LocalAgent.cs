using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace AgentWorkbench;

// The command on this computer that acts for the user (local_agent.go): a
// request is admitted when it comes from a local address, carries no proxy
// header, and presents the token kept in agent-token in the data directory.
// The page's own sign-in does not apply here: this is not a page.
internal sealed class LocalAgent
{
    public const string Header = "X-Workbench-Agent";
    public const string TokenFile = "agent-token";

    private readonly string token;

    public LocalAgent()
    {
        // A new token each start: an older one stops working.
        token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        try
        {
            Directory.CreateDirectory(Paths.DataDir);
            File.WriteAllText(Path.Combine(Paths.DataDir, TokenFile), token, new UTF8Encoding(false));
        }
        catch (Exception)
        {
            // Without the file no command can present it; the token is still
            // in memory and the routes stay closed to others.
        }
    }

    // Authorized: a local address, no proxy header, and the token.
    public bool Authorized(HttpListenerRequest req)
    {
        if (req.RemoteEndPoint?.Address is not { } remote || !LocalAddress(remote)) return false;
        foreach (var h in new[] { "Cf-Connecting-Ip", "X-Forwarded-For", "Forwarded", "Origin" })
        {
            if (req.Headers[h] != null) return false;
        }
        var got = req.Headers[Header] ?? "";
        var a = Encoding.UTF8.GetBytes(got);
        var b = Encoding.UTF8.GetBytes(token);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static bool LocalAddress(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != ip.AddressFamily) continue;
                    var a = ua.Address.GetAddressBytes();
                    var b = ip.GetAddressBytes();
                    if (a.Length != b.Length) continue;
                    var same = true;
                    for (var i = 0; i < a.Length; i++) { if (a[i] != b[i]) { same = false; break; } }
                    if (same) return true;
                }
            }
        }
        catch (Exception)
        {
            // No interface information: only loopback then.
        }
        return false;
    }
}