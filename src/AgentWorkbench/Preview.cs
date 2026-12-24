using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace AgentWorkbench;

// A preview the page can open (preview.go): a file shown as a page from its
// own folder, or a service (a dev server already running, or one the
// workbench starts) reached through the workbench.
internal sealed class Preview
{
    public string ID { get; set; } = "";
    public string Session { get; set; } = "";
    public string URL { get; set; } = "";
    public string Entry { get; set; } = "/";
    public string Path { get; set; } = "";
    public bool Owned { get; set; }
    public string FileURL { get; set; } = "";
    public bool Text { get; set; }
    public string Target { get; set; } = "";
    public string Command { get; set; } = "";
    public int Port { get; set; }
    // Internal: where a file preview serves from, the cookie value that signs
    // it in, the service it proxies and how a managed service is stopped.
    public string Root { get; set; } = "";
    public string Secret { get; set; } = "";
    public Uri? Proxy { get; set; }
    public Action? Stop { get; set; }

    public JsonObject ToJson()
    {
        var o = new JsonObject
        {
            ["id"] = ID,
            ["session"] = Session,
            ["url"] = URL,
            ["entry"] = Entry,
            ["owned"] = Owned,
        };
        if (Path.Length > 0) o["path"] = Path;
        if (FileURL.Length > 0) o["fileUrl"] = FileURL;
        if (Text) o["text"] = true;
        if (Target.Length > 0) o["target"] = Target;
        if (Command.Length > 0) o["command"] = Command;
        if (Port > 0) o["port"] = Port;
        return o;
    }
}

