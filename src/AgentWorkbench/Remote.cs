using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// Who may reach the workbench (auth.go, access.go): this computer is open,
// other devices sign in with the method chosen in Settings (a pairing code
// or a password). A request from a loopback address that names a loopback
// host and carries no proxy header is this computer; anything else signs in.
internal sealed class Remote
{
    public const string CookieName = "wb_session";
    private const int SessionSeconds = 43200; // 12 hours
    private const int SignInLimit = 10; // failed sign-ins per client address and minute

    private static readonly string[] ProxyHeaders =
    [
        "Forwarded", "Via", "X-Forwarded-For", "X-Forwarded-Host", "X-Forwarded-Proto",
        "X-Real-Ip", "Cf-Connecting-Ip", "True-Client-Ip", "X-Client-Ip",
    ];

    private readonly Store store;
    private readonly object mu = new();
    // The listener is bound to every address (http://+:port/), so other
    // devices can reach the workbench.
    public bool BindAll { get; set; }
    // Signed-in pairing sessions: token -> expiry (UTC).
    private readonly Dictionary<string, DateTime> sessions = new();
    // Failed sign-ins per client address: times within the last minute.
    private readonly Dictionary<string, List<DateTime>> attempts = new();

    public Remote(Store store)
    {
        this.store = store;
    }

    public string Mode
    {
        get
        {
            var v = store.Get("pref.remoteAccess") ?? "off";
            return v is "pairing" or "password" ? v : "off";
        }
    }

    public bool LocalSignin => store.Get("pref.localSignin") == "1";

    // PairingCode is the code shown in Settings and written to pairing-code in
    // the data directory; generated once and kept.
    public string PairingCode()
    {
        var code = store.Get("remote.pairingCode");
        if (!string.IsNullOrEmpty(code) && code.Length >= 16) return code!;
        code = Token();
        store.Set("remote.pairingCode", code);
        try
        {
            Paths.EnsureDataDir();
            File.WriteAllText(Path.Combine(Paths.DataDir, "pairing-code"), code);
        }
        catch (Exception)
        {
            // The settings copy is what the page reads.
        }
        return code;
    }

    public (string user, string pass) Credentials()
    {
        var user = store.Get("remote.username");
        var pass = store.Get("remote.password");
        if (string.IsNullOrEmpty(user)) user = "workbench";
        return (user!, pass ?? "");
    }

    public void SaveCredentials(string user, string pass)
    {
        if (!string.IsNullOrEmpty(user)) store.Set("remote.username", user);
        if (!string.IsNullOrEmpty(pass)) store.Set("remote.password", pass);
    }

    private static string Token()
    {
        var bytes = RandomNumberGenerator.GetBytes(16);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    // IsThisComputer: a browser on this machine. A plain tunnel or proxy that
    // adds no headers still looks like one; for those, sign-in on this
    // computer can be turned on (LocalSignin).
    public static bool IsThisComputer(HttpListenerRequest req)
    {
        var remote = req.RemoteEndPoint?.Address;
        if (remote == null || !IPAddress.IsLoopback(remote)) return false;
        foreach (var h in ProxyHeaders)
        {
            if (req.Headers[h] != null) return false;
        }
        return LoopbackName(req.Url?.Host ?? "");
    }

    internal static bool LoopbackName(string host)
    {
        var name = host.ToLowerInvariant();
        // Strip the port when present.
        if (name.StartsWith('['))
        {
            var end = name.IndexOf(']');
            if (end > 0) name = name[1..end];
        }
        else if (name.Count(c => c == ':') == 1)
        {
            name = name[..name.IndexOf(':')];
        }
        name = name.Trim('.', '[', ']');
        if (name == "localhost" || name.EndsWith(".localhost", StringComparison.Ordinal)) return true;
        return IPAddress.TryParse(name, out var ip) && IPAddress.IsLoopback(ip);
    }

    internal static bool PrivateClient(IPAddress? addr)
    {
        if (addr == null) return false;
        if (IPAddress.IsLoopback(addr)) return true;
        if (addr.IsIPv4MappedToIPv6) addr = addr.MapToIPv4();
        var b = addr.GetAddressBytes();
        if (b.Length == 4)
        {
            // 10/8, 172.16/12, 192.168/16, 169.254/16, 100.64/10 (CGNAT).
            if (b[0] == 10) return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            if (b[0] == 169 && b[1] == 254) return true;
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true;
            return false;
        }
        // IPv6: fc00::/7 (ULA) and fe80::/10 (link-local).
        if ((b[0] & 0xFE) == 0xFC) return true;
        if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80) return true;
        return false;
    }

    // Allowed tells whether the request may be served at all: host name and
    // source address.
    public bool Allowed(HttpListenerRequest req, string hostName) =>
        AllowedHost(req.Url?.Host ?? "", req.RemoteEndPoint?.Address, hostName);

