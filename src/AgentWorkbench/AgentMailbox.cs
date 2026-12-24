using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace AgentWorkbench;

// The agents' mailbox (local_mailbox.go): a sandbox that blocks the network
// (Codex's workspace-write refuses even loopback) still lets an agent write to
// the temporary directory. The command then leaves its request there as a
// file, and the workbench answers with one; the same token is checked as over
// HTTP. The folder is the user's alone.
internal static class AgentMailbox
{
    public const string EnvMailbox = "AGENT_WORKBENCH_MAILBOX";

    // MailboxDir is the mailbox of the workbench with this data directory: a
    // folder in the temporary directory named after the data directory.
    public static string MailboxDir(string dataDir)
    {
        var sum = SHA256.HashData(Encoding.UTF8.GetBytes(dataDir));
        var hex = Convert.ToHexString(sum).ToLowerInvariant()[..12];
        return Path.Combine(Path.GetTempPath(), "agent-workbench-" + Environment.UserName + "-" + hex);
    }

    // Prepare makes the folder; one that is a link is refused.
    public static void Prepare(string dir)
    {
        Directory.CreateDirectory(dir);
        var info = new DirectoryInfo(dir);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException(dir + " is not a folder of this user's");
        }
    }

    // Serve answers the mailbox's requests until stop ends.
    public static async Task Serve(string dataDir, string baseUrl, CancellationToken stop)
    {
        var dir = MailboxDir(dataDir);
        try { Prepare(dir); }
        catch (Exception) { return; }
        while (!stop.IsCancellationRequested)
        {
            try { await Task.Delay(200, stop).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            try
            {
                foreach (var path in Directory.EnumerateFiles(dir))
                {
                    var name = Path.GetFileName(path);
                    var info = new FileInfo(path);
                    if (!name.EndsWith(".req", StringComparison.Ordinal))
                    {
                        // Answers nobody took go after a while.
                        if (DateTime.UtcNow - info.LastWriteTimeUtc > TimeSpan.FromMinutes(10))
                        {
                            try { File.Delete(path); } catch (Exception) { }
                        }
                        continue;
                    }
                    // Too old: its command has given up (and may have tried
                    // again); done now, it would surprise.
                    if (info.Length > (1 << 20) || DateTime.UtcNow - info.LastWriteTimeUtc > TimeSpan.FromMinutes(2))
                    {
                        try { File.Delete(path); } catch (Exception) { }
                        continue;
                    }
                    byte[] data;
                    try { data = File.ReadAllBytes(path); } catch (Exception) { continue; }
                    try { File.Delete(path); } catch (Exception) { }
                    var id = name[..^".req".Length];
                    _ = Task.Run(() => Answer(dir, id, data, baseUrl), CancellationToken.None);
                }
            }
            catch (Exception)
            {
                // A folder being rewritten: the next tick reads it.
            }
        }
    }

    // Answer answers one request: the same local API, over loopback with the
    // token the request carries.
    private static void Answer(string dir, string id, byte[] data, string baseUrl)
    {
        var status = 400;
        var body = "a request the workbench cannot read";
        try
        {
            var req = Json.Parse(Encoding.UTF8.GetString(data));
            if (req == null || Json.Str(req["path"]).Contains("..", StringComparison.Ordinal))
            {
                // The answer below is the refusal.
            }
            else
            {
                var method = Json.Str(req["method"]);
                if (method is "GET" or "POST" or "PUT" or "DELETE")
                {
                    var path = Json.Str(req["path"]).TrimStart('/');
                    var token = Json.Str(req["token"]);
                    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
                    using var message = new HttpRequestMessage(new HttpMethod(method), baseUrl.TrimEnd('/') + "/api/local/" + path);
                    message.Headers.Add(LocalAgent.Header, token);
                    if (req["body"] != null)
                    {
                        message.Content = new StringContent(Json.Dump(req["body"]), Encoding.UTF8, "application/json");
                    }
                    using var res = client.Send(message);
                    status = (int)res.StatusCode;
                    body = res.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                }
            }
        }
        catch (Exception ex)
        {
            status = 500;
            body = "the request failed: " + ex.Message;
        }
        try
        {
            var answer = new JsonObject { ["status"] = status, ["body"] = body };
            var tmp = Path.Combine(dir, id + ".res.tmp");
            File.WriteAllText(tmp, answer.ToJsonString());
            File.Move(tmp, Path.Combine(dir, id + ".res"), true);
        }
        catch (Exception)
        {
            // The folder is gone: nothing to answer to.
        }
    }

    // Call leaves a request in the mailbox and waits for its answer (the
    // command's fallback when the loopback cannot be reached).
    public static (int status, string body) Call(string box, string method, string path, string token, string? bodyJson, TimeSpan timeout)
    {
        var id = Guid.NewGuid().ToString("N")[..16];
        var req = new JsonObject { ["method"] = method, ["path"] = path, ["token"] = token };
        if (bodyJson != null)
        {
            try { req["body"] = JsonNode.Parse(bodyJson); }
            catch (Exception) { req["body"] = JsonValue.Create(bodyJson); }
        }
        var tmp = Path.Combine(box, id + ".req.tmp");
        File.WriteAllText(tmp, req.ToJsonString());
        File.Move(tmp, Path.Combine(box, id + ".req"), true);
        var until = DateTime.UtcNow.Add(timeout);
        var res = Path.Combine(box, id + ".res");
        while (DateTime.UtcNow < until)
        {
            if (File.Exists(res))
            {
                try
                {
                    var text = File.ReadAllText(res);
                    try { File.Delete(res); } catch (Exception) { }
                    if (Json.Parse(text) is { } answer)
                    {
                        return ((int)Json.Num(answer["status"]), Json.Str(answer["body"]));
                    }
                }
                catch (Exception)
                {
                    // Being written: read again.
                }
            }
            Thread.Sleep(100);
        }
        return (0, "the mailbox did not answer in time");
    }
}