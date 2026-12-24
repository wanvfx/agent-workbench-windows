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
using System.Text.RegularExpressions;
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

    // A file preview's page on the workbench's own address is signed in by a
    // grant in the path (files.go's fileGrantLife).
    private static readonly TimeSpan FileGrantLife = TimeSpan.FromHours(12);

    private static string Token(int n)
    {
        var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(n);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    // Create makes a preview: a file (a row in the store, so the same file
    // opens the same preview), a service already running (target), or one the
    // workbench starts (command + port).
    public static (Preview? preview, string grant, string? error) Create(Manager m, string sessionId, string kind, string path, string target, string command, int port, string url, string dataDir)
    {
        var s = m.Get(sessionId);
        if (s == null) return (null, "", "session not found");
        if (s.Status == "stopping") return (null, "", "session is stopping");
        if (kind == "file")
        {
            var root = s.Cwd;
            var full = Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(root, path));
            if (!File.Exists(full)) return (null, "", "not found: " + path);
            var info = new FileInfo(full);
            if (!info.Exists || (info.Attributes & FileAttributes.Directory) != 0) return (null, "", "select a regular file");
            var rel = Path.GetRelativePath(Path.GetFullPath(root), full);
            var inside = !rel.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(rel);
            // A file outside the launch directory is served from its own
            // folder, so what its page links beside it loads too; not from
            // the root of the disk.
            var serveRoot = inside ? Path.GetFullPath(root) : Path.GetDirectoryName(full)!;
            var entry = "/" + (inside ? rel : Path.GetFileName(full)).Replace('\\', '/');
            var (fid, secret) = m.Store.FilePreview(sessionId, serveRoot, entry);
            var p = new Preview
            {
                ID = fid,
                Session = sessionId,
                URL = UrlFor(fid),
                Entry = entry,
                Path = path,
                Root = serveRoot,
                Secret = secret,
                Text = EditableText(serveRoot, entry),
            };
            return (p, Grant(p.ID), null);
        }
        if (kind == "service")
        {
            var p = new Preview { ID = Token(12), Session = sessionId, Secret = Token(16) };
            p.URL = UrlFor(p.ID);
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
            if (!IPAddress.TryParse(u.Host, out var ip) || !IPAddress.IsLoopback(ip) || !Regex.IsMatch(u.Authority, @":\d+$"))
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

    // EditableText: whether a file preview's file is text the page may edit:
    // small enough, and text as far as its head shows (not a PDF).
    public static bool EditableText(string root, string entry)
    {
        try
        {
            var full = Path.Combine(root, entry.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
            var info = new FileInfo(full);
            if (!info.Exists || info.Length > PreviewNav.Max) return false;
            var head = new byte[8192];
            int n;
            using (var fs = File.OpenRead(full)) n = fs.Read(head, 0, head.Length);
            var b = head[..n];
            if (b.Length >= 5 && Encoding.ASCII.GetString(b, 0, 5) == "%PDF-") return false;
            return LooksText(b, n == info.Length);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // LooksText: no NUL byte, and valid UTF-8. The head of a longer file
    // (whole false) may end inside a character.
    public static bool LooksText(byte[] b, bool whole)
    {
        if (Array.IndexOf(b, (byte)0) >= 0) return false;
        if (IsUtf8(b)) return true;
        if (whole) return false;
        for (var cut = 1; cut <= 3 && cut < b.Length; cut++)
        {
            var tail = b[^cut];
            if ((tail & 0xC0) != 0x80 && !IsUtf8(b[..(b.Length - cut)])) continue;
            if ((tail & 0xC0) != 0x80) return true;
        }
        return false;
    }

    private static bool IsUtf8(byte[] b)
    {
        try
        {
            new UTF8Encoding(false, true).GetString(b);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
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

    private static string Grant(string previewId, bool reusable = false, TimeSpan? life = null)
    {
        var g = Token(16);
        lock (Gate) Grants[g] = (previewId, DateTime.UtcNow.Add(life ?? TimeSpan.FromMinutes(10)), reusable);
        return g;
    }

    public static Preview? Find(string id)
    {
        lock (Gate)
        {
            if (Running.TryGetValue(id, out var p)) return p;
        }
        var row = StoreRow(id);
        return row == null ? null : FilePreviewOf(row.Value, id);
    }

    private static Store StoreRow2 = null!;

    private static (string session, string root, string entry, string secret)? StoreRow(string id) => StoreRow2?.FilePreviewByID(id);

    // SetStore gives the preview registry the store file previews live in.
    public static void SetStore(Store store) => StoreRow2 = store;

    private static Preview FilePreviewOf((string session, string root, string entry, string secret) row, string id) =>
        new() { ID = id, Session = row.session, Root = row.root, Entry = row.entry, Secret = row.secret, URL = UrlFor(id) };

    // CurrentUrl is the workbench's own address, for a preview found by id.
    public static string CurrentUrl { get; set; } = "";

    // SubdomainOrigins: the listener took the wildcard prefix (a URL ACL for
    // the port is registered), so a preview gets an origin of its own:
    // p-<id>.<page host>:<port>, as in Go. Otherwise it is served under
    // /__preview/<id>/ on the workbench's origin.
    public static bool SubdomainOrigins { get; set; }

    // UrlFor is a preview's address: its own origin when the listener takes
    // every host name, else the workbench's origin under /__preview/<id>/.
    public static string UrlFor(string id)
    {
        if (SubdomainOrigins && Uri.TryCreate(CurrentUrl, UriKind.Absolute, out var u))
        {
            return $"{u.Scheme}://p-{id}.{u.Host}:{u.Port}";
        }
        return CurrentUrl + "/__preview/" + id;
    }

    // TryPreviewHost: whether a Host header names a preview's own origin:
    // p-<id>.<page host>:<port>. pageHost is the host the page is served from
    // (what frame-ancestors allows).
    public static bool TryPreviewHost(string hostHeader, out string id, out string pageHost)
    {
        id = "";
        pageHost = "";
        var host = hostHeader.Trim();
        if (!host.StartsWith("p-", StringComparison.OrdinalIgnoreCase)) return false;
        var dot = host.IndexOf('.');
        if (dot < 3) return false;
        id = host[2..dot].ToLowerInvariant();
        if (!id.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
        pageHost = host[(dot + 1)..];
        return pageHost.Length > 0;
    }

    public static List<Preview> All()
    {
        lock (Gate) return [.. Running.Values];
    }

    public static string? Remove(string id, Store store)
    {
        Preview? p;
        lock (Gate)
        {
            if (Running.TryGetValue(id, out p)) Running.Remove(id);
        }
        if (p != null)
        {
            p.Stop?.Invoke();
            return null;
        }
        if (store.ForgetFilePreview(id)) return null;
        return "preview not found";
    }

    // Authorize makes a new grant for a preview the page opens again.
    public static (Preview? preview, string grant, string? error) Authorize(string id, Store store)
    {
        var p = Find(id);
        if (p == null) return (null, "", "preview not found");
        return (p, Grant(id), null);
    }

    // Response is a preview as the page gets it: a file preview also carries
    // a fileUrl on the workbench's own address, with a grant of its own for
    // the page that asked (files.go's previewResponse).
    public static JsonObject Response(Preview p)
    {
        var o = p.ToJson();
        if (p.Proxy == null && p.Root.Length > 0)
        {
            var tok = Grant(p.ID, reusable: true, life: FileGrantLife);
            o["fileUrl"] = CurrentUrl + "/__files/" + tok + p.Entry;
        }
        return o;
    }

    // ServeFiles answers /__files/{grant}/{path}: a file preview's page on the
    // workbench's own address, signed in by the grant in the path (files.go's
    // serveFiles). Sandboxed: the page gets an opaque origin of its own, except
    // a real PDF, which browsers show only unsandboxed.
    public static async Task ServeFiles(HttpCtx ctx, string rest, string workbenchUrl)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        var slash = rest.IndexOf('/');
        var grant = slash < 0 ? rest : rest[..slash];
        var tail = slash < 0 ? "" : rest[(slash + 1)..];
        string id = "";
        lock (Gate)
        {
            if (Grants.TryGetValue(grant, out var g) && DateTime.UtcNow <= g.expires && g.reusable) id = g.preview;
        }
        var p = id.Length > 0 ? Find(id) : null;
        if (p == null || p.Proxy != null)
        {
            await Text(res, 401, "expired file grant").ConfigureAwait(false);
            return;
        }
        await ServeFile(ctx, p, tail, sandbox: true, workbenchUrl).ConfigureAwait(false);
    }

    // Serve answers /__preview/{id}/...: the grant signs the page in with a
    // cookie, then the file is served from its folder or the service proxied.
    public static async Task Serve(HttpCtx ctx, string rest, string workbenchUrl)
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
            // On its own origin a preview's paths are its own (/a.html); on
            // the workbench's origin they live under /__preview/<id>/.
            var ownOrigin = p.URL.StartsWith("http://p-", StringComparison.Ordinal);
            res.Headers["Set-Cookie"] = "preview_access=" + p.Secret + "; Path=" + (ownOrigin ? "/" : "/__preview/" + id) + "; HttpOnly; SameSite=Strict";
            res.StatusCode = 303;
            res.Headers["Location"] = ownOrigin ? p.Entry : p.URL + p.Entry;
            res.Close();
            return;
        }
        var cookie = req.Cookies["preview_access"]?.Value ?? "";
        if (cookie != p.Secret)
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
        await ServeFile(ctx, p, tail, sandbox: false, workbenchUrl).ConfigureAwait(false);
    }

    private static string ContentType(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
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
    private static async Task ServeFile(HttpCtx ctx, Preview p, string tail, bool sandbox, string workbenchUrl)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        var path = Uri.UnescapeDataString(tail);
        if (path.Length == 0) path = p.Entry.TrimStart('/');
        var full = Path.GetFullPath(Path.Combine(p.Root, path.Replace('/', Path.DirectorySeparatorChar)));
        var rootFull = Path.GetFullPath(p.Root);
        var rel = Path.GetRelativePath(rootFull, full);
        if (rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel) || !File.Exists(full))
        {
            await Text(res, 404, "not found").ConfigureAwait(false);
            return;
        }
        var entryRel = p.Entry.TrimStart('/');
        if (!MayServe(entryRel, rel.Replace('\\', '/'), p.Root))
        {
            await Text(res, 404, "not found").ConfigureAwait(false);
            return;
        }
        var bytes = await File.ReadAllBytesAsync(full).ConfigureAwait(false);
        var info = new FileInfo(full);
        var head = bytes[..Math.Min(bytes.Length, 512)];
        if (sandbox)
        {
            // A real PDF is left unsandboxed, since browsers do not show PDFs
            // in a sandbox; everything else gets an opaque origin of its own.
            if (bytes.Length >= 5 && Encoding.ASCII.GetString(bytes, 0, 5) == "%PDF-")
            {
                res.ContentType = "application/pdf";
                res.Headers["Content-Security-Policy"] = "frame-ancestors 'self'";
            }
            else
            {
                res.Headers["Content-Security-Policy"] = "sandbox allow-scripts allow-forms allow-popups allow-modals allow-downloads; frame-ancestors " + workbenchUrl;
            }
        }
        res.ContentType = ContentType(full);
        var stamp = info.Length + ":" + info.LastWriteTimeUtc.Ticks;
        res.Headers["ETag"] = "\"" + stamp + "\"";
        res.Headers["Cache-Control"] = "no-cache";
        var framed = PreviewNav.Framed(req);
        var html = PreviewNav.HtmlFile(info.Name, head);
        if (framed && html && bytes.Length <= PreviewNav.Max)
        {
            bytes = PreviewNav.WithNav(bytes);
            res.Headers["ETag"] = "\"" + stamp + "-nav\"";
            res.Headers["Vary"] = "Sec-Fetch-Dest";
        }
        res.ContentLength64 = bytes.Length;
        if (req.HttpMethod != "HEAD") await res.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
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
                // holdsPrivate: the folder is, or holds, the home folder or the
                // workbench's data folder (preview.go).
                if (string.Equals(full, pf, StringComparison.OrdinalIgnoreCase) || pf.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        catch (Exception) { }
        return false;
    }

    // Proxy forwards a service preview's request to its target, dropping the
    // page's cookies and origin (preview.go's ServeHTTP). An HTML page a frame
    // gets the navigation script; a page's absolute links are moved under the
    // preview's path (this client serves previews on its own origin under
    // /__preview/<id>/, there is no p-<id> host without a URL ACL).
    private static async Task Proxy(HttpCtx ctx, Preview p, string tail)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        var prefix = "/__preview/" + p.ID;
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
            var type = answer.Content.Headers.ContentType?.MediaType ?? "";
            var framed = PreviewNav.Framed(req);
            var encoding = answer.Content.Headers.ContentEncoding.FirstOrDefault() ?? "";
            var nav = false;
            if (framed && req.HttpMethod != "HEAD" && answer.StatusCode is not (HttpStatusCode.NoContent or HttpStatusCode.NotModified)
                && (encoding.Length == 0 || encoding == "identity") && type == "text/html" && body.Length <= PreviewNav.Max)
            {
                body = PreviewNav.WithNav(body);
                nav = true;
            }
            // On a preview's own origin its root-relative links are already
            // its own; only the /__preview/<id>/ path form needs them moved
            // under the prefix.
            var ownOrigin = p.URL.StartsWith("http://p-", StringComparison.Ordinal);
            if (!ownOrigin && (type is "text/html" or "text/css") && body.Length > 0)
            {
                var text = Encoding.UTF8.GetString(body);
                text = RewriteLinks(text, prefix, type == "text/html");
                body = Encoding.UTF8.GetBytes(text);
            }
            if (nav)
            {
                var tag = answer.Headers.ETag?.Tag ?? "";
                if (tag.Length > 0) res.Headers["ETag"] = tag.TrimEnd('"') + "-nav\"";
                res.Headers["Vary"] = "Sec-Fetch-Dest";
            }
            var loc = answer.Headers.Location?.ToString() ?? "";
            if (loc.StartsWith('/') && !loc.StartsWith("//", StringComparison.Ordinal))
            {
                res.Headers["Location"] = prefix + loc;
            }
            res.ContentLength64 = body.Length;
            if (req.HttpMethod != "HEAD") await res.OutputStream.WriteAsync(body).ConfigureAwait(false);
            res.Close();
        }
        catch (Exception)
        {
            await Text(res, 502, "Preview is starting or unavailable").ConfigureAwait(false);
        }
    }

    // RewriteLinks moves a page's root-relative links under the preview's
    // path, so a service that writes href="/x" still loads through
    // /__preview/<id>/x.
    private static string RewriteLinks(string text, string prefix, bool html)
    {
        if (html)
        {
            text = Regex.Replace(text, "(\\b(?:href|src|action)\\s*=\\s*[\"'])/(?!/)", "$1" + prefix + "/");
            text = Regex.Replace(text, "(url\\(\\s*[\"']?)/(?!/)", "$1" + prefix + "/");
        }
        else
        {
            text = Regex.Replace(text, "(url\\(\\s*[\"']?)/(?!/)", "$1" + prefix + "/");
        }
        return text;
    }

    private static async Task Text(HttpRes res, int status, string message)
    {
        var bytes = Encoding.UTF8.GetBytes(message);
        res.StatusCode = status;
        res.ContentType = "text/plain; charset=utf-8";
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        res.Close();
    }
}

// The preview panel's Back and Forward (preview_nav.go): a framed page is on
// another origin, so the panel can neither read where it is nor drive its
// history; HTML a preview serves to a frame ends with this script, which tells
// the panel each address the frame shows.
internal static class PreviewNav
{
    // Larger pages are served as they are; the panel then only knows that the
    // frame loaded.
    public const int Max = 8 << 20;

    public const string Script = "<script>/* agent-workbench: tells the preview panel where this frame is */" +
        "(function(){if(window.parent===window)return;" +
        "function s(r,d){try{parent.postMessage({type:\"aw-preview-nav\",url:location.href,replace:!!r,load:!!d},\"*\")}catch(e){}}" +
        "s(0,1);addEventListener(\"hashchange\",function(){s()});addEventListener(\"popstate\",function(){s()});" +
        "[\"pushState\",\"replaceState\"].forEach(function(n){var f=history[n];if(typeof f!==\"function\")return;" +
        "history[n]=function(){var v=f.apply(this,arguments);s(n===\"replaceState\");return v}})})();</script>";

    // Framed: a request for a frame's page, or from a browser that does not say
    // what it is for (the script does nothing outside a frame).
    public static bool Framed(HttpReq r)
    {
        var dest = r.Headers["Sec-Fetch-Dest"] ?? "";
        return dest is "" or "iframe" or "frame";
    }

    // HtmlFile: whether a file is served as HTML: by its extension, or sniffed
    // when it has none. XHTML is left alone, as a script after its root element
    // would not parse.
    public static bool HtmlFile(string name, byte[] head)
    {
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (ext is ".html" or ".htm") return true;
        if (ext.Length == 0)
        {
            var s = Encoding.ASCII.GetString(head).TrimStart();
            return s.StartsWith("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase) || s.StartsWith("<html", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    // WithNav appends the script after the document, so it never comes before
    // a doctype.
    public static byte[] WithNav(byte[] page)
    {
        var script = Encoding.UTF8.GetBytes(Script);
        var outBytes = new byte[page.Length + script.Length];
        Buffer.BlockCopy(page, 0, outBytes, 0, page.Length);
        Buffer.BlockCopy(script, 0, outBytes, page.Length, script.Length);
        return outBytes;
    }
}
