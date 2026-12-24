using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace AgentWorkbench;

// Server is the HTTP API the page uses: JSON under /api/, server-sent events
// on /api/events, and the WebView2 host's user data folder as the only other
// route. It answers on agent.localhost, as the Go workbench does, and refuses
// a request whose Host is not that name: a page on another site cannot read
// it, and a name pointed at 127.0.0.1 (DNS rebinding) does not match
// (server.go, access.go).
internal sealed class Server : IDisposable
{
    private const string SessionCookie = "aw_session";
    private const string HostName = "agent.localhost";

    private HttpListener listener;
    private readonly Manager manager;
    // Runs the routines that fall due (routine.go's RunRoutines).
    private readonly RoutineScheduler routines;
    // The CLI sign-ins started from the page (agents_login.go).
    private readonly Logins logins = new();
    // The command on this computer acting for the user (local_agent.go).
    private readonly LocalAgent localAgent = new();
    // Who may reach the workbench: this computer, or another device signed in
    // with the pairing code or password (auth.go).
    private readonly Remote remote;
    // The assistants this client keeps (MOSS): stored here, not in files.
    private readonly Assistants assistants;
    // The shells the preview panel opens, one per tab.
    private readonly Terminals terminals = new();
    // Stops the background loops when the client closes.
    private readonly CancellationTokenSource stop = new();
    private readonly NativeCatalog catalog;
    private readonly DateTime started = DateTime.UtcNow;
    private readonly string listen;
    private readonly string? stopToken;

    public string Url { get; private set; }
    public string Listen => listen;

    public Server(Manager manager, NativeCatalog catalog, string listenHost, int port)
    {
        this.manager = manager;
        routines = new RoutineScheduler(manager);
        remote = new Remote(manager.Store);
        this.catalog = catalog;
        listen = $"{listenHost}:{port}";
        // A prefix needs the wildcard: http.sys dispatches by host, so a
        // "127.0.0.1:PORT" prefix would never match the page's
        // agent.localhost, and the port would answer 503 from the
        // kernel's own HTTP server. The Host check below is what admits a
        // request, not the listener.
        // A "*" prefix needs a URL ACL (admin) on http.sys. Loopback names
        // do not, so register the two names the page uses instead.
        this.port = port;
        loopback = listenHost is "0.0.0.0" or "127.0.0.1" or "localhost" or "[::]" or "::";
        Url = $"http://{HostName}:{port}";
        listener = new HttpListener();
        var bindAll = listenHost is "0.0.0.0" or "::" or "[::]" or "+" or "*";
        if (bindAll)
        {
            // Other devices reach it: one prefix for every address. http.sys
            // needs a URL ACL for "+" (netsh http add urlacl url=http://+:PORT/
            // user=Everyone); a non-elevated client falls back to loopback and
            // says so.
            try
            {
                listener.Prefixes.Add($"http://+:{port}/");
                loopback = false;
                remote.BindAll = true;
            }
            catch (Exception)
            {
                listener = new HttpListener();
                listener.Prefixes.Add($"http://localhost:{port}/");
                listener.Prefixes.Add($"http://{HostName}:{port}/");
                loopback = true;
            }
        }
        else if (loopback)
        {
            // One prefix for every host name when a URL ACL for the port is
            // registered (netsh http add urlacl url=http://+:PORT/ user=Everyone,
            // "AgentWorkbench.exe install --urlacl"): previews then get origins
            // of their own (p-<id>.<page host>:PORT) as in Go. Without the ACL
            // the start is refused and Start falls back to localhost.
            listener.Prefixes.Add($"http://+:{port}/");
        }
        else
        {
            listener.Prefixes.Add($"http://{listenHost}:{port}/");
        }
        stopToken = Id.Next();
        KeepAwake.Apply(Flag("pref.preventSleep"), Flag("pref.preventLock"));
        Agents.Setting = manager.Store.Get;
        // A session the page opens from history (after a restart, or a native
        // record this client has no row for) is looked up among the CLIs' own
        // records, so sending to it reaches an engine again.
        manager.FindNative = id => catalog.Find(id);
        manager.DeleteNative = (agent, native) => catalog.Delete(agent, native);
        assistants = new Assistants(manager.Store);
        // What falls due runs (routine.go's RunRoutines): load the stored
        // routines and arm the timer.
        routines.Start();
        // Installed assistants' catalogs: what they could update, a minute
        // after start and then daily (catalog_update.go's updateLoop).
        // Background runs a stop of the workbench cut short are failed now
        // (assistant_background.go's endOpenChanges).
        Background.EndOpen(manager.Store);
        Background.OnChange = c => manager.Notify("assistant", c);
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try { await System.Threading.Tasks.Task.Delay(TimeSpan.FromMinutes(1), stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            while (!stop.Token.IsCancellationRequested)
            {
                CatalogUpdate.CheckUpdates();
                try { await System.Threading.Tasks.Task.Delay(TimeSpan.FromHours(24), stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        });
        // Probe the installed CLIs' versions in the background so the first
        // agents/setup answer already has them cached.
        _ = System.Threading.Tasks.Task.Run(Proc.WarmVersions);
        // And each tool's mode roster, which is read by asking the CLI.
        _ = System.Threading.Tasks.Task.Run(ToolModes.Warm);
        // A tool that names its own models (OpenCode) is asked the same way.
        // Its answer arrives in the background, so the page is told to read
        // again once it lands: a request made while the probe was out came
        // back empty, and the pills would stay blank until a reload.
        ToolModels.OnGained = agent => manager.Notify("capabilities", new JsonObject
        {
            ["agents"] = new JsonArray([agent]),
        });
        _ = System.Threading.Tasks.Task.Run(ToolModels.Warm);
        // And asked again on the page's own schedule: OpenCode serves its
        // model list, so it changes while the binary does not.
        ToolModels.SetTtl(RefreshMinutes());
        _ = System.Threading.Tasks.Task.Run(RefreshLoop);
    }

    // RefreshLoop re-reads the option rosters on the interval Settings shows,
    // until the client stops.
    private async Task RefreshLoop()
    {
        while (!stop.Token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(RefreshMinutes()), stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            try
            {
                RefreshOptions();
            }
            catch (Exception ex)
            {
                Log.Error("options refresh: " + ex.Message);
            }
        }
    }

    private bool Flag(string key, bool fallback = false)
    {
        var v = manager.Store.Get(key);
        return v == null ? fallback : v == "1";
    }

    // SettingsView is the settings the Access & security tab reads and saves.
    private JsonObject SettingsView()
    {
        var remoteMode = manager.Store.Get("pref.remoteAccess") ?? "off";
        var origins = manager.Store.Get("pref.allowedOrigins");
        JsonArray list;
        try
        {
            list = origins == null ? new JsonArray() : JsonNode.Parse(origins) as JsonArray ?? new JsonArray();
        }
        catch (Exception)
        {
            list = new JsonArray();
        }
        return new JsonObject
        {
            ["remoteAccess"] = remote.Mode,
            ["localSignin"] = Flag("pref.localSignin"),
            ["thisComputer"] = true,
            ["allowedOrigins"] = list,
            ["signedIn"] = remote.SignedIn(),
            ["storageBytes"] = manager.Store.SizeBytes(),
            ["retentionDays"] = 7,
        };
    }

    // OptionsRefreshView is the agent-options refresh schedule the page shows
    // (optionsRefresh.go): how often options are read again and when they were.
    private JsonObject OptionsRefreshView()
    {
        var minutes = RefreshMinutes();
        var last = manager.Store.Get("pref.optionsRefreshed");
        return new JsonObject
        {
            ["intervalMinutes"] = minutes,
            ["lastRefreshed"] = last,
            ["refreshing"] = false,
        };
    }

    private int RefreshMinutes() =>
        int.TryParse(manager.Store.Get("pref.optionsRefreshMinutes"), out var n) && n > 0 ? n : 60;

    // RefreshOptions asks every tool that names its own options again, and
    // tells the page when the answer changed: OpenCode's models come from its
    // service, so they can change while the binary stays the same.
    private void RefreshOptions()
    {
        manager.Store.Set("pref.optionsRefreshed", DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture));
        if (ToolModels.Refresh())
        {
            // The page reads the roster again for every agent that names its
            // own, so a model that appeared or went away is seen.
            manager.Notify("capabilities", new JsonObject
            {
                ["agents"] = new JsonArray(["opencode"]),
            });
        }
    }

    // Preferences is what the ⋯ menu's switches show (suggestion.go): stored
    // here, and the awake items say whether the keep-awake switches are held.
    private JsonObject Preferences()
    {
        var suggestions = Flag("pref.suggestions");
        var sleep = Flag("pref.preventSleep");
        var lockOn = Flag("pref.preventLock");
        // Whether each kind of conversation shows the work behind its replies
        // (transcript/details.ts). Assistant sessions default to folded: a
        // long agent run is noise unless it is asked for.
        var assistantDetails = Flag("pref.assistantDetails");
        var sessionDetails = manager.Store.Get("pref.sessionDetails") != "0";
        var err = KeepAwake.Error;
        JsonObject Awake(bool on) => new()
        {
            ["on"] = on,
            ["via"] = on ? "SetThreadExecutionState" : null,
            ["error"] = on ? err : null,
        };
        return new JsonObject
        {
            ["suggestions"] = suggestions,
            ["preventSleep"] = sleep,
            ["preventLock"] = lockOn,
            ["assistantDetails"] = assistantDetails,
            ["sessionDetails"] = sessionDetails,
            ["awake"] = new JsonObject { ["sleep"] = Awake(sleep), ["lock"] = Awake(lockOn) },
        };
    }

    // textEditMax: the most a text file in the preview panel may hold.
    private const int TextEditMax = 1 << 20;

    private readonly int port;
    private bool loopback;
    // The listener took the wildcard prefix: every host name reaches Handle,
    // so a preview can have an origin of its own (p-<id>.<page host>:port).
    private bool wildcard;

    public void Start()
    {
        try
        {
            listener.Start();
        }
        catch (HttpListenerException ex) when (ex.ErrorCode == 5 && loopback)
        {
            // agent.localhost needs a URL ACL (admin), which a non-elevated
            // client does not have; localhost is the one loopback name
            // HttpListener admits without it. Falling back loses nothing: the
            // Host check in Handle still refuses any other name, so DNS
            // rebinding is still blocked, and the page is told the localhost
            // URL it must use. No log line — this is the expected path, not an
            // error, and it would repeat on every start.
            listener.Close();
            listener = new HttpListener();
            listener.Prefixes.Add($"http://localhost:{port}/");
            Url = $"http://localhost:{port}";
            StartOrExplain();
        }
        catch (HttpListenerException ex) when (ex.ErrorCode == 5 && remote.BindAll)
        {
            // http://+:PORT/ needs a URL ACL (admin). Without one, bind this
            // computer only and say how to open it to other devices.
            Log.Info("wildcard listen needs a URL ACL: netsh http add urlacl url=http://+:" + port + "/ user=Everyone; falling back to this computer only");
            listener.Close();
            listener = new HttpListener();
            listener.Prefixes.Add($"http://localhost:{port}/");
            Url = $"http://localhost:{port}";
            remote.BindAll = false;
            loopback = true;
            StartOrExplain();
        }
        catch (HttpListenerException ex)
        {
            throw Explain(ex);
        }
        _ = Loop();
        wildcard = listener.Prefixes.Any(p => p.StartsWith("http://+:", StringComparison.Ordinal));
        Previews.SubdomainOrigins = wildcard;
        Previews.SetStore(manager.Store);
        Previews.CurrentUrl = Url;
        WriteServerInfo();
        // Agent messages: what was queued or on its way before this start
        // goes again (queues live in memory), and a receiver idle without
        // replying has its last words forwarded (agent_messages.go's
        // recoverMessages / messageFallbackLoop).
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try { AgentMessages.RecoverMessages(manager, assistants, started); }
            catch (Exception) { /* the next message is a new one */ }
        });
        _ = System.Threading.Tasks.Task.Run(() => AgentMessages.RunFallbackLoop(manager, assistants, stop.Token));
        // The agents' mailbox: requests left as files by a sandbox that cannot
        // reach loopback, answered by the same local API (local_mailbox.go).
        _ = System.Threading.Tasks.Task.Run(() => AgentMailbox.Serve(Paths.DataDir, $"http://localhost:{port}/", stop.Token));
    }

    // WriteServerInfo writes server.json into the data directory: how the
    // agent-workbench command finds the running workbench (pid, listen
    // address, version, stop token). Removed on exit.
    private void WriteServerInfo()
    {
        try
        {
            Directory.CreateDirectory(Paths.DataDir);
            var info = new JsonObject
            {
                ["pid"] = Environment.ProcessId,
                ["listen"] = listen,
                ["version"] = About.Version,
                ["mode"] = "direct",
                ["token"] = stopToken ?? "",
            };
            var tmp = Paths.ServerJson + ".tmp";
            File.WriteAllText(tmp, info.ToJsonString());
            File.Move(tmp, Paths.ServerJson, true);
        }
        catch (Exception)
        {
            // The command then says the workbench is not running.
        }
    }

    private void StartOrExplain()
    {
        try
        {
            listener.Start();
        }
        catch (HttpListenerException ex)
        {
            throw Explain(ex);
        }
    }

    private InvalidOperationException Explain(HttpListenerException ex) => ex.ErrorCode switch
    {
        32 or 183 => new InvalidOperationException($"端口 {port} 已被其他程序占用（可能是 Go 版 agent-workbench），请用 --port 指定其他端口。", ex),
        5 => new InvalidOperationException($"没有权限监听端口 {port}：需要 URL ACL（netsh http add urlacl）或以管理员运行。", ex),
        _ => new InvalidOperationException($"无法监听端口 {port}：{ex.Message}", ex),
    };

