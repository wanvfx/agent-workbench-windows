using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// The agent-workbench command (cmd/agent-workbench in the Go workbench): what
// an agent in a session runs to ask the workbench for something. It reads the
// running workbench's address from server.json and the token from agent-token
// in the data directory, and calls /api/local/*. The session it runs in comes
// from AGENT_WORKBENCH_SESSION.
internal static class AgentCli
{
    private const string UsageText =
        "usage: agent-workbench <command>\n" +
        "  routine list\n" +
        "  routine add --name NAME --message TEXT [--to this|ASSISTANT|SESSION]\n" +
        "              (--daily HH:MM [--days mon,tue] | --every 30m | --at \"YYYY-MM-DD HH:MM\" | --cron EXPR)\n" +
        "  routine rm ID\n" +
        "  session new [--folder DIR] [--agent claude|codex|agy] [--title T] TEXT\n" +
        "  assistant new NAME [--dir D] [--agent A] [--sessions per-task|continuous]\n" +
        "  assistant memory\n" +
        "  assistant clone URL\n" +
        "  assistant install --catalog URL --path P --dir D [--agent A]\n" +
        "  assistant update DIR [--apply]\n" +
        "  assistant reload\n" +
        "  assistant catalog [--url U]\n" +
        "  targets\n";

    // Run runs the command; the exit code is 0 on success.
    public static int Run(string[] args)
    {
        if (args.Length == 0) { Console.Error.WriteLine(UsageText); return 2; }
        var cmd = args[0];
        var rest = args.Skip(1).ToArray();
        // --data-dir may be given anywhere.
        var dataDir = Environment.GetEnvironmentVariable("AGENT_WORKBENCH_DATA_DIR") ?? Paths.DataDir;
        for (var i = 0; i < rest.Length; i++)
        {
            if (rest[i] == "--data-dir" && i + 1 < rest.Length)
            {
                dataDir = rest[i + 1];
                rest = [.. rest[..i], .. rest[(i + 2)..]];
                break;
            }
        }
        var (flags, pos) = ParseFlags(rest);
        try
        {
            var (method, path, body) = Build(cmd, flags, pos);
            var (status, text) = Call(dataDir, method, path, body);
            if (status >= 400)
            {
                Console.Error.WriteLine(text);
                return 1;
            }
            // ask --wait: wait here for the first reply (a caller with no
            // session, such as a terminal).
            if (cmd == "ask" && flags.TryGetValue("wait", out var waitSpec) && waitSpec.Length > 0)
            {
                var id = (JsonNode.Parse(text) as JsonObject)?["message"]?["id"]?.ToString() ?? "";
                var span = ParseWait(waitSpec);
                var until = DateTime.UtcNow.Add(span);
                while (id.Length > 0 && DateTime.UtcNow < until)
                {
                    var (st, msgText) = Call(dataDir, "GET", "messages/" + Uri.EscapeDataString(id), null);
                    if (st == 200 && JsonNode.Parse(msgText) is JsonObject msg && Json.Str(msg["status"]) == "answered")
                    {
                        Console.WriteLine(Pretty(msgText));
                        return 0;
                    }
                    System.Threading.Thread.Sleep(500);
                }
                Console.Error.WriteLine("no reply within " + waitSpec);
                return 1;
            }
            if (text.Length > 0) Console.WriteLine(Pretty(text));
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static (Dictionary<string, string> flags, List<string> pos) ParseFlags(string[] args)
    {
        var flags = new Dictionary<string, string>(StringComparer.Ordinal);
        var pos = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a.StartsWith("--", StringComparison.Ordinal))
            {
                var eq = a.IndexOf('=');
                if (eq > 0)
                {
                    flags[a[2..eq]] = a[(eq + 1)..];
                }
                else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    flags[a[2..]] = args[++i];
                }
                else
                {
                    flags[a[2..]] = "true";
                }
            }
            else pos.Add(a);
        }
        return (flags, pos);
    }

    private static (string method, string path, JsonObject? body) Build(string cmd, Dictionary<string, string> f, List<string> pos)
    {
        var caller = Environment.GetEnvironmentVariable("AGENT_WORKBENCH_SESSION") ?? "";
        string F(string k) => f.TryGetValue(k, out var v) ? v : "";
        switch (cmd)
        {
            case "routine":
                {
                    var sub = pos.Count > 0 ? pos[0] : "";
                    if (sub == "list") return ("GET", "routines", null);
                    if (sub == "rm") return ("DELETE", "routines/" + Uri.EscapeDataString(pos.Count > 1 ? pos[1] : ""), null);
                    if (sub == "add")
                    {
                        var b = new JsonObject
                        {
                            ["caller"] = caller,
                            ["name"] = F("name"),
                            ["message"] = F("message"),
                            ["to"] = F("to"),
                        };
                        if (F("daily").Length > 0)
                        {
                            b["daily"] = F("daily");
                            if (F("days").Length > 0) b["days"] = new JsonArray([.. F("days").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => (JsonNode)JsonValue.Create(x.Trim()))]);
                        }
                        if (F("every").Length > 0) b["every"] = F("every");
                        if (F("at").Length > 0) b["at"] = F("at");
                        if (F("cron").Length > 0) b["cron"] = F("cron");
                        return ("POST", "routines", b);
                    }
                    throw new InvalidOperationException("usage: routine list | add | rm");
                }
            case "session":
                {
                    if (pos.Count == 0 || pos[0] != "new") throw new InvalidOperationException("usage: session new [--folder DIR] [--agent A] [--title T] TEXT");
                    var text = string.Join(" ", pos.Skip(1));
                    var b = new JsonObject
                    {
                        ["caller"] = caller,
                        ["dir"] = F("folder"),
                        ["agent"] = F("agent"),
                        ["title"] = F("title"),
                        ["text"] = text,
                    };
                    return ("POST", "sessions", b);
                }
            case "targets":
                return ("GET", "targets", null);
            case "sessions":
                return ("GET", "targets" + (F("all") == "true" || F("all") == "1" ? "?all=1" : ""), null);
            case "ask":
                {
                    // ask TARGET TEXT [--new] [--wait 10m]
                    if (pos.Count < 2) throw new InvalidOperationException("usage: ask TARGET TEXT [--new] [--wait 10m]");
                    var b = new JsonObject
                    {
                        ["caller"] = caller,
                        ["to"] = pos[0],
                        ["text"] = string.Join(" ", pos.Skip(1)),
                        ["new"] = F("new") == "true" || F("new") == "1",
                    };
                    var wait = F("wait");
                    if (wait.Length == 0) return ("POST", "messages", b);
                    // --wait: ask, then wait here for the first reply (a caller
                    // with no session, such as a terminal).
                    return ("POST", "messages", b);
                }
            case "reply":
                {
                    if (pos.Count < 2) throw new InvalidOperationException("usage: reply MESSAGE-ID \"answer\"");
                    return ("POST", "messages/" + Uri.EscapeDataString(pos[0]) + "/reply", new JsonObject
                    {
                        ["caller"] = caller,
                        ["text"] = string.Join(" ", pos.Skip(1)),
                    });
                }
            case "memory":
                return ("POST", "assistants/memory", new JsonObject { ["caller"] = caller });
            case "assistant":
                {
                    var sub = pos.Count > 0 ? pos[0] : "";
                    switch (sub)
                    {
                        case "new":
                            {
                                var b = new JsonObject
                                {
                                    ["name"] = pos.Count > 1 ? pos[1] : F("name"),
                                    ["dir"] = F("dir"),
                                    ["agent"] = F("agent"),
                                    ["sessions"] = F("sessions"),
                                };
                                return ("POST", "assistants", b);
                            }
                        case "memory":
                            return ("POST", "assistants/memory", new JsonObject { ["caller"] = caller });
                        case "send":
                            {
                                if (pos.Count < 3) throw new InvalidOperationException("usage: assistant send ASSISTANT TEXT");
                                return ("POST", "assistants/" + Uri.EscapeDataString(pos[1]) + "/send", new JsonObject
                                {
                                    ["caller"] = caller,
                                    ["text"] = string.Join(" ", pos.Skip(2)),
                                });
                            }
                        case "clone":
                            return ("POST", "assistants/clone", new JsonObject { ["url"] = pos.Count > 1 ? pos[1] : F("url"), ["caller"] = caller });
                        case "install":
                            return ("POST", "assistants/install", new JsonObject
                            {
                                ["catalog"] = F("catalog"),
                                ["path"] = F("path"),
                                ["dir"] = F("dir"),
                                ["agent"] = F("agent"),
                            });
                        case "update":
                            return ("POST", "assistants/" + Uri.EscapeDataString(pos.Count > 1 ? pos[1] : "") + "/update", new JsonObject { ["apply"] = F("apply") == "true" || F("apply") == "1" });
                        case "reload":
                            return ("POST", "assistants/reload", new JsonObject());
                        case "catalog":
                            return ("GET", "assistants/catalog" + (F("url").Length > 0 ? "?url=" + Uri.EscapeDataString(F("url")) : ""), null);
                    }
                    throw new InvalidOperationException("usage: assistant new|memory|clone|install|update|reload|catalog");
                }
            default:
                throw new InvalidOperationException("unknown command " + cmd + "\n" + UsageText);
        }
    }

    // Call sends one request to the running workbench's /api/local/.
    private static (int status, string text) Call(string dataDir, string method, string path, JsonObject? body)
    {
        var infoPath = Path.Combine(dataDir, "server.json");
        if (!File.Exists(infoPath)) throw new InvalidOperationException($"the workbench is not running (data directory {dataDir})");
        var info = JsonNode.Parse(File.ReadAllText(infoPath)) as JsonObject ?? throw new InvalidOperationException("server.json is not readable");
        var listen = Json.Str(info["listen"]);
        var host = listen;
        var port = "17890";
        var colon = listen.LastIndexOf(':');
        if (colon > 0) { host = listen[..colon]; port = listen[(colon + 1)..]; }
        if (host.Length == 0 || host == "0.0.0.0" || host == "::" || host == "[::]") host = "127.0.0.1";
        // http.sys admits only localhost without a URL ACL; 127.0.0.1 would
        // be refused as an invalid hostname (the listener registers
        // localhost and agent.localhost).
        if (host is "127.0.0.1" or "::1" or "[::1]") host = "localhost";
        var tokenPath = Path.Combine(dataDir, "agent-token");
        if (!File.Exists(tokenPath)) throw new InvalidOperationException("the workbench has no agent token yet");
        var token = File.ReadAllText(tokenPath).Trim();
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        var url = $"http://{host}:{port}/api/local/{path}";
        using var req = new HttpRequestMessage(new HttpMethod(method), url);
        req.Headers.Add("X-Workbench-Agent", token);
        if (body != null)
        {
            req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }
        try
        {
            using var res = client.Send(req);
            var text = res.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            return ((int)res.StatusCode, text);
        }
        catch (HttpRequestException) when (Environment.GetEnvironmentVariable(AgentMailbox.EnvMailbox) is { Length: > 0 } box)
        {
            // A sandbox without network (Codex's) still has the mailbox: the
            // request is left there as a file (local_mailbox.go).
            return AgentMailbox.Call(box, method, path, token, body?.ToJsonString(), TimeSpan.FromSeconds(120));
        }
    }

    private static string Pretty(string json)
    {
        try
        {
            return JsonNode.Parse(json)?.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) ?? json;
        }
        catch (Exception)
        {
            return json;
        }
    }

    // ParseWait reads a wait like "10m" or "30s" (at most 30m).
    private static TimeSpan ParseWait(string spec)
    {
        spec = spec.Trim().ToLowerInvariant();
        var n = 0;
        var unit = spec.Length > 0 ? spec[^1] : 'm';
        if (!int.TryParse(spec[..^1], out n)) n = 0;
        var span = unit switch { 's' => TimeSpan.FromSeconds(n), 'h' => TimeSpan.FromHours(n), _ => TimeSpan.FromMinutes(n) };
        if (span <= TimeSpan.Zero) span = TimeSpan.FromMinutes(10);
        if (span > TimeSpan.FromMinutes(30)) span = TimeSpan.FromMinutes(30);
        return span;
    }
}