internal static class Previews
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Preview> Running = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (string preview, DateTime expires, bool reusable)> Grants = new(StringComparer.Ordinal);

    private static string Token(int n)
    {
        var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(n);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    // Create makes a preview: a file (served from its folder), a service
    // already running (target), or one the workbench starts (command + port).
    public static (Preview? preview, string grant, string? error) Create(Manager m, string sessionId, string kind, string path, string target, string command, int port, string url, string dataDir)
    {
        var s = m.Get(sessionId);
        if (s == null) return (null, "", "session not found");
        if (s.Status == "stopping") return (null, "", "session is stopping");
        var p = new Preview { ID = Token(12), Session = sessionId, URL = url + "/__preview/" + Token(12) };
        // The URL carries the id: fix it now that the id is known.
        p.ID = p.URL[(p.URL.LastIndexOf('/') + 1)..];
        p.URL = url + "/__preview/" + p.ID;
        p.Secret = Token(16);
        if (kind == "file")
        {
            var root = s.Cwd;
            var full = Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(root, path));
            if (!File.Exists(full)) return (null, "", "not found: " + path);
            var info = new FileInfo(full);
            if (info.Length < 0) return (null, "", "select a regular file");
            var rel = Path.GetRelativePath(Path.GetFullPath(root), full);
            var inside = !rel.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(rel);
            p.Root = inside ? Path.GetFullPath(root) : Path.GetDirectoryName(full)!;
            p.Entry = "/" + (inside ? rel : Path.GetFileName(full)).Replace('\\', '/');
            p.Path = path;
            p.Text = IsText(full);
            var grant = Grant(p.ID);
            // The file URL carries a grant of its own (files.go's
            // fileGrantFor): the page loads it in a frame and reloads it
            // (appending ?r=), so it is reusable until it expires and lives in
            // the path, not a query the page would break.
            var fileGrant = Grant(p.ID, reusable: true);
            p.FileURL = url + "/__files/" + fileGrant + p.Entry;
            lock (Gate) Running[p.ID] = p;
            return (p, grant, null);
        }
        if (kind == "service")
        {
            var logs = "";
            if (command.Trim().Length > 0)
            {
                if (port < 1024 || port > 65535) return (null, "", "managed service requires a port between 1024 and 65535");
                if (PortInUse(port)) return (null, "", "preview port is already in use; attach the existing service instead");
                var (stop, logPath, err) = StartService(p.ID, s.Cwd, command, dataDir);
                if (err != null) return (null, "", err);
                p.Stop = stop;
                p.Owned = true;
                p.Command = command;
                p.Port = port;
                target = "http://127.0.0.1:" + port;
                logs = logPath;
            }
            if (!Uri.TryCreate(target, UriKind.Absolute, out var u) || u.Scheme != "http" || u.UserInfo.Length > 0)
            {
                p.Stop?.Invoke();
                return (null, "", "target must be an http loopback URL");
            }
            if (!IPAddress.TryParse(u.Host, out var ip) || !IPAddress.IsLoopback(ip) || u.Port <= 0)
            {
                p.Stop?.Invoke();
                return (null, "", "use a numeric loopback address and port");
            }
            if (u.Port == new Uri(url).Port)
            {
                p.Stop?.Invoke();
                return (null, "", "cannot proxy the workbench itself");
            }
            if (p.Owned)
            {
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (true)
                {
                    try
                    {
                        using var c = new TcpClient();
                        c.Connect(IPAddress.Loopback, u.Port);
                        break;
                    }
                    catch (Exception)
                    {
                        if (DateTime.UtcNow > deadline)
                        {
                            p.Stop?.Invoke();
                            return (null, "", "preview did not start listening within 10 seconds; see " + logs);
                        }
                        System.Threading.Thread.Sleep(50);
                    }
                }
            }
            if (u.PathAndQuery.Length > 0 && !u.PathAndQuery.StartsWith("//", StringComparison.Ordinal)) p.Entry = u.PathAndQuery;
            p.Proxy = new Uri(u.Scheme + "://" + u.Authority);
            if (!p.Owned) p.Target = u.ToString();
            if (!p.Owned)
            {
                lock (Gate)
                {
                    foreach (var old in Running.Values)
                    {
                        if (!old.Owned && old.Proxy != null && old.Proxy.Authority == p.Proxy.Authority && old.Entry == p.Entry && old.Session == sessionId)
                        {
                            return (old, Grant(old.ID), null);
                        }
                    }
                }
            }
            lock (Gate) Running[p.ID] = p;
            return (p, Grant(p.ID), null);
        }
        return (null, "", "kind must be file or service");
    }

    private static bool IsText(string full)
    {
        var ext = System.IO.Path.GetExtension(full).ToLowerInvariant();
        return ext is ".md" or ".txt" or ".json" or ".ts" or ".tsx" or ".js" or ".jsx" or ".css" or ".py" or ".cs" or ".go" or ".yml" or ".yaml" or ".toml" or ".xml" or ".csv" or ".log" or ".sh" or ".ps1" or ".html" or ".htm" or ".svg";
    }

    private static bool PortInUse(int port)
    {
        try
        {
            using var c = new TcpClient();
            c.Connect(IPAddress.Loopback, port);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // StartService runs a preview's command line in the session's folder, its
    // output to <data dir>/previews/<id>.log (preview.go's
    // startPreviewService).
    private static (Action stop, string logs, string? error) StartService(string id, string cwd, string command, string dataDir)
    {
        try
        {
            var dir = Path.Combine(dataDir, "previews");
            Directory.CreateDirectory(dir);
            var logs = Path.Combine(dir, id + ".log");
            var psi = new ProcessStartInfo
            {
                FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                Arguments = "/d /s /c \"" + command + "\"",
                WorkingDirectory = cwd,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            var proc = Process.Start(psi);
            if (proc == null) return (() => { }, logs, "start preview: the command did not start");
            var writer = new StreamWriter(logs, false, new UTF8Encoding(false)) { AutoFlush = true };
            proc.OutputDataReceived += (_, e) => { if (e.Data != null) lock (writer) writer.WriteLine(e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (writer) writer.WriteLine(e.Data); };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            return (() =>
            {
                try { if (!proc.HasExited) proc.Kill(true); } catch (Exception) { }
                try { writer.Dispose(); } catch (Exception) { }
            }, logs, null);
        }
        catch (Exception ex)
        {
            return (() => { }, "", "start preview: " + ex.Message);
        }
    }

    private static string Grant(string previewId, bool reusable = false)
    {
        var g = Token(16);
        lock (Gate) Grants[g] = (previewId, DateTime.UtcNow.AddMinutes(10), reusable);
        return g;
    }

    // ServeFiles answers /__files/{grant}/{path}: a file preview's page on
    // the workbench's own address, signed in by the grant in the path
    // (files.go's serveFiles).
    public static async Task ServeFiles(HttpListenerContext ctx, string rest, string workbenchUrl)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        var slash = rest.IndexOf('/');
        var grant = slash < 0 ? rest : rest[..slash];
        var tail = slash < 0 ? "" : rest[(slash + 1)..];
        string id;
        lock (Gate)
        {
            if (!Grants.TryGetValue(grant, out var g) || DateTime.UtcNow > g.expires)
            {
                id = "";
            }
            else id = g.preview;
        }
        var p = id.Length > 0 ? Find(id) : null;
        if (p == null)
        {
            await Text(res, 401, "expired file grant").ConfigureAwait(false);
            return;
        }
        res.Headers["Content-Security-Policy"] = "sandbox allow-scripts allow-forms allow-popups allow-modals allow-downloads; frame-ancestors " + workbenchUrl;
        await ServeFile(ctx, p, tail).ConfigureAwait(false);
    }

    public static Preview? Find(string id)
    {
        lock (Gate) return Running.TryGetValue(id, out var p) ? p : null;
    }

    public static List<Preview> All()
    {
        lock (Gate) return [.. Running.Values];
    }

    public static string? Remove(string id)
    {
        Preview? p;
        lock (Gate)
        {
            if (!Running.TryGetValue(id, out p)) return "preview not found";
            Running.Remove(id);
        }
        p.Stop?.Invoke();
        return null;
    }

    // Authorize makes a new grant for a preview the page opens again.
    public static (Preview? preview, string grant, string? error) Authorize(string id)
    {
        var p = Find(id);
        if (p == null) return (null, "", "preview not found");
        return (p, Grant(id), null);
    }

    // Serve answers /__preview/{id}/...: the grant signs the page in with a
    // cookie, then the file is served from its folder or the service proxied.
    public static async Task Serve(HttpListenerContext ctx, string rest, string workbenchUrl)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        var slash = rest.IndexOf('/');
        var id = slash < 0 ? rest : rest[..slash];
        var tail = slash < 0 ? "" : rest[(slash + 1)..];
        var p = Find(id);
        if (p == null)
        {
            await Text(res, 404, "not found").ConfigureAwait(false);
            return;
        }
        if (tail == "__authorize" && req.HttpMethod == "POST")
        {
            var origin = req.Headers["Origin"] ?? "";
            if (origin.Length > 0 && !string.Equals(origin, workbenchUrl, StringComparison.OrdinalIgnoreCase))
            {
                await Text(res, 403, "invalid origin").ConfigureAwait(false);
                return;
            }
            var body = await new StreamReader(req.InputStream, Encoding.UTF8).ReadToEndAsync().ConfigureAwait(false);
            var grant = "";
            foreach (var part in body.Split('&'))
            {
                var eq = part.IndexOf('=');
                if (eq > 0 && part[..eq] == "grant") grant = Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' '));
            }
            bool ok;
            lock (Gate)
            {
                ok = Grants.TryGetValue(grant, out var g) && g.preview == id && DateTime.UtcNow <= g.expires && !g.reusable;
                if (ok) Grants.Remove(grant);
            }
            if (!ok)
            {
                await Text(res, 401, "expired preview grant").ConfigureAwait(false);
                return;
            }
            res.Headers["Set-Cookie"] = "preview_access=" + p.Secret + "; Path=/__preview/" + id + "; HttpOnly; SameSite=Strict";
            res.StatusCode = 303;
            res.Headers["Location"] = p.URL + p.Entry;
            res.Close();
            return;
        }
        var cookie = req.Cookies["preview_access"]?.Value ?? "";
        var query = System.Web.HttpUtility.ParseQueryString(req.Url?.Query ?? "");
        var queryGrant = query["grant"] ?? "";
        var signed = cookie == p.Secret;
        if (!signed && queryGrant.Length > 0)
        {
            lock (Gate)
            {
                if (Grants.TryGetValue(queryGrant, out var g) && g.preview == id && DateTime.UtcNow <= g.expires)
                {
                    signed = true;
                }
            }
        }
        if (!signed)
        {
            await Text(res, 401, "preview requires authorization").ConfigureAwait(false);
            return;
        }
        res.Headers["Content-Security-Policy"] = "frame-ancestors " + workbenchUrl;
        if (p.Proxy != null)
        {
            await Proxy(ctx, p, tail).ConfigureAwait(false);
            return;
        }
        await ServeFile(ctx, p, tail).ConfigureAwait(false);
    }

    private static string ContentType(string path)
    {
        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".html" or ".htm" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" or ".mjs" => "text/javascript; charset=utf-8",
            ".json" => "application/json; charset=utf-8",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".pdf" => "application/pdf",
            ".txt" or ".md" => "text/plain; charset=utf-8",
            ".ico" => "image/x-icon",
            ".woff" => "font/woff",
            ".woff2" => "font/woff2",
            _ => "application/octet-stream",
        };
    }

    // ServeFile serves a file under the preview's root (preview.go's
    // serveFile): only regular files, only what mayServe allows, HTML in a
    // frame gets the panel's navigation script.
    private static async Task ServeFile(HttpListenerContext ctx, Preview p, string tail)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        var path = Uri.UnescapeDataString(tail);
        if (path.Length == 0) path = p.Entry.TrimStart('/');
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(p.Root, path.Replace('/', System.IO.Path.DirectorySeparatorChar)));
        var rootFull = System.IO.Path.GetFullPath(p.Root);
        var rel = System.IO.Path.GetRelativePath(rootFull, full);
        if (rel.StartsWith("..", StringComparison.Ordinal) || System.IO.Path.IsPathRooted(rel) || !File.Exists(full))
        {
            await Text(res, 404, "not found").ConfigureAwait(false);
            return;
        }
        var entryRel = p.Entry.TrimStart('/');
        if (!MayServe(entryRel, rel, p.Root))
        {
            await Text(res, 404, "not found").ConfigureAwait(false);
            return;
        }
        var bytes = await File.ReadAllBytesAsync(full).ConfigureAwait(false);
        var isHtml = full.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || full.EndsWith(".htm", StringComparison.OrdinalIgnoreCase);
        var type = ContentType(full);
        res.ContentType = type;
        res.Headers["Cache-Control"] = "no-cache";
        if (isHtml && p.Owned == false && req.Headers["Sec-Fetch-Dest"] == "iframe")
        {
            var text = Encoding.UTF8.GetString(bytes);
            bytes = Encoding.UTF8.GetBytes(PreviewNav.Add(text));
        }
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        res.Close();
    }

    // MayServe: a preview whose root holds the home folder or the workbench's
    // data folder serves only its own file and what is under that file's
    // folder (preview.go's mayServe).
    private static bool MayServe(string entry, string rel, string root)
    {
        rel = rel.Replace('\\', '/');
        if (rel == entry) return true;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var data = Paths.DataDir;
        if (!HoldsPrivate(root, home, data)) return true;
        var dir = entry.Contains('/') ? entry[..entry.LastIndexOf('/')] : "";
        if (HoldsPrivate(Path.Combine(root, dir.Replace('/', Path.DirectorySeparatorChar)), home, data)) return false;
        return dir.Length == 0 || rel.StartsWith(dir + "/", StringComparison.Ordinal);
    }

    private static bool HoldsPrivate(string dir, string home, string data)
    {
        try
        {
            var full = Path.GetFullPath(dir);
            foreach (var priv in new[] { home, data })
            {
                if (string.IsNullOrEmpty(priv)) continue;
                var pf = Path.GetFullPath(priv);
                if (full.StartsWith(pf, StringComparison.OrdinalIgnoreCase) || pf.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        catch (Exception) { }
        return false;
    }

    // Proxy forwards a service preview's request to its target, dropping the
    // page's cookies and origin (preview.go's ServeHTTP).
    private static async Task Proxy(HttpListenerContext ctx, Preview p, string tail)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        try
        {
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(120) };
            var target = p.Proxy!.ToString().TrimEnd('/') + "/" + tail + (req.Url?.Query ?? "");
            using var message = new HttpRequestMessage(new HttpMethod(req.HttpMethod), target);
            if (req.HttpMethod is "POST" or "PUT" or "PATCH")
            {
                using var ms = new MemoryStream();
                await req.InputStream.CopyToAsync(ms).ConfigureAwait(false);
                message.Content = new ByteArrayContent(ms.ToArray());
                if (req.ContentType != null) message.Content.Headers.TryAddWithoutValidation("Content-Type", req.ContentType);
            }
            foreach (var h in new[] { "Accept", "Accept-Language", "User-Agent" })
            {
                if (req.Headers[h] is { } v) message.Headers.TryAddWithoutValidation(h, v);
            }
            using var answer = await client.SendAsync(message).ConfigureAwait(false);
            res.StatusCode = (int)answer.StatusCode;
            foreach (var h in answer.Headers)
            {
                if (h.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) || h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) || h.Key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)) continue;
                res.Headers[h.Key] = string.Join(", ", h.Value);
            }
            foreach (var h in answer.Content.Headers)
            {
                if (h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
                res.Headers[h.Key] = string.Join(", ", h.Value);
            }
            var body = await answer.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            res.ContentLength64 = body.Length;
            await res.OutputStream.WriteAsync(body).ConfigureAwait(false);
            res.Close();
        }
        catch (Exception)
        {
            await Text(res, 502, "Preview is starting or unavailable").ConfigureAwait(false);
        }
    }

    private static async Task Text(HttpListenerResponse res, int status, string message)
    {
        var bytes = Encoding.UTF8.GetBytes(message);
        res.StatusCode = status;
        res.ContentType = "text/plain; charset=utf-8";
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        res.Close();
    }
}

// PreviewNav adds the panel's navigation script to an HTML page shown in a
// frame (preview_nav.go): links in the frame tell the page's parent where
// they go, so the tab follows.
internal static class PreviewNav
{
    public static string Add(string html)
    {
        var script = "<script>(function(){document.addEventListener('click',function(e){var a=e.target&&e.target.closest?e.target.closest('a[href]'):null;if(!a)return;var h=a.getAttribute('href')||'';if(h.charAt(0)==='#')return;try{parent.postMessage({type:'workbench-preview-nav',href:a.href},'*')}catch(_){}});})();</script>";
        var idx = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        return idx >= 0 ? html[..idx] + script + html[idx..] : html + script;
    }
}