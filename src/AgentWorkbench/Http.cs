using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace AgentWorkbench;

// The handlers were written against HttpListener's request, response and
// context. This client serves them with Kestrel instead: Kestrel binds a
// socket of its own, so any Host name reaches the handler without a URL ACL
// (a preview's own origin p-<id>.<page host>:<port> included), and it carries
// WebSockets and chunked responses as HttpListener did. These thin wrappers
// keep the handlers' shape.
internal sealed class HttpReq
{
    private readonly HttpContext c;
    private readonly HttpRequest r;

    public HttpReq(HttpContext c)
    {
        this.c = c;
        r = c.Request;
        Headers = new NameValueCollection(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in r.Headers)
        {
            Headers[kv.Key] = kv.Value.ToString();
        }
        Cookies = new CookieJar(r.Cookies);
        QueryString = System.Web.HttpUtility.ParseQueryString(r.QueryString.Value ?? "");
        var scheme = r.Scheme;
        var host = r.Host.HasValue ? r.Host.Value : "localhost";
        var path = r.PathBase.Add(r.Path).ToUriComponent();
        Url = new Uri($"{scheme}://{host}{path}{r.QueryString.Value}");
        RemoteEndPoint = new IPEndPoint(c.Connection.RemoteIpAddress ?? IPAddress.Loopback, c.Connection.RemotePort);
    }

    public Uri Url { get; }
    public string HttpMethod => r.Method;
    public NameValueCollection Headers { get; }
    public Stream InputStream => r.Body;
    public CookieJar Cookies { get; }
    public IPEndPoint RemoteEndPoint { get; }
    public NameValueCollection QueryString { get; }
    public long ContentLength64 => r.ContentLength ?? -1;
    public string? ContentType => r.ContentType;
    public bool IsWebSocketRequest => c.WebSockets.IsWebSocketRequest;
    public bool IsSecureConnection => r.IsHttps;
}

// CookieJar reads a request's cookies: what HttpListener's CookieCollection
// gave (an entry with .Value, null when it is not there).
internal sealed class CookieJar
{
    private readonly IRequestCookieCollection cookies;

    public CookieJar(IRequestCookieCollection cookies)
    {
        this.cookies = cookies;
    }

    public CookieItem? this[string name] => cookies.TryGetValue(name, out var v) ? new CookieItem(v) : null;
}

internal sealed class CookieItem
{
    public CookieItem(string value)
    {
        Value = value;
    }

    public string Value { get; }
}

// ResHeaders writes a response's headers through to Kestrel's.
internal sealed class ResHeaders
{
    private readonly IHeaderDictionary h;

    public ResHeaders(IHeaderDictionary h)
    {
        this.h = h;
    }

    public string this[string key]
    {
        get => h[key].ToString();
        set => h[key] = value;
    }

    public void Add(string key, string value)
    {
        h[key] = h[key].Count == 0 ? value : h[key] + ", " + value;
    }
}

internal sealed class HttpRes
{
    private readonly HttpResponse r;

    public HttpRes(HttpContext c)
    {
        r = c.Response;
        Headers = new ResHeaders(r.Headers);
    }

    public int StatusCode
    {
        get => r.StatusCode;
        set => r.StatusCode = value;
    }

    public string? ContentType
    {
        get => r.ContentType;
        set => r.ContentType = value;
    }

    public ResHeaders Headers { get; }
    public Stream OutputStream => r.Body;

    public long ContentLength64
    {
        get => r.ContentLength ?? 0;
        set => r.ContentLength = value;
    }

    // HttpListener sent a response without a length chunked; Kestrel does the
    // same when no length is set.
    public bool SendChunked
    {
        get => r.ContentLength == null;
        set
        {
            if (value) r.ContentLength = null;
        }
    }

    // HttpListener closed the response here; Kestrel finishes it when the
    // handler returns. Nothing left to do.
    public void Close()
    {
    }
}

internal sealed class WsAccept
{
    public WsAccept(WebSocket socket)
    {
        WebSocket = socket;
    }

    public WebSocket WebSocket { get; }
}

internal sealed class HttpCtx
{
    private readonly HttpContext c;

    public HttpCtx(HttpContext c)
    {
        this.c = c;
        Request = new HttpReq(c);
        Response = new HttpRes(c);
    }

    public HttpReq Request { get; }
    public HttpRes Response { get; }

    public async Task<WsAccept> AcceptWebSocketAsync(object? _)
    {
        var socket = await c.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        return new WsAccept(socket);
    }
}