    private async Task Loop()
    {
        while (listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (HttpListenerException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            _ = Task.Run(() => Handle(ctx));
        }
    }

    // LocalAgentApi serves the command on this computer (local_agent.go):
    // what an agent may do here without the page's sign-in, admitted only by
    // LocalAgent.Authorized. For now the user's own repository of assistants.
    private async Task LocalAgentApi(HttpListenerRequest req, HttpListenerResponse res, string rest, string m)
    {
        // local_agent.go's localAgentAPI: the agents' own commands (an agent
        // in a session runs agent-workbench routine add / session new / …).
        var parts = rest.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var q = System.Web.HttpUtility.ParseQueryString(req.Url?.Query ?? "");
        async Task Bad(string? error)
        {
            await Text(res, 400, error ?? "bad request").ConfigureAwait(false);
        }
        if (rest == "routines" && m == "GET")
        {
            await SendJson(res, 200, new JsonArray([.. routines.List().Select(r => (JsonNode)r.ToJson())])).ConfigureAwait(false);
            return;
        }
        if (rest == "routines" && m == "POST")
        {
            var body = await Read(req).ConfigureAwait(false);
            var (made, error) = AgentRoutes.NewRoutine(routines, manager, assistants, body);
            if (error != null) { await Bad(error).ConfigureAwait(false); return; }
            await SendJson(res, 200, made!.ToJson()).ConfigureAwait(false);
            return;
        }
        if (parts.Length == 2 && parts[0] == "routines" && m == "DELETE")
        {
            var error = AgentRoutes.RemoveRoutine(routines, parts[1]);
            if (error != null) { await Bad(error).ConfigureAwait(false); return; }
            await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
            return;
        }
        if (rest == "assistants" && m == "POST")
        {
            var body = await Read(req).ConfigureAwait(false);
            var agent = Json.Str(body["agent"]);
            var sessions = Json.Str(body["sessions"]);
            if (sessions.Length == 0) sessions = "per-task";
            var (made, error) = assistants.New(Json.Str(body["name"]), Json.Str(body["dir"]), agent, sessions);
            if (error != null) { await Bad(error).ConfigureAwait(false); return; }
            await SendJson(res, 200, new JsonObject { ["assistant"] = made!.DeepClone() }).ConfigureAwait(false);
            return;
        }
        if (rest == "assistants/memory" && m == "POST")
        {
            var body = await Read(req).ConfigureAwait(false);
            var dir = "main";
            var session = "";
            var caller = AgentRoutes.CallerSession(manager, Json.Str(body["caller"]));
            if (caller != null)
            {
                var a = AgentRoutes.AssistantOf(assistants, caller.Cwd);
                if (a != null && Json.Str(a["memory"]) == "wiki")
                {
                    dir = Json.Str(a["dir"]);
                    session = caller.ID;
                }
            }
            var (started, error) = await System.Threading.Tasks.Task.Run(() =>
                AssistantIngest.IngestNow(manager, catalog, assistants, dir, session)).ConfigureAwait(false);
            if (error != null) { await Bad(error).ConfigureAwait(false); return; }
            await SendJson(res, 200, new JsonObject { ["started"] = started }).ConfigureAwait(false);
            return;
        }
        if (rest == "sessions" && m == "POST")
        {
            var body = await Read(req).ConfigureAwait(false);
            var (session, error) = await System.Threading.Tasks.Task.Run(() => AgentRoutes.NewSession(manager, assistants, body)).ConfigureAwait(false);
            if (error != null) { await Bad(error).ConfigureAwait(false); return; }
            await SendJson(res, 200, session!.ToJson()).ConfigureAwait(false);
            return;
        }
        if (rest == "assistants/catalog" && m == "GET")
        {
            var url = q["url"] ?? "";
            if (url.Length == 0) url = Json.Str(Catalogs.Sources(manager.Store)[0]["url"]);
            var (entries, error) = await System.Threading.Tasks.Task.Run(() => Catalogs.List(manager, url)).ConfigureAwait(false);
            if (error != null) { await Bad(error).ConfigureAwait(false); return; }
            await SendJson(res, 200, new JsonObject
            {
                ["catalog"] = url,
                ["assistants"] = new JsonArray([.. entries.Select(x => (JsonNode)x)]),
            }).ConfigureAwait(false);
            return;
        }
        if (rest == "assistants/clone" && m == "POST")
        {
            var body = await Read(req).ConfigureAwait(false);
            var url = Json.Str(body["url"]);
            var (result, error) = await System.Threading.Tasks.Task.Run(() =>
                Repository.Use(manager, assistants, url)).ConfigureAwait(false);
            if (error != null) { await Bad(error).ConfigureAwait(false); return; }
            await SendJson(res, 200, result!).ConfigureAwait(false);
            return;
        }
        if (rest == "assistants/install" && m == "POST")
        {
            var body = await Read(req).ConfigureAwait(false);
            var url = Json.Str(body["catalog"]);
            if (url.Length == 0) url = Json.Str(Catalogs.Sources(manager.Store)[0]["url"]);
            var (made, error) = await System.Threading.Tasks.Task.Run(() =>
                Catalogs.Install(manager, assistants, url, Json.Str(body["path"]), Json.Str(body["dir"]), Json.Str(body["agent"]))).ConfigureAwait(false);
            if (error != null) { await Bad(error).ConfigureAwait(false); return; }
            await SendJson(res, 200, made!).ConfigureAwait(false);
            return;
        }
        if (parts.Length == 3 && parts[0] == "assistants" && parts[2] == "update" && m == "POST")
        {
            var body = await Read(req).ConfigureAwait(false);
            var apply = Json.Bool(body["apply"]);
            try
            {
                var plan = await System.Threading.Tasks.Task.Run(() =>
                    CatalogUpdate.Run(parts[1], apply, body["choices"] as JsonObject, Json.Str(body["commit"]))).ConfigureAwait(false);
                await SendJson(res, 200, plan).ConfigureAwait(false);
            }
            catch (InvalidOperationException ex)
            {
                await Bad(ex.Message).ConfigureAwait(false);
            }
            return;
        }
        if (rest == "assistants/reload" && m == "POST")
        {
            await SendJson(res, 200, new JsonObject { ["assistants"] = assistants.All().Count }).ConfigureAwait(false);
            return;
        }
        if (rest == "targets" && m == "GET")
        {
            // The assistants and the latest sessions (all with all), as
            // agent_messages.go's AgentTargets lists them.
            await SendJson(res, 200, AgentMessages.Targets(manager, assistants, q["all"] == "1")).ConfigureAwait(false);
            return;
        }
        if (rest == "messages" && m == "POST")
        {
            var body = await Read(req).ConfigureAwait(false);
            var (result, error) = await System.Threading.Tasks.Task.Run(() =>
                AgentMessages.Ask(manager, assistants, Json.Str(body["caller"]), Json.Str(body["to"]), Json.Str(body["text"]), Json.Bool(body["new"]))).ConfigureAwait(false);
            if (error != null) { await Bad(error).ConfigureAwait(false); return; }
            await SendJson(res, 200, result!).ConfigureAwait(false);
            return;
        }
        if (parts.Length == 2 && parts[0] == "messages" && m == "GET")
        {
            var message = AgentMessages.Now(manager.Store, parts[1]);
            if (message == null) { await Text(res, 404, "no such message").ConfigureAwait(false); return; }
            await SendJson(res, 200, message).ConfigureAwait(false);
            return;
        }
        if (parts.Length == 3 && parts[0] == "messages" && parts[2] == "reply" && m == "POST")
        {
            var body = await Read(req).ConfigureAwait(false);
            var (message, error) = AgentMessages.Reply(manager, assistants, Json.Str(body["caller"]), parts[1], Json.Str(body["text"]));
            if (error != null) { await Bad(error).ConfigureAwait(false); return; }
            await SendJson(res, 200, message!).ConfigureAwait(false);
            return;
        }
        if (parts.Length == 3 && parts[0] == "assistants" && parts[2] == "send" && m == "POST")
        {
            // A message to an assistant from a session (agent send): the same
            // as messages POST, answering the session it went to.
            var body = await Read(req).ConfigureAwait(false);
            var (result, error) = await System.Threading.Tasks.Task.Run(() =>
                AgentMessages.Ask(manager, assistants, Json.Str(body["caller"]), parts[1], Json.Str(body["text"]))).ConfigureAwait(false);
            if (error != null) { await Bad(error).ConfigureAwait(false); return; }
            var toSession = Json.Str(result!["message"]?["toSession"]);
            await SendJson(res, 200, new JsonObject { ["id"] = toSession }).ConfigureAwait(false);
            return;
        }
        if (rest == "approvals/log" && m == "GET")
        {
            // This client keeps no approval log: nothing to list.
            await SendJson(res, 200, new JsonArray()).ConfigureAwait(false);
            return;
        }
        if (rest == "approvals/suggest" && m == "GET")
        {
            await SendJson(res, 200, new JsonObject { ["rules"] = new JsonArray(), ["toml"] = "" }).ConfigureAwait(false);
            return;
        }
        await Text(res, 404, "not found").ConfigureAwait(false);
    }


    // OriginAllowed: a change may come from the workbench's own origin, the
    // origin the request was made to, or an address listed in Settings
    // (auth.go originAllowed).
    private bool OriginAllowed(HttpListenerRequest req, string origin)
    {
        if (string.Equals(origin, Url, StringComparison.OrdinalIgnoreCase)) return true;
        var reqOrigin = $"{(req.IsSecureConnection ? "https" : "http")}://{req.Url?.Authority}";
        if (string.Equals(origin, reqOrigin, StringComparison.OrdinalIgnoreCase)) return true;
        var raw = manager.Store.Get("pref.allowedOrigins");
        if (raw != null)
        {
            try
            {
                if (JsonNode.Parse(raw) is JsonArray a
                    && a.Any(x => string.Equals(Json.Str(x), origin, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
            catch (Exception)
            {
                // An unreadable setting allows nothing extra.
            }
        }
        return false;
    }


    private async Task Handle(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        try
        {
            res.Headers["X-Content-Type-Options"] = "nosniff";
            res.Headers["Referrer-Policy"] = "no-referrer";
            // A preview's own origin (preview.go): p-<id>.<page host>:<port>.
            // Only when the listener took the wildcard prefix (a URL ACL was
            // registered); otherwise a preview is served under /__preview/<id>/
            // on the workbench's own origin.
            if (wildcard && Previews.TryPreviewHost(req.Headers["Host"] ?? "", out var previewId, out var previewPageHost))
            {
                var previewPath = req.Url?.AbsolutePath ?? "/";
                await Previews.Serve(ctx, previewId + "/" + previewPath.TrimStart('/'), "http://" + previewPageHost).ConfigureAwait(false);
                return;
            }
            // Who may be served at all (auth.go access.go): this computer, or
            // another device while access from other devices is on.
            if (!remote.Allowed(req, HostName))
            {
                await Text(res, 403, "unrecognized host").ConfigureAwait(false);
                return;
            }
            var path = req.Url?.AbsolutePath ?? "/";
            if (path.StartsWith("/api/local/", StringComparison.Ordinal))
            {
                // Not a page: the command on this computer, with the token.
                if (!localAgent.Authorized(req))
                {
                    await Text(res, 403, "forbidden").ConfigureAwait(false);
                    return;
                }
                await LocalAgentApi(req, res, path["/api/local/".Length..], req.HttpMethod).ConfigureAwait(false);
                return;
            }
            if (path.StartsWith("/__files/", StringComparison.Ordinal))
            {
                // A file preview's page on the workbench's own address, signed
                // in by the grant in the path (files.go's serveFiles).
                await Previews.ServeFiles(ctx, path["/__files/".Length..], Url).ConfigureAwait(false);
                return;
            }
            if (path.StartsWith("/__preview/", StringComparison.Ordinal))
            {
                // A preview the page opened (preview.go): a file served from
                // its folder, or a service proxied, signed in by its grant.
                await Previews.Serve(ctx, path["/__preview/".Length..], Url).ConfigureAwait(false);
                return;
            }
            if (path.StartsWith("/api/", StringComparison.Ordinal))
            {
                res.Headers["Cache-Control"] = "no-store";
                // A change must come from a page on this host: any other
                // Origin is a site driving the client through the browser
                // (auth.go originAllowed).
                if (req.HttpMethod is not ("GET" or "HEAD"))
                {
                    var origin = req.Headers["Origin"];
                    if (origin != null && !OriginAllowed(req, origin))
                    {
                        await Text(res, 403, "invalid origin").ConfigureAwait(false);
                        return;
                    }
                }
                // Another device (or this one when sign-in here is on) must
                // be signed in before any API answers, except the sign-in
                // itself and the status that says whether it is needed.
                var apiPath = path[5..];
                var local = Remote.IsThisComputer(req);
                if (apiPath is not ("login" or "auth/status" or "about") && !remote.Authenticated(req, local))
                {
                    if (remote.Mode == "password")
                    {
                        res.Headers["WWW-Authenticate"] = "Basic realm=\"Agent Workbench\"";
                    }
                    res.StatusCode = 401;
                    await SendJson(res, 401, new JsonObject
                    {
                        ["authenticated"] = false,
                        ["local"] = false,
                        ["thisComputer"] = local,
                        ["method"] = remote.Mode,
                    }).ConfigureAwait(false);
                    return;
                }
                await Api(ctx, req, res, path[5..]).ConfigureAwait(false);
                return;
            }
            await Static(res, path).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try
            {
                await Text(res, 500, ex.Message).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The client went away; nothing left to say.
            }
        }
        finally
        {
            try
            {
                res.Close();
            }
            catch (Exception)
            {
                // Already closed by a stream.
            }
        }
    }

    private static async Task Text(HttpListenerResponse res, int status, string body)
    {
        res.StatusCode = status;
        res.ContentType = "text/plain; charset=utf-8";
        var bytes = Encoding.UTF8.GetBytes(body);
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
    }

    private static async Task SendJson(HttpListenerResponse res, int status, JsonNode? body)
    {
        res.StatusCode = status;
        res.ContentType = "application/json";
        var bytes = Encoding.UTF8.GetBytes(Json.Dump(body));
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
    }

    private static async Task<JsonObject> Read(HttpListenerRequest req)
    {
        using var reader = new StreamReader(req.InputStream, Encoding.UTF8);
        var text = await reader.ReadToEndAsync().ConfigureAwait(false);
        return Json.Parse(text) ?? new JsonObject();
    }

    // Api is the whole route table, one prefix per feature, as server.go's
    // switch is: a path belongs to the thing it names, and a GET that changes
    // nothing is served without a body.
    private async Task Api(HttpListenerContext ctx, HttpListenerRequest req, HttpListenerResponse res, string path)
    {
        var m = req.HttpMethod;
        var q = System.Web.HttpUtility.ParseQueryString(req.Url?.Query ?? "");
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);

        switch (path)
        {
            case "auth/status":
                {
                    var local = Remote.IsThisComputer(req);
                    var ok = remote.Authenticated(req, local);
                    await SendJson(res, 200, new JsonObject
                    {
                        ["authenticated"] = ok,
                        ["local"] = local && !remote.LocalSignin,
                        ["thisComputer"] = local,
                        ["method"] = remote.Mode,
                    }).ConfigureAwait(false);
                    return;
                }
            case "login" when m == "POST":
                {
                    var lbody = await Read(req).ConfigureAwait(false);
                    var mode = remote.Mode;
                    var isLocal = Remote.IsThisComputer(req);
                    if (mode == "off")
                    {
                        // Other devices are off: this computer is already in.
                        await SendJson(res, 200, new JsonObject { ["authenticated"] = isLocal, ["local"] = isLocal, ["thisComputer"] = isLocal, ["method"] = "off" }).ConfigureAwait(false);
                        return;
                    }
                    var token = remote.SignIn(req, Json.Str(lbody["code"]), Json.Str(lbody["username"]), Json.Str(lbody["password"]));
                    if (token.Length == 0)
                    {
                        await Text(res, 401, "the sign-in is not right").ConfigureAwait(false);
                        return;
                    }
                    res.Headers.Add("Set-Cookie", $"{Remote.CookieName}={token}; Path=/; HttpOnly; SameSite=Strict; Max-Age=43200");
                    await SendJson(res, 200, new JsonObject { ["authenticated"] = true, ["local"] = false, ["thisComputer"] = isLocal, ["method"] = mode }).ConfigureAwait(false);
                    return;
                }
            case "about":
                await SendJson(res, 200, About.View(Url, "wpf", started, manager)).ConfigureAwait(false);
                return;
            case "settings" when m == "PUT":
                {
                    var sbody = await Read(req).ConfigureAwait(false);
                    if (sbody.ContainsKey("remoteAccess"))
                    {
                        var mode = Json.Str(sbody["remoteAccess"]);
                        manager.Store.Set("pref.remoteAccess", mode is "pairing" or "password" ? mode : "off");
                        if (mode == "pairing") _ = remote.PairingCode();
                    }
                    if (sbody.ContainsKey("localSignin"))
                        manager.Store.Set("pref.localSignin", Json.Bool(sbody["localSignin"]) ? "1" : "0");
                    if (sbody.ContainsKey("username") || sbody.ContainsKey("password"))
                        remote.SaveCredentials(Json.Str(sbody["username"]), Json.Str(sbody["password"]));
                    if (sbody["allowedOrigins"] is JsonArray origins)
                        manager.Store.Set("pref.allowedOrigins", origins.ToJsonString());
                    await SendJson(res, 200, SettingsView()).ConfigureAwait(false);
                    return;
                }
            case "settings":
                await SendJson(res, 200, SettingsView()).ConfigureAwait(false);
                return;
            case "settings/secrets":
                {
                    var sec = new JsonObject();
                    if (remote.Mode == "pairing") sec["pairingCode"] = remote.PairingCode();
                    if (remote.Mode == "password")
                    {
                        var (u, p) = remote.Credentials();
                        sec["username"] = u;
                        sec["password"] = p;
                    }
                    await SendJson(res, 200, sec).ConfigureAwait(false);
                    return;
                }
            case "settings/signout-others" when m == "POST":
                await SendJson(res, 200, new JsonObject { ["ended"] = remote.SignOutOthers(req), ["settings"] = SettingsView() }).ConfigureAwait(false);
                return;
            case "options-refresh" when m == "PUT":
                {
                    var obody = await Read(req).ConfigureAwait(false);
                    var minutes = obody["intervalMinutes"] is JsonValue mv && mv.TryGetValue<int>(out var iv) ? iv : 60;
                    manager.Store.Set("pref.optionsRefreshMinutes", minutes.ToString());
                    // A roster's answer is trusted for the same interval, so
                    // changing it also changes how soon a model list ages out.
                    ToolModels.SetTtl(minutes);
                    await SendJson(res, 200, OptionsRefreshView()).ConfigureAwait(false);
                    return;
                }
            case "options-refresh" when m == "POST":
                // Read the rosters again now, as the schedule would: this is
                // the Refresh button in Settings, and OpenCode's models come
                // from its service, so a click can bring new ones.
                await Task.Run(RefreshOptions).ConfigureAwait(false);
                await SendJson(res, 200, OptionsRefreshView()).ConfigureAwait(false);
                return;
            case "options-refresh":
                await SendJson(res, 200, OptionsRefreshView()).ConfigureAwait(false);
                return;
            case "agents/setup" when m == "PUT":
                {
                    var abody = await Read(req).ConfigureAwait(false);
                    foreach (var spec in Registry.All)
                    {
                        if (abody[spec.Id] is not JsonObject o) continue;
                        manager.Store.Set("agents.program." + spec.Id, Json.Str(o["path"]).Trim());
                        manager.Store.Set("agents.home." + spec.Id, Json.Str(o["home"]).Trim());
                    }
                    await SendJson(res, 200, AgentsViewWithLogin()).ConfigureAwait(false);
                    return;
                }
            case "agents/setup":
                await SendJson(res, 200, AgentsViewWithLogin()).ConfigureAwait(false);
                return;
            case var ap when ap.StartsWith("agents/", StringComparison.Ordinal) && ap.EndsWith("/check", StringComparison.Ordinal) && m == "POST":
                {
                    var id = ap["agents/".Length..^"/check".Length];
                    var cbody = await Read(req).ConfigureAwait(false);
                    await SendJson(res, 200, AgentsViewOneWithLogin(id, Json.Str(cbody["path"]), Json.Str(cbody["home"]))).ConfigureAwait(false);
                    return;
                }
            case var lp when lp.StartsWith("agents/", StringComparison.Ordinal) && (lp.EndsWith("/login", StringComparison.Ordinal) || lp.EndsWith("/login/code", StringComparison.Ordinal)):
                {
                    var segs = lp.Split('/');
                    var agentId = segs.Length >= 2 ? segs[1] : "";
                    var isCode = lp.EndsWith("/login/code", StringComparison.Ordinal);
                    if (isCode)
                    {
                        if (m != "POST")
                        {
                            await Text(res, 405, "method not allowed").ConfigureAwait(false);
                            return;
                        }
                        var cb = await Read(req).ConfigureAwait(false);
                        var (cst, cerr) = logins.Code(agentId, Json.Str(cb["code"]));
                        if (cerr != null)
                        {
                            await Text(res, 400, cerr).ConfigureAwait(false);
                            return;
                        }
                        await SendJson(res, 200, cst!).ConfigureAwait(false);
                        return;
                    }
                    switch (m)
                    {
                        case "GET":
                            await SendJson(res, 200, logins.Snapshot(agentId)).ConfigureAwait(false);
                            return;
                        case "POST":
                            {
                                var lb = await Read(req).ConfigureAwait(false);
                                var (lst, lerr) = logins.Start(agentId, Json.Str(lb["method"]));
                                if (lerr != null)
                                {
                                    await Text(res, 400, lerr).ConfigureAwait(false);
                                    return;
                                }
                                await SendJson(res, 200, lst!).ConfigureAwait(false);
                                return;
                            }
                        case "DELETE":
                            logins.Cancel(agentId);
                            await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
                            return;
                    }
                    await Text(res, 405, "method not allowed").ConfigureAwait(false);
                    return;
                }
            case var up when up.StartsWith("agents/", StringComparison.Ordinal) && up.EndsWith("/usage", StringComparison.Ordinal):
                {
                    // What the CLI says of its quotas (telemetry.go's
                    // probeMetadata usageOnly): Codex account/rateLimits/read,
                    // Claude get_usage, agy usage --json. Kept a minute; a
                    // refresh asks at once.
                    var usageAgent = up["agents/".Length..^"/usage".Length];
                    var usageCwd = q["cwd"] ?? "";
                    var refreshUsage = (q["refresh"] ?? "") == "1";
                    var usage = await System.Threading.Tasks.Task.Run(() => Probe.Cached(usageAgent, usageCwd, true, refreshUsage)).ConfigureAwait(false);
                    await SendJson(res, 200, usage ?? new JsonObject { ["usage"] = null }).ConfigureAwait(false);
                    return;
                }
            case var ur when ur.StartsWith("agents/", StringComparison.Ordinal) && ur.EndsWith("/usage/reset", StringComparison.Ordinal) && m == "POST":
                // A banked reset spent: the CLI owns that, so nothing is spent here.
                await Read(req).ConfigureAwait(false);
                await SendJson(res, 200, new JsonObject { ["ok"] = true, ["usage"] = null }).ConfigureAwait(false);
                return;
            case "assistants/moss" when m == "POST":
                {
                    // Taking MOSS on (or leaving it): its record's enabled flag.
                    var mb = await Read(req).ConfigureAwait(false);
                    assistants.Patch("main", new JsonObject { ["enabled"] = Json.Bool(mb["take"]) });
                    await SendJson(res, 200, AssistantsView()).ConfigureAwait(false);
                    return;
                }
            case "terminal-audit":
                await SendJson(res, 200, new JsonArray()).ConfigureAwait(false);
                return;
            // The page asks for these on load and on its own timers. This
            // client does not implement the feature behind each one, so it
            // answers with the empty shape that feature returns when it has
            // nothing, not a 404: a 404 is the page's "the server is broken"
            // path, and leaving seven of them in the console hides the one
            // that is a real fault.
            case "workspaces":
                // native.go's Workspaces: the folders sessions were started in.
                await SendJson(res, 200, Workspaces()).ConfigureAwait(false);
                return;
            case "preferences" when m == "PATCH":
                {
                    var prefBody = await Read(req).ConfigureAwait(false);
                    if (prefBody.ContainsKey("suggestions"))
                        manager.Store.Set("pref.suggestions", Json.Bool(prefBody["suggestions"]) ? "1" : "0");
                    if (prefBody.ContainsKey("preventSleep"))
                        manager.Store.Set("pref.preventSleep", Json.Bool(prefBody["preventSleep"]) ? "1" : "0");
                    if (prefBody.ContainsKey("preventLock"))
                        manager.Store.Set("pref.preventLock", Json.Bool(prefBody["preventLock"]) ? "1" : "0");
                    if (prefBody.ContainsKey("assistantDetails"))
                        manager.Store.Set("pref.assistantDetails", Json.Bool(prefBody["assistantDetails"]) ? "1" : "0");
                    if (prefBody.ContainsKey("sessionDetails"))
                        manager.Store.Set("pref.sessionDetails", Json.Bool(prefBody["sessionDetails"]) ? "1" : "0");
                    KeepAwake.Apply(Flag("pref.preventSleep"), Flag("pref.preventLock"));
                    await SendJson(res, 200, Preferences()).ConfigureAwait(false);
                    return;
                }
            case "preferences":
                await SendJson(res, 200, Preferences()).ConfigureAwait(false);
                return;
            case "pick-folder" when m == "POST":
                {
                    var pickBody = await Read(req).ConfigureAwait(false);
                    var (picked, shown) = FolderPicker.Pick(Json.Str(pickBody["title"]), Json.Str(pickBody["start"]));
                    await SendJson(res, 200, new JsonObject { ["path"] = picked, ["native"] = shown }).ConfigureAwait(false);
                    return;
                }
            case "sidebar":
                await SendJson(res, 200, new JsonObject { ["pins"] = new JsonArray(), ["order"] = new JsonArray(), ["hidden"] = new JsonArray(), ["collapsed"] = new JsonArray() }).ConfigureAwait(false);
                return;
            case "routines":
                await RoutinesApi(req, res, "", m).ConfigureAwait(false);
                return;
            case var rt when rt.StartsWith("routines/", StringComparison.Ordinal):
                await RoutinesApi(req, res, rt["routines/".Length..], m).ConfigureAwait(false);
                return;
            case "assistants":
                if (m == "POST")
                {
                    // A new assistant from the page (assistant.go's NewAssistant).
                    var nb = await Read(req).ConfigureAwait(false);
                    var (made, nerr) = assistants.New(Json.Str(nb["name"]), Json.Str(nb["dir"]), Json.Str(nb["agent"]), Json.Str(nb["sessions"]));
                    if (nerr != null)
                    {
                        await Text(res, 400, nerr).ConfigureAwait(false);
                        return;
                    }
                    await SendJson(res, 200, made!).ConfigureAwait(false);
                    return;
                }
                await SendJson(res, 200, AssistantsView()).ConfigureAwait(false);
                return;
            case "assistants/reload":
                // The page reads the answer as the list itself
                // (useAssistants: api<Assistants>("assistants/reload")), not
                // as {ok}, so an "ok" body leaves .assistants undefined and
                // the composer's target list takes the whole page down.
                await SendJson(res, 200, AssistantsView()).ConfigureAwait(false);
                return;
            case "assistants/settings" when m == "PATCH":
                {
                    // The advisor's own settings (its language, for one):
                    // stored and handed back in the page's shape.
                    var set = await Read(req).ConfigureAwait(false);
                    foreach (var kv in set)
                    {
                        manager.Store.Set("assistant.settings." + kv.Key,
                            kv.Value is JsonValue v && v.TryGetValue<string>(out var s) ? s : kv.Value?.ToJsonString() ?? "");
                    }
                    await SendJson(res, 200, AssistantSettingsView()).ConfigureAwait(false);
                    return;
                }
            case "assistants/settings":
                await SendJson(res, 200, AssistantSettingsView()).ConfigureAwait(false);
                return;
            case "assistants/catalogs" when m == "GET":
                await SendJson(res, 200, new JsonArray([.. Catalogs.Sources(manager.Store).Select(x => (JsonNode)x)])).ConfigureAwait(false);
                return;
            case "assistants/catalogs" when m == "PUT":
                {
                    // The body is a JSON array ([{url}]), not an object, so it
                    // is read here rather than through Read().
                    using var reader = new StreamReader(req.InputStream, Encoding.UTF8);
                    var text = await reader.ReadToEndAsync().ConfigureAwait(false);
                    JsonArray arr;
                    try
                    {
                        arr = JsonNode.Parse(text) as JsonArray ?? new JsonArray();
                    }
                    catch (System.Text.Json.JsonException)
                    {
                        arr = new JsonArray();
                    }
                    var (list, error) = Catalogs.SetSources(manager.Store, arr);
                    if (error != null)
                    {
                        await Text(res, 400, error).ConfigureAwait(false);
                        return;
                    }
                    await SendJson(res, 200, new JsonArray([.. list!.Select(x => (JsonNode)x)])).ConfigureAwait(false);
                    return;
                }
            case "assistants/catalog" when m == "GET":
                {
                    var url = q["url"] ?? "";
                    if (url.Length == 0)
                    {
                        await Text(res, 400, "a catalog url is required").ConfigureAwait(false);
                        return;
                    }
                    var (entries, error) = await System.Threading.Tasks.Task.Run(() => Catalogs.List(manager, url)).ConfigureAwait(false);
                    if (error != null)
                    {
                        await Text(res, 400, error).ConfigureAwait(false);
                        return;
                    }
                    await SendJson(res, 200, new JsonObject
                    {
                        ["catalog"] = url,
                        ["assistants"] = new JsonArray([.. entries.Select(x => (JsonNode)x)]),
                    }).ConfigureAwait(false);
                    return;
                }
            case "assistants/changes" when m == "GET":
                await SendJson(res, 200, new JsonArray([.. manager.Store.Changes().Select(x => (JsonNode)x)])).ConfigureAwait(false);
                return;
            case var cp when cp.StartsWith("assistants/changes/", StringComparison.Ordinal) && m == "POST":
                {
                    // Retry a failed ingest (ingest.go's RetryChange); undo
                    // is a git operation this client does not do.
                    var segs = cp.Split('/');
                    var cid = segs.Length > 2 ? segs[2] : "";
                    var what = segs.Length > 3 ? segs[3] : "";
                    var change = manager.Store.GetChange(cid);
                    if (change == null)
                    {
                        await Text(res, 404, "no such change").ConfigureAwait(false);
                        return;
                    }
                    if (what == "undo")
                    {
                        // Reverts the change's commit (assistant_background.go's
                        // UndoChange): only its own files, other work stays.
                        var (undone, uerr) = await System.Threading.Tasks.Task.Run(() =>
                            Background.Undo(manager.Store, cid)).ConfigureAwait(false);
                        if (uerr != null)
                        {
                            await Text(res, 400, uerr).ConfigureAwait(false);
                            return;
                        }
                        await SendJson(res, 200, undone!).ConfigureAwait(false);
                        return;
                    }
                    if (what != "retry")
                    {
                        await Text(res, 404, "not found").ConfigureAwait(false);
                        return;
                    }
                    if (Json.Str(change["kind"]) != "ingest" || Json.Str(change["status"]) != "failed")
                    {
                        await Text(res, 400, "only a failed ingest can be run again").ConfigureAwait(false);
                        return;
                    }
                    var retried = await System.Threading.Tasks.Task.Run(() =>
                        AssistantIngest.Retry(manager, assistants, change)).ConfigureAwait(false);
                    if (retried.error != null)
                    {
                        await Text(res, 400, retried.error).ConfigureAwait(false);
                        return;
                    }
                    await SendJson(res, 200, retried.change!).ConfigureAwait(false);
                    return;
                }
            case "assistants/migrate":
            case "assistants/sync":
                // Catalogues, pending changes and sync are not read by this
                // client; the page asks for them on load, so an empty list is
                // the honest answer (a 404 is its "the server is broken" path).
                await SendJson(res, 200, new JsonArray()).ConfigureAwait(false);
                return;
            case "assistants/setup":
                await SendJson(res, 200, new JsonObject { ["session"] = null, ["root"] = AssistantRoot() }).ConfigureAwait(false);
                return;
            case "assistants/install":
                {
                    var ib = await Read(req).ConfigureAwait(false);
                    var (installed, error) = await System.Threading.Tasks.Task.Run(() =>
                        Catalogs.Install(manager, assistants, Json.Str(ib["catalog"]), Json.Str(ib["path"]), Json.Str(ib["dir"]), Json.Str(ib["agent"]))).ConfigureAwait(false);
                    if (error != null)
                    {
                        await Text(res, 400, error).ConfigureAwait(false);
                        return;
                    }
                    await SendJson(res, 200, installed!).ConfigureAwait(false);
                    return;
                }
            case var ap when ap.StartsWith("assistants/", StringComparison.Ordinal):
                if (await AssistantRoute(req, res, ap["assistants/".Length..], m).ConfigureAwait(false))
                {
                    return;
                }
                break;
            case var p when p.StartsWith("agents/", StringComparison.Ordinal) && p.EndsWith("/defaults", StringComparison.Ordinal):
                {
                    // What a new session of this tool starts with: the tool's
                    // own first entries when it names them (OpenCode's model,
                    // mode and so on), else the built-in empty defaults.
                    var defAgent = p["agents/".Length..^"/defaults".Length];
                    var firstModel = ToolModels.Models(defAgent).Select(m => m.Id).FirstOrDefault() ?? "";
                    var firstEffort = ToolModels.Efforts(defAgent).Select(m => m.Id).FirstOrDefault() ?? "";
                    var firstMode = AgentModes.Modes(defAgent).Select(m => m.Id).FirstOrDefault() ?? "";
                    var firstPerm = AgentModes.Permissions(defAgent).Select(m => m.Id).FirstOrDefault() ?? "";
                    await SendJson(res, 200, new JsonObject
                    {
                        ["model"] = firstModel,
                        ["effort"] = firstEffort,
                        ["mode"] = firstMode,
                        ["permissions"] = firstPerm,
                    }).ConfigureAwait(false);
                    return;
                }
            case var p when p.StartsWith("agents/", StringComparison.Ordinal) && p.EndsWith("/capabilities", StringComparison.Ordinal):
                // The composer's model menu: what the CLI itself says it offers
                // (telemetry.go's probeMetadata: Codex app-server model/list and
                // permissionProfile/list; Claude's initialize) for a while, and
                // what the static tables and CC Switch know when it cannot be
                // asked.
                {
                    var capAgent = p["agents/".Length..^"/capabilities".Length];
                    var capCwd = q["cwd"] ?? "";
                    var probed = await System.Threading.Tasks.Task.Run(() => Probe.Cached(capAgent, capCwd)).ConfigureAwait(false);
                    await SendJson(res, 200, probed ?? CcSwitch.Capabilities(capAgent)).ConfigureAwait(false);
                    return;
                }
            case var p when p.StartsWith("agents/", StringComparison.Ordinal) && p.EndsWith("/model", StringComparison.Ordinal) && m == "POST":
                {
                    var modelAgent = p["agents/".Length..^"/model".Length];
                    var mbody = await Read(req).ConfigureAwait(false);
                    var (ok, err, backup) = AgentConfig.SetModel(modelAgent, Json.Str(mbody["model"]));
                    await SendJson(res, ok ? 200 : 400, new JsonObject { ["ok"] = ok, ["error"] = err, ["backup"] = backup }).ConfigureAwait(false);
                    return;
                }
            case var p when p.StartsWith("agents/", StringComparison.Ordinal) && p.EndsWith("/visible", StringComparison.Ordinal) && m == "POST":
                {
                    // Settings → Agents: show or hide the tool in the picker.
                    var visAgent = p["agents/".Length..^"/visible".Length];
                    var vbody = await Read(req).ConfigureAwait(false);
                    manager.Store.Set("agents.hidden." + visAgent, Json.Bool(vbody["visible"]) ? "0" : "1");
                    await SendJson(res, 200, AgentsViewWithLogin()).ConfigureAwait(false);
                    return;
                }
            case "events":
                await Events(req, res, q["session"] ?? "", q["after"] ?? "").ConfigureAwait(false);
                return;
            case "sessions" when m == "GET":
                await SendJson(res, 200, SessionsDelta(q["since"] ?? "")).ConfigureAwait(false);
                return;
            case "sessions" when m == "POST":
                await CreateSession(req, res).ConfigureAwait(false);
                return;
            case "history":
                await SendJson(res, 200, History(q["session"] ?? "", q["limit"] ?? "200", q["before"] ?? "")).ConfigureAwait(false);
                return;
            case "uploads" when m == "POST":
                await UploadImage(req, res).ConfigureAwait(false);
                return;
            case "media":
                await Media(req, res, q["path"] ?? "").ConfigureAwait(false);
                return;
            case "wiki" when m is "GET" or "HEAD":
                await WikiView(req, res).ConfigureAwait(false);
                return;
            case "wiki" when m is not ("GET" or "HEAD"):
                res.Headers["Allow"] = "GET, HEAD";
                await Text(res, 405, "The wiki is read here, not changed.").ConfigureAwait(false);
                return;
            case "wiki/media" when m is "GET" or "HEAD":
                await WikiMedia(req, res, q["path"] ?? "").ConfigureAwait(false);
                return;
            case "wiki/media":
                res.Headers["Allow"] = "GET, HEAD";
                await Text(res, 405, "The wiki is read here, not changed.").ConfigureAwait(false);
                return;
            case "engines/warm" when m == "POST":
                {
                    var wbody = await Read(req).ConfigureAwait(false);
                    var agent = Json.Str(wbody["agent"]);
                    var cwd = Json.Str(wbody["cwd"]);
                    if (cwd.Trim().Length == 0 || !Directory.Exists(cwd))
                    {
                        await Text(res, 400, "the folder does not exist: " + cwd).ConfigureAwait(false);
                        return;
                    }
                    manager.Warm.New(agent, cwd, Options.From(wbody["options"] as JsonObject));
                    await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
                    return;
                }
            case "engines/warm":
                await Text(res, 404, "not found").ConfigureAwait(false);
                return;
            case "engines/starting":
                await SendJson(res, 200, manager.Warm.Starting(q["agent"] ?? "", q["cwd"] ?? "")).ConfigureAwait(false);
                return;
            case "dirs":
                await SendJson(res, 200, Dirs(q["path"] ?? "")).ConfigureAwait(false);
                return;
            case "commands":
                await SendJson(res, 200, new JsonObject { ["commands"] = WorkbenchCommands(), ["skills"] = new JsonArray() }).ConfigureAwait(false);
                return;
            case "previews" when m == "POST":
                {
                    // Opening a preview (preview.go's CreatePreview): a file
                    // served from its folder, or a service (attached, or one
                    // the workbench starts with a command and a port).
                    var pbody = await Read(req).ConfigureAwait(false);
                    var (preview, grant, perr) = await System.Threading.Tasks.Task.Run(() =>
                        Previews.Create(manager, Json.Str(pbody["session"]), Json.Str(pbody["kind"]), Json.Str(pbody["path"]),
                            Json.Str(pbody["target"]), Json.Str(pbody["command"]), (int)Json.Num(pbody["port"]), Url, Paths.DataDir)).ConfigureAwait(false);
                    if (perr != null)
                    {
                        await Text(res, 400, perr).ConfigureAwait(false);
                        return;
                    }
                    await SendJson(res, 200, new JsonObject { ["preview"] = Previews.Response(preview!), ["grant"] = grant }).ConfigureAwait(false);
                    return;
                }
            case "previews":
                // What sessions produced, for the Outputs panel: the previews
                // this workbench serves now.
                await SendJson(res, 200, new JsonArray([.. Previews.All().Select(x => (JsonNode)x.ToJson())])).ConfigureAwait(false);
                return;
            case "text" when m == "GET" || m == "PUT":
                {
                    // Text files edited in the preview panel (textfile.go): any
                    // UTF-8 text file in a session's directory, up to 1 MB, read
                    // and written as it is. A save names the file as it was read
                    // (its stamp), so a file changed since (by the agent, say)
                    // is not overwritten unless the page says so.
                    var tsession = q["session"] ?? "";
                    var tpath = q["path"] ?? "";
                    var ts = manager.Get(tsession);
                    if (ts == null)
                    {
                        await Text(res, 404, "session not found").ConfigureAwait(false);
                        return;
                    }
                    var tfull = System.IO.Path.IsPathRooted(tpath)
                        ? System.IO.Path.GetFullPath(tpath)
                        : System.IO.Path.GetFullPath(System.IO.Path.Combine(ts.Cwd, tpath));
                    if (!File.Exists(tfull))
                    {
                        await Text(res, 404, "This file is no longer there.").ConfigureAwait(false);
                        return;
                    }
                    var tinfo = new FileInfo(tfull);
                    if (m == "PUT")
                    {
                        var ms = new MemoryStream();
                        var buf = new byte[65536];
                        int n;
                        while ((n = await req.InputStream.ReadAsync(buf.AsMemory(), CancellationToken.None).ConfigureAwait(false)) > 0)
                        {
                            ms.Write(buf, 0, n);
                            if (ms.Length > TextEditMax + 1) break;
                        }
                        var data = ms.ToArray();
                        if (data.Length > TextEditMax)
                        {
                            await Text(res, 413, "Too large to save here (over 1 MB).").ConfigureAwait(false);
                            return;
                        }
                        if (!Previews.LooksText(data, true))
                        {
                            await Text(res, 415, "Not UTF-8 text.").ConfigureAwait(false);
                            return;
                        }
                        tinfo.Refresh();
                        if (!tinfo.Exists)
                        {
                            await Text(res, 404, "This file is no longer there.").ConfigureAwait(false);
                            return;
                        }
                        var tstamp = tinfo.Length + ":" + tinfo.LastWriteTimeUtc.Ticks;
                        var given = q["stamp"] ?? "";
                        if (given.Length > 0 && given != tstamp)
                        {
                            await SendJson(res, 409, new JsonObject { ["error"] = "changed", ["stamp"] = tstamp }).ConfigureAwait(false);
                            return;
                        }
                        try
                        {
                            // In place: its permissions, owner and links stay.
                            using (var fs = new FileStream(tfull, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                            {
                                fs.SetLength(0);
                                fs.Write(data, 0, data.Length);
                            }
                        }
                        catch (UnauthorizedAccessException)
                        {
                            await Text(res, 403, "This file is read-only.").ConfigureAwait(false);
                            return;
                        }
                        catch (Exception ex)
                        {
                            await Text(res, 500, "Couldn't save: " + ex.Message).ConfigureAwait(false);
                            return;
                        }
                        tinfo.Refresh();
                        await SendJson(res, 200, new JsonObject { ["stamp"] = tinfo.Length + ":" + tinfo.LastWriteTimeUtc.Ticks }).ConfigureAwait(false);
                        return;
                    }
                    try
                    {
                        var bytes = File.ReadAllBytes(tfull);
                        if (bytes.Length > TextEditMax)
                        {
                            await Text(res, 413, "Too large to edit here (over 1 MB).").ConfigureAwait(false);
                            return;
                        }
                        if (!Previews.LooksText(bytes, true))
                        {
                            await Text(res, 415, "Not a text file.").ConfigureAwait(false);
                            return;
                        }
                        var stamp = bytes.Length + ":" + tinfo.LastWriteTimeUtc.Ticks;
                        await SendJson(res, 200, new JsonObject
                        {
                            ["text"] = Encoding.UTF8.GetString(bytes),
                            ["stamp"] = stamp,
                        }).ConfigureAwait(false);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        await Text(res, 403, "This file can't be read.").ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        await Text(res, 403, ex.Message).ConfigureAwait(false);
                    }
                    return;
                }
            case "files":
                await SendJson(res, 200, Files(q["path"] ?? "", q["session"] ?? "")).ConfigureAwait(false);
                return;
            case "resolve":
                // Where a link in a reply points: the file's folder and name,
                // so the panel can show it in place.
                {
                    var target = ResolvePath(q["session"] ?? "", q["path"] ?? "");
                    await SendJson(res, 200, new JsonObject { ["path"] = target }).ConfigureAwait(false);
                    return;
                }
            case "snippets":
                // The composer's "/s" list: this client keeps no snippets of
                // its own, so the menu is empty rather than broken.
                await SendJson(res, 200, new JsonArray()).ConfigureAwait(false);
                return;
            case "folders/sessions":
                // Archive or delete every session under a folder: the page
                // asks which ones a folder holds before it confirms.
                {
                    var fbody = await Read(req).ConfigureAwait(false);
                    try
                    {
                        await SendJson(res, 200, FolderSessions(
                            Json.Str(fbody["path"]), Json.Str(fbody["op"]), Json.Bool(fbody["dryRun"]))).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        await Text(res, 400, ex.Message).ConfigureAwait(false);
                    }
                    return;
                }
            case "update":
            case "updates":
                // Whether a newer build exists: this client does not check.
                await SendJson(res, 200, new JsonObject { ["available"] = false, ["version"] = About.Version }).ConfigureAwait(false);
                return;
            case "uploads/files" when m == "POST":
                // A file dropped on the composer: kept as an upload the reply
                // can name, like an image.
                await UploadFile(req, res).ConfigureAwait(false);
                return;
        }
        if (parts.Length >= 2 && parts[0] == "sessions")
        {
            var id = Uri.UnescapeDataString(parts[1]);
            var action = parts.Length > 2 ? parts[2] : "";
            switch (action)
            {
                case "telemetry" when m == "GET":
                    await SendJson(res, 200, Telemetry(id)).ConfigureAwait(false);
                    return;
                case "preview-tabs" when m == "GET":
                    await SendJson(res, 200, PreviewTabsStore.Of(manager, terminals, id)).ConfigureAwait(false);
                    return;
                case "preview-tabs" when m == "PUT":
                    {
                        var tb = await Read(req).ConfigureAwait(false);
                        var (tabs, terr) = PreviewTabsStore.Set(manager, terminals, id, tb);
                        if (terr != null)
                        {
                            await Text(res, 400, terr).ConfigureAwait(false);
                            return;
                        }
                        await SendJson(res, 200, tabs!).ConfigureAwait(false);
                        return;
                    }
                case "options" when m == "PATCH":
                    await SendJson(res, 200, Telemetry(id, Options.From(await Read(req).ConfigureAwait(false)))).ConfigureAwait(false);
                    return;
                case "send" when m == "POST":
                    {
                        var body = await Read(req).ConfigureAwait(false);
                        var sendText = Json.Str(body["text"]);
                        var sendPics = ImageIds(body["images"]);
                        if (sendText.Trim().Length == 0 && sendPics.Count == 0)
                        {
                            await Text(res, 400, "a message is empty").ConfigureAwait(false);
                            return;
                        }
                        var result = await manager.Send(id, sendText, sendPics, Json.Bool(body["queue"]), Json.Bool(body["steer"]), Json.Bool(body["now"])).ConfigureAwait(false);
                        await SendJson(res, 200, new JsonObject { ["ok"] = true, ["steered"] = result.Steered, ["queued"] = result.Queued, ["sent"] = result.Sent, ["reason"] = result.Reason }).ConfigureAwait(false);
                        return;
                    }
                case "interrupt" when m == "POST":
                    manager.Interrupt(id);
                    await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
                    return;
                case "sleep" when m == "POST":
                    manager.Sleep(id);
                    await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
                    return;
                case "stop" when m == "POST":
                    manager.Stop(id);
                    await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
                    return;
                case "resume" when m == "POST":
                    await manager.Start(id).ConfigureAwait(false);
                    await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
                    return;
                case "reply" when m == "POST":
                    var r = await Read(req).ConfigureAwait(false);
                    manager.Reply(id, Json.Str(r["id"]), Json.Str(r["decision"]), Json.Str(r["message"]), r["answers"], Json.Str(r["mode"]));
                    await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
                    return;
                case "queue-resume" when m == "POST":
                    await manager.ResumeQueue(id).ConfigureAwait(false);
                    await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
                    return;
                case "plan-dismiss" when m == "POST":
                    manager.DismissPlan(id);
                    await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
                    return;
                case "live" when m == "GET":
                    // Approvals and the running turn's start: this client keeps
                    // them in the event stream only, so nothing is pending here.
                    await SendJson(res, 200, new JsonObject { ["pending"] = new JsonArray() }).ConfigureAwait(false);
                    return;
                case "archive" when m == "POST":
                    try
                    {
                        manager.Archive(id, true);
                        await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        await Text(res, 400, ex.Message).ConfigureAwait(false);
                    }
                    return;
                case "unarchive" when m == "POST":
                    try
                    {
                        manager.Archive(id, false);
                        await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        await Text(res, 400, ex.Message).ConfigureAwait(false);
                    }
                    return;
                case "delete" when m == "POST":
                    try
                    {
                        manager.Delete(id);
                        await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        await Text(res, 400, ex.Message).ConfigureAwait(false);
                    }
                    return;
                case "commands" when m == "GET":
                    await SendJson(res, 200, new JsonObject { ["commands"] = WorkbenchCommands(), ["skills"] = new JsonArray() }).ConfigureAwait(false);
                    return;
                case "side-chats" when m == "GET":
                    await SendJson(res, 200, new JsonArray([.. SideChats.List(manager, id).Select(x => (JsonNode)x)])).ConfigureAwait(false);
                    return;
                case "side-chats" when m == "POST":
                    {
                        var (chat, error) = SideChats.Open(manager, id);
                        if (error != null)
                        {
                            await Text(res, 400, error).ConfigureAwait(false);
                            return;
                        }
                        await SendJson(res, 200, chat!).ConfigureAwait(false);
                        return;
                    }
                case "terminals" when m == "GET":
                    // The shells already open in this session's folder, so a
                    // panel that reconnects finds them instead of none.
                    await SendJson(res, 200, new JsonArray([.. terminals.List(manager.Get(id)?.Cwd ?? "").Select(t => JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(t))!)])).ConfigureAwait(false);
                    return;
                case "preview-tabs" when m == "GET":
                    await SendJson(res, 200, PreviewTabs(id)).ConfigureAwait(false);
                    return;
                case "preview-tabs" when m == "PUT":
                    {
                        // The tabs a session's panel shows: kept as they are, so
                        // a terminal or a file stays open across a reload.
                        var tb = await Read(req).ConfigureAwait(false);
                        manager.Store.Set("preview-tabs." + id, tb.ToJsonString());
                        await SendJson(res, 200, PreviewTabs(id)).ConfigureAwait(false);
                        return;
                    }
                case "rename" when m == "POST":
                    {
                        var rn = await Read(req).ConfigureAwait(false);
                        var title = Json.Str(rn["title"]).Trim();
                        manager.Store.Set("title." + id, title);
                        await SendJson(res, 200, new JsonObject { ["native"] = false }).ConfigureAwait(false);
                        return;
                    }
                case "send-now" when m == "POST":
                    {
                        // Send ahead of the queue: the same send, told to go now.
                        var sn = await Read(req).ConfigureAwait(false);
                        var snText = Json.Str(sn["text"]);
                        var snPics = ImageIds(sn["images"]);
                        if (snText.Trim().Length == 0 && snPics.Count == 0)
                        {
                            await Text(res, 400, "a message is empty").ConfigureAwait(false);
                            return;
                        }
                        var nowResult = await manager.Send(id, snText, snPics, false, Json.Bool(sn["steer"]), true).ConfigureAwait(false);
                        await SendJson(res, 200, new JsonObject { ["ok"] = true, ["sent"] = nowResult.Sent, ["queued"] = nowResult.Queued, ["steered"] = nowResult.Steered, ["reason"] = nowResult.Reason }).ConfigureAwait(false);
                        return;
                    }
                case "to-background" when m == "POST":
                    // Letting a turn run without the page watching: this client
                    // keeps every turn running already, so there is nothing to move.
                    await Read(req).ConfigureAwait(false);
                    await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
                    return;
                case "background-output" when m == "GET":
                    await SendJson(res, 200, new JsonObject { ["lines"] = new JsonArray(), ["done"] = true }).ConfigureAwait(false);
                    return;
                case "background-stop" when m == "POST":
                    manager.Interrupt(id);
                    await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
                    return;
                case "reveal" when m == "POST":
                    {
                        // Show a file in the file manager on this computer.
                        var rv = await Read(req).ConfigureAwait(false);
                        var target = Json.Str(rv["path"]);
                        var ok = Reveal(target);
                        await SendJson(res, ok ? 200 : 400, new JsonObject { ["ok"] = ok }).ConfigureAwait(false);
                        return;
                    }
                case "terminals" when m == "POST":
                    {
                        var t = terminals.Create(manager.Get(id)?.Cwd ?? "");
                        await SendJson(res, 200, new JsonObject { ["id"] = t.Id, ["title"] = t.Title }).ConfigureAwait(false);
                        return;
                    }
            }
            if (parts.Length > 3 && parts[2] == "queue" && m == "DELETE")
            {
                manager.RemoveQueued(id, parts[3]);
                await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
                return;
            }
        }
        if (parts.Length >= 2 && parts[0] == "previews")
        {
            var pid = Uri.UnescapeDataString(parts[1]);
            if (parts.Length >= 3 && parts[2] == "authorize" && m == "POST")
            {
                await Read(req).ConfigureAwait(false);
                var (preview, grant, perr) = Previews.Authorize(pid, manager.Store);
                if (perr != null)
                {
                    await Text(res, 404, perr).ConfigureAwait(false);
                    return;
                }
                await SendJson(res, 200, new JsonObject { ["preview"] = Previews.Response(preview!), ["grant"] = grant }).ConfigureAwait(false);
                return;
            }
            if (parts.Length == 2 && m == "DELETE")
            {
                var derr = Previews.Remove(pid, manager.Store);
                if (derr != null)
                {
                    await Text(res, 404, derr).ConfigureAwait(false);
                    return;
                }
                await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
                return;
            }
        }
        if (parts.Length >= 2 && parts[0] == "uploads" && m == "GET")
        {
            await Upload(parts[1], res).ConfigureAwait(false);
            return;
        }
        if (parts.Length >= 2 && parts[0] == "terminals")
        {
            var tid = Uri.UnescapeDataString(parts[1]);
            var action = parts.Length > 2 ? parts[2] : "";
            switch (action)
            {
                case "" when m == "GET":
                    {
                        var t = terminals.Find(tid);
                        if (t == null)
                        {
                            await Text(res, 404, "no such terminal").ConfigureAwait(false);
                            return;
                        }
                        await SendJson(res, 200, new JsonObject
                        {
                            ["id"] = t.Id,
                            ["title"] = t.Title,
                            ["running"] = !t.Exited,
                            ["code"] = t.Exited ? t.Code : null,
                            ["pty"] = t.Pty != null,
                            ["cols"] = t.Cols,
                            ["rows"] = t.Rows,
                            ["output"] = terminals.History(tid),
                        }).ConfigureAwait(false);
                        return;
                    }
                case "" when m == "DELETE":
                    terminals.Remove(tid);
                    await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
                    return;
                case "resize" when m == "POST":
                    {
                        // The tab's new size reaches the shell, so a full-screen
                        // program redraws to fit.
                        var rs = await Read(req).ConfigureAwait(false);
                        var cols = (int)Json.Num(rs["cols"]);
                        var rows = (int)Json.Num(rs["rows"]);
                        var ok = terminals.Resize(tid, cols > 0 ? cols : 120, rows > 0 ? rows : 30);
                        await SendJson(res, 200, new JsonObject { ["ok"] = ok }).ConfigureAwait(false);
                        return;
                    }
                case "input" when m == "POST":
                    {
                        var ib = await Read(req).ConfigureAwait(false);
                        var ok = terminals.Write(tid, Json.Str(ib["text"]));
                        await SendJson(res, ok ? 200 : 404, new JsonObject { ["ok"] = ok }).ConfigureAwait(false);
                        return;
                    }
                case "socket":
                    await TerminalSocket(ctx, tid).ConfigureAwait(false);
                    return;
            }
        }
        if (parts.Length >= 2 && parts[0] == "messages" && m == "GET")
        {
            // One message's full record: the transcript already carries it.
            await SendJson(res, 200, new JsonObject { ["id"] = parts[1], ["found"] = false }).ConfigureAwait(false);
            return;
        }
        if (parts.Length >= 2 && parts[0] == "side-chats")
        {
            await SideChatsApi(req, res, parts, m).ConfigureAwait(false);
            return;
        }
        await Text(res, 404, "not found").ConfigureAwait(false);
    }

    private static List<string> ImageIds(JsonNode? v) => v is JsonArray a ? [.. a.Select(x => Json.Str(x))] : [];

    // Workspaces is the folders sessions were started in, newest first, as a
    // plain list of paths: the page reads it as string[]
    // (App.tsx: api<string[]>("workspaces")), then splits each one to show the
    // project's last segment. An array of objects here is read as strings and
    // taken the sidebar down on its first split.
    private JsonArray Workspaces()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new JsonArray();
        foreach (var s in catalog.List())
        {
            if (s.Cwd.Length == 0 || !seen.Add(s.Cwd))
            {
                continue;
            }
            list.Add(s.Cwd);
        }
        return list;
    }

    // ListSessions is the session index: the CLIs' records, with this client's
    // own saved rows merged in by id, so a session it made that no CLI wrote
    // yet is still there (server.go's /api/sessions).
    //
    // The page polls this list: it names the list it last had (its token) and
    // gets only the rows that changed since, and the ids that went
    // (sessionlist.go). A page whose token is unknown (first load, a restart,
    // or one too old) gets the whole list. The last few lists are remembered
    // as row strings only.
    private readonly List<(string Token, Dictionary<string, string> Rows)> listSnapshots = new();
    private readonly object listMu = new();

    private static string Fnv1a(string s)
    {
        ulong h = 14695981039346656037UL;
        foreach (var b in Encoding.UTF8.GetBytes(s))
        {
            h ^= b;
            h *= 1099511628211UL;
        }
        return h.ToString("x");
    }

    private JsonObject SessionsDelta(string since)
    {
        var map = new Dictionary<string, Session>(StringComparer.Ordinal);
        foreach (var s in catalog.List())
        {
            if (SideChats.IsSide(manager.Store, s.ID))
            {
                continue;
            }
            map[s.ID] = s;
        }
        foreach (var saved in manager.Saved())
        {
            // A side chat is a session of its own but never a sidebar entry:
            // it is reached through its parent's side panel.
            if (SideChats.IsSide(manager.Store, saved.ID))
            {
                continue;
            }
            if (map.TryGetValue(saved.ID, out var live))
            {
                // The client's row has the status the page needs; the
                // catalog's has the title the CLI wrote, and whether the CLI
                // archived it (Codex keeps that in its own database, so its
                // answer wins over the row saved here).
                saved.Title = live.Title.Length > 0 ? live.Title : saved.Title;
                if (saved.Cwd.Length == 0)
                {
                    saved.Cwd = live.Cwd;
                }
                if (live.Archived || saved.Agent == "codex")
                {
                    saved.Archived = live.Archived;
                }
            }
            map[saved.ID] = saved;
        }
        var ordered = map.Values.OrderByDescending(s => s.Updated, StringComparer.Ordinal).ToList();
        var rows = new Dictionary<string, string>(StringComparer.Ordinal);
        var raws = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var s in ordered)
        {
            var j = s.ToJson();
            raws[s.ID] = j;
            rows[s.ID] = Json.Dump(j);
        }
        var ids = rows.Keys.ToList();
        ids.Sort(StringComparer.Ordinal);
        var sb = new StringBuilder();
        foreach (var id in ids)
        {
            sb.Append(id).Append('\n').Append(rows[id]).Append('\n');
        }
        var token = Fnv1a(sb.ToString());

        Dictionary<string, string>? old = null;
        lock (listMu)
        {
            foreach (var snap in listSnapshots)
            {
                if (snap.Token == since)
                {
                    old = snap.Rows;
                    break;
                }
            }
            listSnapshots.RemoveAll(x => x.Token == token);
            listSnapshots.Add((token, rows));
            while (listSnapshots.Count > 8)
            {
                listSnapshots.RemoveAt(0);
            }
        }

        var changed = new JsonArray();
        if (old == null)
        {
            foreach (var s in ordered)
            {
                changed.Add(raws[s.ID].DeepClone());
            }
            return new JsonObject
            {
                ["token"] = token,
                ["count"] = rows.Count,
                ["full"] = true,
                ["changed"] = changed,
            };
        }
        foreach (var s in ordered)
        {
            if (!old.TryGetValue(s.ID, out var was) || was != rows[s.ID])
            {
                changed.Add(raws[s.ID].DeepClone());
            }
        }
        var removed = new JsonArray();
        foreach (var id in old.Keys.OrderBy(x => x, StringComparer.Ordinal))
        {
            if (!rows.ContainsKey(id))
            {
                removed.Add(id);
            }
        }
        return new JsonObject
        {
            ["token"] = token,
            ["count"] = rows.Count,
            ["changed"] = changed,
            ["removed"] = removed,
        };
    }

    private async Task CreateSession(HttpListenerRequest req, HttpListenerResponse res)
    {
        var body = await Read(req).ConfigureAwait(false);
        var initial = Json.Str(body["initialMessage"]);
        var images = ImageIds(body["images"]);
        if (initial.Trim().Length == 0 && (images == null || images.Count == 0))
        {
            await Text(res, 400, "first message is required").ConfigureAwait(false);
            return;
        }
        var s = manager.Create(Json.Str(body["agent"]), Json.Str(body["cwd"]), Json.Str(body["title"]), initial, Options.From(body["options"] as JsonObject));
        // The page opens the session at its token id, and follows it to the
        // native identity when the CLI names it.
        if (initial.Trim().Length > 0 || images is { Count: > 0 })
        {
            _ = manager.Send(s.ID, initial, images, false, false);
        }
        await SendJson(res, 200, s.ToJson()).ConfigureAwait(false);
    }

    private JsonObject History(string id, string limit, string before)
    {
        var n = int.TryParse(limit, out var l) && l > 0 && l <= 500 ? l : 200;
        var page = catalog.History(id, n, before);
        var events = new JsonArray();
        foreach (var e in page.Events)
        {
            events.Add(e);
        }
        return new JsonObject { ["events"] = events, ["hasMore"] = page.HasMore, ["next"] = page.Next };
    }

    private JsonObject Telemetry(string id, Options? set = null)
    {
        var options = set == null ? manager.OptionsOf(id) : manager.SetOptions(id, set);
        return new JsonObject
        {
            ["options"] = options.ToJson(),
            ["effective"] = options.ToJson(),
            ["pending"] = false,
        };
    }

    private static async Task UploadImage(HttpListenerRequest req, HttpListenerResponse res)
    {
        if (req.ContentLength64 > 8 * 1024 * 1024)
        {
            await Text(res, 413, "an image can be at most 5 MB").ConfigureAwait(false);
            return;
        }
        using var ms = new MemoryStream();
        await req.InputStream.CopyToAsync(ms).ConfigureAwait(false);
        try
        {
            var up = Uploaded.Save(ms.ToArray());
            await SendJson(res, 200, new JsonObject { ["id"] = up.ID, ["mime"] = up.Mime }).ConfigureAwait(false);
        }
        catch (ArgumentException ex)
        {
            await Text(res, 415, ex.Message).ConfigureAwait(false);
        }
    }

    private static async Task Upload(string id, HttpListenerResponse res)
    {
        var up = Uploaded.Load(id);
        if (up == null)
        {
            await Text(res, 404, "not found").ConfigureAwait(false);
            return;
        }
        await Bytes(res, up.Mime, File.ReadAllBytes(up.Path)).ConfigureAwait(false);
    }

    // Media serves an image a session wrote, from the path the reply names:
    // only what sniffs as a raster image, never SVG or HTML (server.go media).
    private static async Task Media(HttpListenerRequest req, HttpListenerResponse res, string path)
    {
        if (path.Length == 0 || !File.Exists(path))
        {
            await Text(res, 404, "not found").ConfigureAwait(false);
            return;
        }
        var data = File.ReadAllBytes(path);
        var mime = Uploaded.Sniff(data);
        if (mime.Length == 0)
        {
            await Text(res, 415, "not a supported image").ConfigureAwait(false);
            return;
        }
        res.Headers["Content-Security-Policy"] = "sandbox; default-src 'none'";
        await Bytes(res, mime, data).ConfigureAwait(false);
    }

    // WikiView is the whole shared wiki in one answer: the page works out
    // titles, links, backlinks, groups and the graph from it (wiki.go). It
    // only reads; an unchanged wiki costs a 304.
    // RoutinesApi serves /api/routines[/{id}[/runs|/run|/approve|/dismiss|/seen]]
    // (routine.go's routinesAPI). A routine is a scheduled message or command;
    // the scheduler in RoutineScheduler carries it out.
    private async Task RoutinesApi(HttpListenerRequest req, HttpListenerResponse res, string rest, string m)
    {
        var parts = rest.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var id = parts.Length > 0 ? Uri.UnescapeDataString(parts[0]) : "";
        var action = parts.Length > 1 ? parts[1] : "";
        var runId = parts.Length > 2 ? parts[2] : "";

        if (id.Length == 0 && m == "GET")
        {
            await SendJson(res, 200, new JsonArray([.. routines.List().Select(r => (JsonNode)r.ToJson())])).ConfigureAwait(false);
            return;
        }
        if (id.Length == 0 && m == "POST")
        {
            var body = await Read(req).ConfigureAwait(false);
            var v = Routine.FromJson(body);
            v.ID = "";
            v.CreatedBy = "page";
            var saved = routines.Save(v, out var problem);
            if (problem != null)
            {
                await Text(res, 400, problem).ConfigureAwait(false);
                return;
            }
            await SendJson(res, 200, saved.ToJson()).ConfigureAwait(false);
            return;
        }
        if (parts.Length == 1 && m == "PUT")
        {
            var body = await Read(req).ConfigureAwait(false);
            var v = Routine.FromJson(body);
            v.ID = id;
            var saved = routines.Save(v, out var problem);
            if (problem != null)
            {
                await Text(res, 400, problem).ConfigureAwait(false);
                return;
            }
            await SendJson(res, 200, saved.ToJson()).ConfigureAwait(false);
            return;
        }
        if (parts.Length == 1 && m == "PATCH")
        {
            var body = await Read(req).ConfigureAwait(false);
            if (body["enabled"] == null)
            {
                await Text(res, 400, "send {enabled}").ConfigureAwait(false);
                return;
            }
            var on = Json.Bool(body["enabled"]);
            var saved = routines.SetEnabled(id, on, out var problem);
            if (problem != null)
            {
                await Text(res, 400, problem).ConfigureAwait(false);
                return;
            }
            await SendJson(res, 200, saved!.ToJson()).ConfigureAwait(false);
            return;
        }
        if (parts.Length == 1 && m == "DELETE")
        {
            if (!routines.Delete(id))
            {
                await Text(res, 404, "no such routine: " + id).ConfigureAwait(false);
                return;
            }
            await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
            return;
        }
        if (parts.Length == 2 && action == "runs" && m == "GET")
        {
            var runs = routines.Runs(id);
            await SendJson(res, 200, new JsonArray([.. runs.Select(r => (JsonNode)r.ToJson())])).ConfigureAwait(false);
            return;
        }
        if (parts.Length == 2 && action == "run" && m == "POST")
        {
            var run = routines.RunNow(id, out var problem);
            if (problem != null)
            {
                await Text(res, 400, problem).ConfigureAwait(false);
                return;
            }
            await SendJson(res, 200, run.ToJson()).ConfigureAwait(false);
            return;
        }
        if (parts.Length == 2 && action == "seen" && m == "POST")
        {
            routines.SeeReports(id);
            await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
            return;
        }
        if (parts.Length == 2 && action == "preview" && m == "GET")
        {
            var file = System.Web.HttpUtility.ParseQueryString(req.Url?.Query ?? "")["file"] ?? "";
            var (text, perr) = routines.Preview(id, file);
            if (perr != null)
            {
                await Text(res, 400, perr).ConfigureAwait(false);
                return;
            }
            await SendJson(res, 200, new JsonObject { ["text"] = text ?? "" }).ConfigureAwait(false);
            return;
        }
        // Every waiting run of the routine at once (routine.go's
        // ApproveWaiting): approved, they become one hand-off; dismissed,
        // nothing is sent.
        if (parts.Length == 2 && (action == "approve" || action == "dismiss") && m == "POST")
        {
            var (decided, derr) = routines.ApproveWaiting(id, action == "approve");
            if (derr != null)
            {
                await Text(res, 400, derr).ConfigureAwait(false);
                return;
            }
            await SendJson(res, 200, decided!.ToJson()).ConfigureAwait(false);
            return;
        }
        // One run: approve hands its output to the routine's message; dismiss
        // ends it without sending (a held run is dismissed too).
        if (parts.Length == 4 && action == "runs" && m == "POST")
        {
            var sub = parts[3];
            if (sub == "start")
            {
                var (heldRun, herr) = routines.StartHeld(id, runId);
                if (herr != null)
                {
                    await Text(res, 400, herr).ConfigureAwait(false);
                    return;
                }
                await SendJson(res, 200, heldRun!.ToJson()).ConfigureAwait(false);
                return;
            }
            if (sub == "approve" || sub == "dismiss")
            {
                var (decided, aerr) = routines.ApproveRun(id, runId, sub == "approve");
                if (aerr != null)
                {
                    await Text(res, 400, aerr).ConfigureAwait(false);
                    return;
                }
                await SendJson(res, 200, decided!.ToJson()).ConfigureAwait(false);
                return;
            }
        }
        await Text(res, 404, "not found").ConfigureAwait(false);
    }


    // SideChatsApi serves /api/side-chats/{id}[/history|/live|/events|/send|
    // /interrupt|/reply|/close] (side.go's sideAPI). A side chat is a session
    // of its own; the list and creation live under the parent's route.
    private async Task SideChatsApi(HttpListenerRequest req, HttpListenerResponse res, string[] parts, string m)
    {
        var id = Uri.UnescapeDataString(parts[1]);
        var action = parts.Length > 2 ? parts[2] : "";
        var q = System.Web.HttpUtility.ParseQueryString(req.Url?.Query ?? "");
        if (action.Length == 0 && m == "GET")
        {
            var sc = SideChats.View(manager, id);
            if (sc == null)
            {
                await Text(res, 404, "no such side chat: " + id).ConfigureAwait(false);
                return;
            }
            await SendJson(res, 200, sc).ConfigureAwait(false);
            return;
        }
        if (action == "history" && m == "GET")
        {
            var before = long.TryParse(q["before"], out var b) && b > 0 ? b : 0;
            var events = manager.Store.EventsFor(id, before, 200);
            var cursor = events.Count == 200 ? events[0].Seq : 0;
            await SendJson(res, 200, new JsonObject
            {
                ["events"] = new JsonArray([.. events.Select(e => (JsonNode)e.ToJson())]),
                ["before"] = cursor,
                ["hasMore"] = cursor != 0,
            }).ConfigureAwait(false);
            return;
        }
        if (action == "live" && m == "GET")
        {
            var sc = SideChats.View(manager, id);
            if (sc == null)
            {
                await Text(res, 404, "no such side chat: " + id).ConfigureAwait(false);
                return;
            }
            await SendJson(res, 200, new JsonObject
            {
                ["side"] = sc,
                ["pending"] = SideChats.Pending(manager, id),
            }).ConfigureAwait(false);
            return;
        }
        if (action == "events" && m == "GET")
        {
            await SideEvents(req, res, id).ConfigureAwait(false);
            return;
        }
        if (action == "send" && m == "POST")
        {
            var body = await Read(req).ConfigureAwait(false);
            var (ok, error) = await SideChats.Send(manager, id, Json.Str(body["text"]), Json.Str(body["requestId"])).ConfigureAwait(false);
            if (!ok)
            {
                await Text(res, 400, error ?? "the side chat did not take it").ConfigureAwait(false);
                return;
            }
            await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
            return;
        }
        if (action == "interrupt" && m == "POST")
        {
            try
            {
                manager.Interrupt(id);
                await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await SendJson(res, 200, new JsonObject { ["ok"] = false, ["error"] = ex.Message }).ConfigureAwait(false);
            }
            return;
        }
        if (action == "reply" && m == "POST")
        {
            var body = await Read(req).ConfigureAwait(false);
            try
            {
                manager.Reply(id, Json.Str(body["id"]), Json.Str(body["decision"]), Json.Str(body["message"]), body["answers"], Json.Str(body["mode"]));
                await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await SendJson(res, 200, new JsonObject { ["ok"] = false, ["error"] = ex.Message }).ConfigureAwait(false);
            }
            return;
        }
        if (action == "close" && m == "POST")
        {
            var body = await Read(req).ConfigureAwait(false);
            if (!SideChats.Close(manager, id, Json.Bool(body["confirmed"])))
            {
                await Text(res, 404, "no such side chat: " + id).ConfigureAwait(false);
                return;
            }
            await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
            return;
        }
        await Text(res, 404, "not found").ConfigureAwait(false);
    }

    // SideEvents is the side chat's own stream: its events, and the SideChat
    // status as a named "status" event whenever it changes (side.go's
    // sideStream). The main page's stream leaves side events out.
    private async Task SideEvents(HttpListenerRequest req, HttpListenerResponse res, string id)
    {
        var q = System.Web.HttpUtility.ParseQueryString(req.Url?.Query ?? "");
        var cursor = long.TryParse(q["after"], out var a) && a > 0 ? a : 0;
        res.StatusCode = 200;
        res.ContentType = "text/event-stream";
        res.Headers["Cache-Control"] = "no-cache";
        res.SendChunked = true;
        var outStream = res.OutputStream;
        async Task Send(string frame)
        {
            var bytes = Encoding.UTF8.GetBytes(frame);
            await outStream.WriteAsync(bytes).ConfigureAwait(false);
            await outStream.FlushAsync().ConfigureAwait(false);
        }
        var lastStatus = "";
        var lastPing = DateTime.UtcNow;
        try
        {
            while (listener.IsListening)
            {
                var events = manager.Store.EventsAfter(cursor, 100);
                foreach (var e in events)
                {
                    cursor = e.Seq;
                    if (e.Session != id) continue;
                    await Send($"id: {e.Seq}\ndata: {Json.Dump(e.ToJson())}\n\n").ConfigureAwait(false);
                }
                var sc = SideChats.View(manager, id);
                var status = sc != null ? Json.Dump(sc) : "";
                if (status.Length > 0 && status != lastStatus)
                {
                    lastStatus = status;
                    await Send($"event: status\ndata: {status}\n\n").ConfigureAwait(false);
                    if (Json.Str(sc!["status"]) is "closed" or "interrupted")
                    {
                        break;
                    }
                }
                if (DateTime.UtcNow - lastPing > TimeSpan.FromSeconds(15))
                {
                    lastPing = DateTime.UtcNow;
                    await Send("event: ping\ndata: {}\n\n").ConfigureAwait(false);
                }
                await Task.Delay(250).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // The page closed its side of the stream.
        }
    }


    private static async Task WikiView(HttpListenerRequest req, HttpListenerResponse res)
    {
        var root = Wiki.Root(out var problem);
        if (root == null)
        {
            if (problem != null)
            {
                await Text(res, problem.StartsWith("Set up", StringComparison.Ordinal) ? 404 : 403, problem).ConfigureAwait(false);
            }
            else
            {
                await SendJson(res, 200, new JsonObject { ["root"] = "", ["pages"] = new JsonArray() }).ConfigureAwait(false);
            }
            return;
        }
        var tag = Wiki.Tag(root);
        res.Headers["Cache-Control"] = "private, no-cache";
        res.Headers["ETag"] = tag;
        if (string.Equals(req.Headers["If-None-Match"], tag, StringComparison.Ordinal))
        {
            res.StatusCode = 304;
            res.ContentLength64 = 0;
            return;
        }
        var wiki = Wiki.Read(root);
        var body = new JsonObject { ["root"] = root, ["pages"] = wiki.Pages };
        if (wiki.Truncated)
        {
            body["truncated"] = true;
        }
        await SendJson(res, 200, body).ConfigureAwait(false);
    }

    // WikiMedia serves one of the wiki's images or videos, by a path relative
    // to the wiki, with the same sandboxing /api/media gives a session's.
    private static async Task WikiMedia(HttpListenerRequest req, HttpListenerResponse res, string path)
    {
        var root = Wiki.Root(out var problem);
        if (root == null)
        {
            await Text(res, problem != null ? 404 : 404, problem ?? "no wiki").ConfigureAwait(false);
            return;
        }
        var mime = Wiki.Mime(path);
        if (mime.Length == 0)
        {
            await Text(res, 415, "unsupported media type").ConfigureAwait(false);
            return;
        }
        var full = Wiki.Resolve(root, path, out _);
        if (full == null)
        {
            await Text(res, 404, "not found").ConfigureAwait(false);
            return;
        }
        byte[] data;
        try
        {
            data = File.ReadAllBytes(full);
        }
        catch (Exception)
        {
            await Text(res, 404, "not found").ConfigureAwait(false);
            return;
        }
        // The bytes must still be an image: a .png that is HTML is refused.
        if (mime.StartsWith("image/", StringComparison.Ordinal) && mime != "image/svg+xml")
        {
            if (Uploaded.Sniff(data).Length == 0)
            {
                await Text(res, 415, "not a supported image").ConfigureAwait(false);
                return;
            }
            mime = Uploaded.Sniff(data);
        }
        res.Headers["Content-Security-Policy"] = "sandbox; default-src 'none'";
        res.Headers["Cache-Control"] = "private, no-cache";
        await Bytes(res, mime, data).ConfigureAwait(false);
    }

    private static async Task Bytes(HttpListenerResponse res, string mime, byte[] data)
    {
        res.StatusCode = 200;
        res.ContentType = mime;
        res.ContentLength64 = data.Length;
        await res.OutputStream.WriteAsync(data).ConfigureAwait(false);
    }

    // Dirs lists a folder for the new-session browser: inside the user's home
    // only, which is what a person can browse there (dirs.go). The page expects
    // path, parent, home and entries[{name,path,git,hidden}] with "/" separators.
    private static JsonObject Dirs(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var p = (path ?? "").Trim();
        if (p == "~" || p.StartsWith("~/", StringComparison.Ordinal) || p.StartsWith("~\\", StringComparison.Ordinal))
        {
            p = home + p[1..];
        }
        if (p.Length == 0)
        {
            p = home;
        }
        if (!Path.IsPathRooted(p))
        {
            throw new InvalidOperationException("path must be absolute");
        }
        var dir = Path.GetFullPath(p);
        var inside = dir.Equals(home, StringComparison.OrdinalIgnoreCase)
            || dir.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        if (!inside)
        {
            throw new InvalidOperationException("folder browsing is limited to the home directory");
        }
        if (!Directory.Exists(dir))
        {
            throw new InvalidOperationException("folder not found");
        }
        var slash = (string s) => s.Replace('\\', '/');
        var list = new JsonArray();
        var entries = Directory.EnumerateDirectories(dir)
            .Select(d => new DirectoryInfo(d))
            .Where(i => true)
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .Take(500);
        foreach (var info in entries)
        {
            var hidden = info.Name.StartsWith('.')
                || info.Attributes.HasFlag(FileAttributes.Hidden);
            var git = Directory.Exists(Path.Combine(info.FullName, ".git"));
            list.Add(new JsonObject
            {
                ["name"] = info.Name,
                ["path"] = slash(info.FullName),
                ["git"] = git,
                ["hidden"] = hidden,
            });
        }
        var result = new JsonObject
        {
            ["path"] = slash(dir),
            ["home"] = slash(home),
            ["entries"] = list,
        };
        if (!dir.Equals(home, StringComparison.OrdinalIgnoreCase))
        {
            var parent = Path.GetDirectoryName(dir);
            if (parent != null)
            {
                result["parent"] = slash(parent);
            }
        }
        return result;
    }

    // AssistantsView is what the page's list reads: the assistants' folder and
    // the assistants themselves (useAssistants).
    // AgentsViewWithLogin is Agents.View with each agent's sign-in state
    // attached while a login is under way (agents_login.go's AgentsView).
    private JsonObject AgentsViewWithLogin()
    {
        var view = Agents.View();
        foreach (var kv in view)
        {
            if (kv.Value is JsonObject o)
            {
                var st = logins.Snapshot(kv.Key);
                if (Json.Str(st["state"]) != "none") o["login"] = st;
            }
        }
        return view;
    }

    // AgentsViewOneWithLogin is Agents.One for the check endpoint, with the
    // same sign-in state.
    private JsonObject AgentsViewOneWithLogin(string id, string program, string home)
    {
        var o = Agents.One(id, program, home);
        var st = logins.Snapshot(id);
        if (Json.Str(st["state"]) != "none") o["login"] = st;
        return o;
    }


    private JsonObject AssistantsView()
    {
        var list = assistants.All();
        var root = Agents.Home("assistants");
        var lockMap = CatalogLock.Read(root);
        foreach (var a in list)
        {
            var dir = Json.Str(a["dir"]);
            if (!lockMap.TryGetValue(dir, out var e)) continue;
            var c = new JsonObject { ["url"] = e.Catalog, ["path"] = e.Path, ["commit"] = e.Commit };
            var changed = new JsonArray();
            var missing = new JsonArray();
            foreach (var rel in e.Files.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                var p = Path.Combine(root, dir, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(p)) missing.Add(rel);
                else
                {
                    try
                    {
                        if (CatalogUpdate.Digest(File.ReadAllBytes(p)) != e.Files[rel]) changed.Add(rel);
                    }
                    catch (Exception)
                    {
                        missing.Add(rel);
                    }
                }
            }
            if (changed.Count > 0) c["changed"] = changed;
            if (missing.Count > 0) c["missing"] = missing;
            if (CatalogUpdate.Pending.TryGetValue(dir, out var u)) c["update"] = u.DeepClone();
            a["catalog"] = c;
        }
        return new JsonObject
        {
            ["root"] = AssistantRoot(),
            ["assistants"] = new JsonArray([.. list.Select(a => (JsonNode)a.DeepClone())]),
        };
    }

    // AssistantSettingsView is the advisor's own settings: the page keeps a
    // language here.
    private JsonObject AssistantSettingsView() => new()
    {
        ["language"] = manager.Store.Get("assistant.settings.language") ?? "auto",
        ["root"] = AssistantRoot(),
    };

    // AssistantRoot is the folder the assistants live in; it is made when it is
    // asked for, so a first message can start a session there.
    private static string AssistantRoot()
    {
        var dir = Agents.Home("assistants");
        try
        {
            Directory.CreateDirectory(dir);
        }
        catch (Exception)
        {
            // Read-only home: the caller reports the missing folder itself.
        }
        return dir;
    }

    // AssistantRoute answers the per-assistant calls: {dir} itself (PATCH),
    // and the actions under it. True when it answered.
    private async Task<bool> AssistantRoute(HttpListenerRequest req, HttpListenerResponse res, string rest, string m)
    {
        var slash = rest.IndexOf('/');
        var dir = slash < 0 ? rest : rest[..slash];
        var action = slash < 0 ? "" : rest[(slash + 1)..];
        dir = Uri.UnescapeDataString(dir);
        if (dir.Length == 0)
        {
            return false;
        }
        switch (action)
        {
            case "" when m == "PATCH":
                {
                    var change = await Read(req).ConfigureAwait(false);
                    if (assistants.Patch(dir, change) == null)
                    {
                        await Text(res, 404, "no such assistant: " + dir).ConfigureAwait(false);
                        return true;
                    }
                    await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
                    return true;
                }
            case "" when m == "GET":
                {
                    // Reading an assistant does not make one: an unknown name
                    // is 404, not a fresh record (assistant.go's assistant(dir)).
                    var found = dir == "main" ? assistants.Ensure(dir) : assistants.All().FirstOrDefault(a => Json.Str(a["dir"]) == dir);
                    if (found == null)
                    {
                        await Text(res, 404, "no such assistant: " + dir).ConfigureAwait(false);
                        return true;
                    }
                    await SendJson(res, 200, found).ConfigureAwait(false);
                    return true;
                }
            case "options" when m == "GET":
                await SendJson(res, 200, new JsonObject { ["model"] = "", ["effort"] = "", ["mode"] = "", ["permissions"] = "" }).ConfigureAwait(false);
                return true;
            case "icon" when m == "DELETE":
                assistants.Patch(dir, new JsonObject { ["icon"] = "moss" });
                await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
                return true;
            case "icon" when m == "GET":
                // An uploaded image is not kept by this client: the drawing
                // named in the record is what the page draws, so no bytes.
                await Text(res, 404, "no uploaded icon").ConfigureAwait(false);
                return true;
            case "topic" when m == "POST":
                {
                    // A new topic for a continuous assistant now (assistant.go's
                    // NewTopic).
                    var terr = AssistantTopics.NewTopicFor(manager, manager.Store, assistants, dir);
                    if (terr != null)
                    {
                        await Text(res, 400, terr).ConfigureAwait(false);
                        return true;
                    }
                    await SendJson(res, 200, new JsonObject { ["ok"] = true }).ConfigureAwait(false);
                    return true;
                }
            case "setup" when m == "POST":
                {
                    // Setting this assistant up: it gets a record and a folder,
                    // and a session starts there when there is a first message.
                    var body = await Read(req).ConfigureAwait(false);
                    var root = Json.Str(body["root"]);
                    var a = assistants.Ensure(dir);
                    assistants.Patch(dir, new JsonObject
                    {
                        ["name"] = Json.Str(body["name"]).Length > 0 ? Json.Str(body["name"]) : Json.Str(a["name"]),
                        ["agent"] = Json.Str(body["agent"]).Length > 0 ? Json.Str(body["agent"]) : Json.Str(a["agent"]),
                        ["memory"] = Json.Str(body["memory"]).Length > 0 ? Json.Str(body["memory"]) : Json.Str(a["memory"]),
                        ["ready"] = true,
                    });
                    var folder = root.Length > 0 ? root : AssistantRoot();
                    var text = Json.Str(body["message"]);
                    if (text.Trim().Length == 0)
                    {
                        await SendJson(res, 200, new JsonObject { ["session"] = null }).ConfigureAwait(false);
                        return true;
                    }
                    var agent = Json.Str(assistants.Ensure(dir)["agent"]);
                    if (agent.Length == 0)
                    {
                        await Text(res, 400, "no agent is set for this assistant").ConfigureAwait(false);
                        return true;
                    }
                    var s = manager.Create(agent, folder, Json.Str(assistants.Ensure(dir)["name"]), text, null);
                    _ = manager.Send(s.ID, text, null, false, false);
                    await SendJson(res, 200, new JsonObject { ["session"] = s.ID }).ConfigureAwait(false);
                    return true;
                }
            case "open" when m == "POST":
                // Which session to show for an assistant: its ongoing topic, or
                // none (assistant.go's OpenAssistant).
                await SendJson(res, 200, AssistantTopics.Open(manager, manager.Store, assistants, dir)).ConfigureAwait(false);
                return true;
            case "memory" when m == "GET":
                await SendJson(res, 200, new JsonObject { ["entries"] = new JsonArray() }).ConfigureAwait(false);
                return true;
            case "memory" when m == "POST":
                {
                    // Updating the wiki from the assistant's conversation now
                    // (ingest.go's IngestNow): the new turns are written as a
                    // record under raw/sessions/ and the assistant's agent is
                    // asked to ingest it.
                    await Read(req).ConfigureAwait(false);
                    var (started, error) = await System.Threading.Tasks.Task.Run(() =>
                        AssistantIngest.IngestNow(manager, catalog, assistants, dir, "")).ConfigureAwait(false);
                    if (error != null)
                    {
                        await Text(res, 400, error).ConfigureAwait(false);
                        return true;
                    }
                    await SendJson(res, 200, new JsonObject { ["started"] = started }).ConfigureAwait(false);
                    return true;
                }
            case "message" when m == "POST":
                // A message to an assistant opens (or continues) a session in
                // its folder; this client starts a plain new session there.
                {
                    var body = await Read(req).ConfigureAwait(false);
                    var text = Json.Str(body["text"]);
                    var a = assistants.Ensure(dir);
                    var agent = Json.Str(a["agent"]);
                    if (agent.Length == 0)
                    {
                        await Text(res, 400, "no agent is set for this assistant").ConfigureAwait(false);
                        return true;
                    }
                    // A message to an assistant: its ongoing topic for a
                    // continuous assistant, or a new session (assistant.go's
                    // AssistantMessage).
                    if (text.Trim().Length == 0)
                    {
                        await Text(res, 400, "the message is empty").ConfigureAwait(false);
                        return true;
                    }
                    var (made, _, merr) = await System.Threading.Tasks.Task.Run(() =>
                        AssistantTopics.AssistantMessage(manager, manager.Store, assistants, dir, text)).ConfigureAwait(false);
                    if (merr != null)
                    {
                        await Text(res, 400, merr).ConfigureAwait(false);
                        return true;
                    }
                    await SendJson(res, 200, made!.ToJson()).ConfigureAwait(false);
                    return true;
                }
            case "welcome" when m == "POST":
                await SendJson(res, 200, new JsonObject { ["session"] = "" }).ConfigureAwait(false);
                return true;
            case "update" when m == "POST":
                {
                    // Updating an installed assistant from its catalog
                    // (catalog_update.go's UpdateFromCatalog): what it would
                    // do, or with apply, doing it.
                    var ub = await Read(req).ConfigureAwait(false);
                    var apply = Json.Bool(ub["apply"]);
                    var choices = ub["choices"] as JsonObject;
                    var commit = Json.Str(ub["commit"]);
                    try
                    {
                        var plan = await System.Threading.Tasks.Task.Run(() => CatalogUpdate.Run(dir, apply, choices, commit)).ConfigureAwait(false);
                        await SendJson(res, 200, plan).ConfigureAwait(false);
                    }
                    catch (InvalidOperationException ex)
                    {
                        await Text(res, 400, ex.Message).ConfigureAwait(false);
                    }
                    return true;
                }
        }
        return false;
    }

    // TerminalSocket is the shell's live channel: what it writes goes out as
    // text frames, what the page sends goes to its stdin. HttpListener's
    // WebSocket takes over the connection after the handshake.
    private async Task TerminalSocket(HttpListenerContext ctx, string id)
    {
        if (!ctx.Request.IsWebSocketRequest || terminals.Find(id) is not { } t)
        {
            await Text(ctx.Response, 400, "a terminal socket needs a websocket request").ConfigureAwait(false);
            return;
        }
        var accept = await ctx.AcceptWebSocketAsync(null).ConfigureAwait(false);
        using var socket = accept.WebSocket;
        var watcher = "w" + Id.Next();
        var send = new System.Threading.SemaphoreSlim(1, 1);
        using var sendOwned = send;
        async Task Push(string text)
        {
            if (socket.State != System.Net.WebSockets.WebSocketState.Open)
            {
                return;
            }
            await send.WaitAsync().ConfigureAwait(false);
            try
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                await socket.SendAsync(new ArraySegment<byte>(bytes),
                    System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                send.Release();
            }
        }
        t.Watchers[watcher] = text => _ = Push(text);
        try
        {
            // What the tab missed while it was away.
            var past = terminals.History(id);
            if (past.Length > 0)
            {
                await Push(past).ConfigureAwait(false);
            }
            if (t.Exited)
            {
                await Push($"{{\"exit\":{t.Code}}}").ConfigureAwait(false);
            }
            var buf = new byte[8192];
            while (socket.State == System.Net.WebSockets.WebSocketState.Open)
            {
                var got = await socket.ReceiveAsync(new ArraySegment<byte>(buf), CancellationToken.None).ConfigureAwait(false);
                if (got.MessageType == System.Net.WebSockets.WebSocketMessageType.Close)
                {
                    break;
                }
                var text = Encoding.UTF8.GetString(buf, 0, got.Count);
                terminals.Write(id, text);
            }
        }
        catch (Exception)
        {
            // The tab closed: the shell keeps running for the next one.
        }
        finally
        {
            t.Watchers.TryRemove(watcher, out _);
        }
    }

    // PreviewTabs is what a session's panel shows, as it was left.
    private JsonObject PreviewTabs(string id)
    {
        var raw = manager.Store.Get("preview-tabs." + id);
        if (!string.IsNullOrEmpty(raw) && Json.Parse(raw) is { } saved)
        {
            return saved;
        }
        return new JsonObject { ["tabs"] = new JsonArray(), ["active"] = -1 };
    }

    // ResolvePath turns a link in a reply into a path on this computer: an
    // absolute one as it is, a relative one under the session's folder.
    private string ResolvePath(string session, string path)
    {
        if (path.Length == 0)
        {
            return "";
        }
        if (Path.IsPathRooted(path))
        {
            return path.Replace('\\', '/');
        }
        var cwd = manager.Get(Uri.UnescapeDataString(session))?.Cwd ?? "";
        return cwd.Length == 0 ? path : Path.Combine(cwd, path).Replace('\\', '/');
    }

    // FolderSessions archives or deletes the sessions started in a project
    // folder or any folder under it, as upstream's archive.go does: through
    // each CLI's own record (Codex's delete/archive, agy's clean, Claude's
    // file, OpenCode's two tables, DSH's session folder). dryRun only counts.
    // Related sessions started elsewhere and assistants' are not included.
    private JsonObject FolderSessions(string folder, string op, bool dryRun)
    {
        if (op != "archive" && op != "delete")
        {
            throw new ArgumentException("op must be archive or delete");
        }
        folder = (folder ?? "").Trim().TrimEnd('\\', '/');
        if (folder.Length == 0 || !Path.IsPathRooted(folder))
        {
            throw new ArgumentException("a project folder is required");
        }
        bool Under(string path, string dir)
        {
            var p = (path ?? "").Replace('\\', '/').TrimEnd('/');
            var d = (dir ?? "").Replace('\\', '/').TrimEnd('/');
            return p.Equals(d, StringComparison.OrdinalIgnoreCase)
                || p.StartsWith(d + "/", StringComparison.OrdinalIgnoreCase);
        }
        var assistants = Paths.AssistantsDir.TrimEnd('\\', '/');
        var skipped = new JsonArray();
        var failed = new JsonArray();
        int codex = 0, automated = 0, claude = 0, agy = 0, opencode = 0, dsh = 0;
        var todo = new List<Session>();
        foreach (var s in catalog.List())
        {
            var ns = s.Workspace.Length > 0 ? s.Workspace : s.Cwd;
            if (!Under(ns, folder))
            {
                continue;
            }
            if (s.Origin.Length > 0 && s.Origin != "project" && s.Origin != "automation")
            {
                continue;
            }
            if (assistants.Length > 0 && Under(s.Cwd, assistants))
            {
                continue;
            }
            if (op == "archive")
            {
                // Only Codex has its own archive; the others keep their
                // records and the dialog says there is nothing to archive.
                if (s.Agent == "codex" && s.NativeID.Length > 0 && !s.Archived)
                {
                    codex++;
                    todo.Add(s);
                }
                continue;
            }
            if (s.NativeID.Length == 0)
            {
                continue;
            }
            switch (s.Agent)
            {
                case "codex":
                    codex++;
                    if (s.Origin == "automation")
                    {
                        automated++;
                    }
                    todo.Add(s);
                    break;
                case "claude":
                    claude++;
                    todo.Add(s);
                    break;
                case "agy":
                    agy++;
                    todo.Add(s);
                    break;
                case "opencode":
                    opencode++;
                    todo.Add(s);
                    break;
                case "dsh":
                    dsh++;
                    todo.Add(s);
                    break;
            }
        }
        if (!dryRun)
        {
            foreach (var s in todo)
            {
                try
                {
                    if (op == "archive")
                    {
                        manager.Archive(s.ID, true);
                    }
                    else
                    {
                        manager.Delete(s.ID);
                    }
                }
                catch (Exception ex)
                {
                    failed.Add(new JsonObject { ["id"] = s.ID, ["title"] = s.Title, ["reason"] = ex.Message });
                    switch (s.Agent)
                    {
                        case "codex":
                            codex--;
                            if (s.Origin == "automation")
                            {
                                automated--;
                            }
                            break;
                        case "claude":
                            claude--;
                            break;
                        case "agy":
                            agy--;
                            break;
                        case "opencode":
                            opencode--;
                            break;
                        case "dsh":
                            dsh--;
                            break;
                    }
                }
            }
        }
        return new JsonObject
        {
            ["codex"] = codex,
            ["automated"] = automated,
            ["claude"] = claude,
            ["agy"] = agy,
            ["opencode"] = opencode,
            ["dsh"] = dsh,
            ["skipped"] = skipped,
            ["failed"] = failed,
        };
    }

    // Reveal shows a file in Explorer, selecting it. Only on this computer.
    private static bool Reveal(string path)
    {
        if (path.Length == 0)
        {
            return false;
        }
        try
        {
            var full = Path.GetFullPath(path);
            if (File.Exists(full))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{full}\"") { UseShellExecute = true });
                return true;
            }
            if (Directory.Exists(full))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{full}\"") { UseShellExecute = true });
                return true;
            }
        }
        catch (Exception)
        {
            // No shell to open it with.
        }
        return false;
    }

    // UploadFile keeps a file dropped on the composer, as an upload the reply
    // can name (the same store images use).
    private static async Task UploadFile(HttpListenerRequest req, HttpListenerResponse res)
    {
        if (req.ContentLength64 > 32 * 1024 * 1024)
        {
            await Text(res, 413, "a file can be at most 32 MB").ConfigureAwait(false);
            return;
        }
        using var ms = new MemoryStream();
        await req.InputStream.CopyToAsync(ms).ConfigureAwait(false);
        var name = req.QueryString["name"] ?? "file";
        try
        {
            var up = Uploaded.SaveFile(ms.ToArray(), name);
            await SendJson(res, 200, new JsonObject { ["id"] = up.ID, ["name"] = name, ["size"] = ms.Length }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await Text(res, 400, ex.Message).ConfigureAwait(false);
        }
    }

    // Files lists one folder for the preview panel: name, path, directory and
    // size (the page's FileList Entry). An empty path is the session's own
    // working directory — the panel starts there before the user navigates.
    private JsonArray Files(string path, string session)
    {
        var list = new JsonArray();
        if (string.IsNullOrEmpty(path) && session.Length > 0)
        {
            path = manager.Get(Uri.UnescapeDataString(session))?.Cwd ?? "";
        }
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
        {
            return list;
        }
        try
        {
            foreach (var info in new DirectoryInfo(path).EnumerateFileSystemInfos().OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Take(500))
            {
                var isDir = info is DirectoryInfo;
                list.Add(new JsonObject
                {
                    ["name"] = info.Name,
                    ["path"] = info.FullName.Replace('\\', '/'),
                    ["directory"] = isDir,
                    ["size"] = info is FileInfo f ? f.Length : 0,
                });
            }
        }
        catch (Exception)
        {
            // An unreadable folder lists as empty.
        }
        return list;
    }

    // WorkbenchCommands is what the client adds to every agent's own list: the
    // commands the page handles itself (commands.go).
    private static JsonArray WorkbenchCommands() =>
    [
        new JsonObject { ["name"] = "goal", ["argumentHint"] = "[set|clear] <text>", ["description"] = "Keep working until a condition holds", ["kind"] = "command", ["source"] = "workbench" },
        new JsonObject { ["name"] = "fork", ["description"] = "Copy this session into a new one", ["kind"] = "command", ["source"] = "workbench" },
        new JsonObject { ["name"] = "snippets", ["description"] = "Edit the snippets file", ["kind"] = "command", ["source"] = "workbench" },
    ];

    // Static serves the page: the built WPF shell's assets, and index.html for
    // every path the page's own router names (server.go static). It reads the
    // file from the checkout first (so `npm run dev` is seen without a rebuild)
    // and falls back to the copy embedded in the assembly (so a single-file
    // publish serves the page with nothing beside it).
    private static async Task Static(HttpListenerResponse res, string path)
    {
        var root = Path.Combine(Paths.RepoRoot, "web", "dist");
        var rel = path.TrimStart('/');
        if (rel.Length == 0)
        {
            rel = "index.html";
        }
        var data = ReadFile(root, rel);
        if (data == null)
        {
            data = ReadFile(root, "index.html");
        }
        if (data == null)
        {
            await Text(res, 503, "Build the web page first: npm run build in web/").ConfigureAwait(false);
            return;
        }
        var mime = Path.GetExtension(rel) switch
        {
            ".js" => "text/javascript",
            ".css" => "text/css",
            ".html" => "text/html; charset=utf-8",
            ".svg" => "image/svg+xml",
            ".json" => "application/json",
            ".woff2" => "font/woff2",
            _ => "application/octet-stream",
        };
        // A build's assets are named by their content: the browser may keep
        // them; index.html is always checked (server.go static).
        res.Headers["Cache-Control"] = rel.StartsWith("assets/", StringComparison.Ordinal)
            ? "private, max-age=31536000, immutable"
            : "no-cache";
        await Bytes(res, mime, data).ConfigureAwait(false);
    }

    // ReadFile reads one page file from the checkout, then from the embedded
    // copy; null when neither has it. The manifest name is web.<path>, where
    // <path> uses the OS separator (MSBuild's %(RecursiveDir) is a backslash
    // on Windows), so the index maps each manifest name back to a forward-slash
    // rel first and reads by that.
    private static byte[]? ReadFile(string root, string rel)
    {
        var file = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
        if (file.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(file))
        {
            return File.ReadAllBytes(file);
        }
        if (EmbeddedIndex.Value.TryGetValue(rel, out var name))
        {
            using var stream = typeof(Server).Assembly.GetManifestResourceStream(name);
            if (stream != null)
            {
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                return ms.ToArray();
            }
        }
        return null;
    }

    // EmbeddedIndex is every embedded page file, keyed by its path relative to
    // web/dist with forward slashes. Built once: the manifest is fixed at
    // compile time, and reading it per request would be the one thing the page
    // server does that scales with traffic.
    private static readonly Lazy<Dictionary<string, string>> EmbeddedIndex = new(() =>
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in typeof(Server).Assembly.GetManifestResourceNames())
        {
            if (name.StartsWith("web.", StringComparison.Ordinal))
            {
                map[name["web.".Length..].Replace('\\', '/')] = name;
            }
        }
        return map;
    });

    // Events is the stream the page lives on: events after its cursor, a ping
    // when quiet, and the end when the client does (server.go events).
    private async Task Events(HttpListenerRequest req, HttpListenerResponse res, string session, string after)
    {
        res.StatusCode = 200;
        res.ContentType = "text/event-stream";
        res.Headers["Cache-Control"] = "no-cache";
        res.SendChunked = true;
        var cursor = long.TryParse(after, out var a) && a > 0 ? a : manager.Store.MaxSeq();
        var outStream = res.OutputStream;
        async Task Send(string frame)
        {
            var bytes = Encoding.UTF8.GetBytes(frame);
            await outStream.WriteAsync(bytes).ConfigureAwait(false);
            await outStream.FlushAsync().ConfigureAwait(false);
        }
        await Send($"id: {cursor}\nevent: hello\ndata: {{\"after\":{cursor},\"build\":\"{About.Version}\"}}\n\n").ConfigureAwait(false);
        var last = DateTime.UtcNow;
        while (listener.IsListening)
        {
            using (manager.Wait())
            {
                var events = manager.Store.EventsAfter(cursor, 100);
                foreach (var e in events)
                {
                    cursor = e.Seq;
                    // A side chat's events belong to its own stream: the main
                    // page must not take them for a session of its list.
                    if (e.Session.Length > 0 && SideChats.IsSide(manager.Store, e.Session))
                    {
                        continue;
                    }
                    if (e.Session.Length > 0 && session.Length > 0 && e.Session != session && e.Kind is not ("status" or "deleted" or "prefs"))
                    {
                        continue;
                    }
                    await Send($"id: {e.Seq}\ndata: {Json.Dump(e.ToJson())}\n\n").ConfigureAwait(false);
                    last = DateTime.UtcNow;
                }
            }
            var idle = DateTime.UtcNow - last;
            if (idle > TimeSpan.FromSeconds(15))
            {
                try
                {
                    await Send("event: ping\ndata: {}\n\n").ConfigureAwait(false);
                }
                catch (Exception)
                {
                    return;
                }
                last = DateTime.UtcNow;
            }
            await Task.Delay(250).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        try
        {
            stop.Cancel();
            stop.Dispose();
        }
        catch (Exception)
        {
            // Already stopped.
        }
        // The shells the panel opened go with it: leaving them running would
        // keep a PowerShell alive after the window closed.
        try
        {
            terminals.Dispose();
        }
        catch (Exception)
        {
            // Already gone.
        }
        try
        {
            listener.Stop();
            listener.Close();
        }
        catch (Exception)
        {
            // Already closed.
        }
        try
        {
            // Only this process's own file: a second instance's server.json
            // must not be removed by the first one exiting.
            if (File.Exists(Paths.ServerJson) && Json.Parse(File.ReadAllText(Paths.ServerJson))?["pid"]?.GetValue<int>() == Environment.ProcessId)
            {
                File.Delete(Paths.ServerJson);
            }
        }
        catch (Exception)
        {
            // Already gone.
        }
    }
}