    // AllowedHost is Allowed without a request, for a test: host name,
    // source address and the canonical host name.
    public bool AllowedHost(string rawHost, IPAddress? remote, string hostName)
    {
        var host = rawHost.ToLowerInvariant();
        var loopbackHost = host == hostName || host == "localhost" || host == "127.0.0.1" || host == "[::1]";
        if (loopbackHost && IPAddress.IsLoopback(remote ?? IPAddress.Loopback)) return true;
        if (Mode == "off") return false;
        // Another device: private addresses are fine; public ones only under
        // the canonical host name.
        if (PrivateClient(remote)) return true;
        return string.Equals(host, hostName, StringComparison.OrdinalIgnoreCase);
    }

    // Authenticated: this computer needs no sign-in unless LocalSignin is on;
    // another device needs a live session cookie (pairing) or valid Basic
    // credentials (password).
    public bool Authenticated(HttpListenerRequest req, bool local)
    {
        if (local && !LocalSignin) return true;
        var mode = Mode;
        if (mode == "off") return false;
        var token = req.Cookies[CookieName]?.Value ?? "";
        if (token.Length > 0 && Live(token)) return true;
        if (mode == "password" && CheckBasic(req)) return true;
        return false;
    }

    private bool Live(string token)
    {
        lock (mu)
        {
            if (!sessions.TryGetValue(token, out var until)) return false;
            if (until <= DateTime.UtcNow)
            {
                sessions.Remove(token);
                return false;
            }
            return true;
        }
    }

    public bool CheckBasic(HttpListenerRequest req)
    {
        var header = req.Headers["Authorization"] ?? "";
        if (!header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            var raw = Encoding.UTF8.GetString(Convert.FromBase64String(header[6..].Trim()));
            var cut = raw.IndexOf(':');
            if (cut < 0) return false;
            var (user, pass) = Credentials();
            if (pass.Length == 0) return false;
            return FixedTime(user, raw[..cut]) && FixedTime(pass, raw[(cut + 1)..]);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool FixedTime(string a, string b)
    {
        var x = Encoding.UTF8.GetBytes(a);
        var y = Encoding.UTF8.GetBytes(b);
        return x.Length == y.Length && CryptographicOperations.FixedTimeEquals(x, y);
    }

    // TooMany says the client address has failed too often in the last minute.
    public bool TooMany(HttpListenerRequest req) => TooManyFrom(req.RemoteEndPoint?.Address?.ToString() ?? "");

    public bool TooManyFrom(string ip)
    {
        lock (mu)
        {
            if (!attempts.TryGetValue(ip, out var list)) return false;
            var cutoff = DateTime.UtcNow.AddMinutes(-1);
            list.RemoveAll(t => t < cutoff);
            return list.Count >= SignInLimit;
        }
    }

    private void Failed(HttpListenerRequest req)
    {
        var ip = req.RemoteEndPoint?.Address?.ToString() ?? "";
        lock (mu)
        {
            if (!attempts.TryGetValue(ip, out var list)) attempts[ip] = list = [];
            list.Add(DateTime.UtcNow);
        }
    }

    // SignIn checks a pasted code (pairing) or credentials (password) and
    // returns the session token, or "" when it is wrong.
    public string SignIn(HttpListenerRequest req, string code, string user, string pass) =>
        SignInFrom(req.RemoteEndPoint?.Address?.ToString() ?? "", code, user, pass);

    // SignInFrom is SignIn without a request, for a test: the client address
    // and what was pasted.
    public string SignInFrom(string ip, string code, string user, string pass)
    {
        if (TooManyFrom(ip)) return "";
        var mode = Mode;
        var ok = false;
        if (mode == "pairing")
        {
            ok = code.Length > 0 && FixedTime(PairingCode(), code.Trim());
        }
        else if (mode == "password")
        {
            var (u, p) = Credentials();
            ok = p.Length > 0 && FixedTime(u, user) && FixedTime(p, pass);
        }
        if (!ok)
        {
            lock (mu)
            {
                if (!attempts.TryGetValue(ip, out var list)) attempts[ip] = list = [];
                list.Add(DateTime.UtcNow);
            }
            return "";
        }
        var token = Token();
        lock (mu) sessions[token] = DateTime.UtcNow.AddSeconds(SessionSeconds);
        return token;
    }

    // SignOutOthers ends every session except the one the request carries and
    // says how many were ended.
    public int SignOutOthers(HttpListenerRequest req)
    {
        var mine = req.Cookies[CookieName]?.Value ?? "";
        lock (mu)
        {
            var ended = sessions.Keys.Count(k => k != mine);
            foreach (var k in sessions.Keys.Where(k => k != mine).ToList()) sessions.Remove(k);
            return ended;
        }
    }

    public int SignedIn()
    {
        lock (mu)
        {
            var now = DateTime.UtcNow;
            foreach (var k in sessions.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList()) sessions.Remove(k);
            return sessions.Count;
        }
    }
}
