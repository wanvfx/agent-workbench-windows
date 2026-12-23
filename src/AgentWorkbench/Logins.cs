using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;

namespace AgentWorkbench;

// Signing a CLI in from the page (agents_login.go): the CLI's own login runs
// here and only what needs the user goes to the page: Codex's device link and
// one-time code, or Claude's sign-in link and a box for the code its page
// shows. Credentials are written by the CLI into its home; the workbench never
// reads, keeps or logs them, and passes a pasted code straight to the CLI's
// input.
internal sealed class Logins
{
    // loginTimeout ends a sign-in left waiting.
    internal static TimeSpan Timeout = TimeSpan.FromMinutes(10);

    private static readonly Regex Ansi = new(@"\x1b\[[0-9;?]*[ -/]*[@-~]", RegexOptions.Compiled);
    private static readonly Regex FirstUrl = new(@"https://[^\s""'<>]+", RegexOptions.Compiled);
    private static readonly Regex DeviceCode = new(@"\b[A-Z0-9]{4}-[A-Z0-9]{4,6}\b", RegexOptions.Compiled);

    private sealed class Flow
    {
        public readonly object Mu = new();
        public string State = "starting";
        public string Url = "";
        public string Code = "";
        public bool NeedsCode;
        public string Message = "";
        public readonly string Started = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
        public readonly StringBuilder Seen = new();
        public string Last = "";
        public Process? Proc;
        public StreamWriter? Stdin;
        public Timer? Timer;
        public bool Cancelled;
    }

    private readonly object mu = new();
    private readonly Dictionary<string, Flow> flows = [];

    // LoginArgs is the CLI's own login command. Claude: claudeai (a Claude
    // subscription, the default), console (API billing) or sso.
    private static string[]? Args(string agent, string method, out string? error)
    {
        error = null;
        switch (agent)
        {
            case "codex": return ["login", "--device-auth"];
            case "agy": return ["acp", "--login", "--disable-telemetry"];
        }
        switch (method)
        {
            case "":
            case "claudeai":
                return ["auth", "login", "--claudeai"];
            case "console":
            case "sso":
                return ["auth", "login", "--" + method];
        }
        error = "unknown sign-in method";
        return null;
    }

    private static string StripAnsi(string s) => Ansi.Replace(s, "");

    public JsonObject Snapshot(string agent)
    {
        lock (mu)
        {
            if (!flows.TryGetValue(agent, out var f))
            {
                return new JsonObject { ["state"] = "none" };
            }
            lock (f.Mu)
            {
                return Shape(f);
            }
        }
    }

    private static JsonObject Shape(Flow f)
    {
        var o = new JsonObject { ["state"] = f.State, ["started"] = f.Started };
        if (f.Url.Length > 0) o["url"] = f.Url;
        if (f.Code.Length > 0) o["code"] = f.Code;
        if (f.NeedsCode) o["needsCode"] = true;
        if (f.Message.Length > 0) o["message"] = f.Message;
        return o;
    }

    // Start runs the CLI's login for an agent, ending one already under way.
    public (JsonObject? state, string? error) Start(string agent, string method)
    {
        var args = Args(agent, method, out var argError);
        if (args == null) return (null, argError);
        var run = Agents.RunFor(agent);
        if (run == null) return (null, $"the {agent} CLI is not on PATH");
        Cancel(agent);
        var f = new Flow();
        try
        {
            var psi = new ProcessStartInfo(run.Binary)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                StandardInputEncoding = new UTF8Encoding(false),
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            if (!string.IsNullOrEmpty(run.Env))
            {
                var eq = run.Env!.IndexOf('=');
                psi.Environment[run.Env[..eq]] = run.Env[(eq + 1)..];
            }
            // Keep the CLI from opening a browser on this computer: the page
            // shows the link wherever the user is.
            psi.Environment["BROWSER"] = "cmd /c exit";
            psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            if (!proc.Start()) return (null, $"could not start {run.Binary}");
            f.Proc = proc;
            f.Stdin = proc.StandardInput;
            f.Timer = new Timer(_ => Expire(agent, f), null, Timeout, System.Threading.Timeout.InfiniteTimeSpan);
            lock (mu) flows[agent] = f;
            var stdout = new Thread(() => Pump(f, agent, proc.StandardOutput.BaseStream)) { IsBackground = true, Name = "login-out" };
            var stderr = new Thread(() => Pump(f, agent, proc.StandardError.BaseStream)) { IsBackground = true, Name = "login-err" };
            stdout.Start();
            stderr.Start();
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try { proc.WaitForExit(); } catch (Exception) { }
                Finish(f);
            });
        }
        catch (Exception ex)
        {
            lock (f.Mu)
            {
                f.State = "failed";
                f.Message = ex.Message;
            }
            return (Snapshot(agent), null);
        }
        lock (f.Mu) return (Shape(f), null);
    }

    // Pump reads a stream's raw bytes and hands each chunk to Read. Reading
    // bytes rather than lines keeps a prompt that has no newline yet visible
    // at once (the CLI prints "Paste code here:" without ending the line).
    private static void Pump(Flow f, string agent, Stream stream)
    {
        var buf = new byte[4096];
        try
        {
            int n;
            while ((n = stream.Read(buf, 0, buf.Length)) > 0)
            {
                Read(f, agent, Encoding.UTF8.GetString(buf, 0, n));
            }
        }
        catch (Exception)
        {
            // The process ended.
        }
    }

    // Read takes in what the CLI printed.
    private static void Read(Flow f, string agent, string chunk)
    {
        lock (f.Mu)
        {
            if (f.Cancelled) return;
            if (f.Seen.Length < 64 * 1024) f.Seen.Append(StripAnsi(chunk));
            var text = f.Seen.ToString();
            foreach (var line in text.Split('\n'))
            {
                var t = line.Trim();
                if (t.Length > 0) f.Last = t;
            }
            if (f.State != "starting") return;
            if (agent == "codex")
            {
                var u = FirstUrl.Match(text);
                if (u.Success) f.Url = u.Value;
                var i = text.IndexOf("one-time code", StringComparison.Ordinal);
                if (i >= 0)
                {
                    var m = DeviceCode.Match(text[i..]);
                    if (m.Success) f.Code = m.Value;
                }
                if (f.Url.Length > 0 && f.Code.Length > 0) f.State = "waiting";
                return;
            }
            if (agent == "agy")
            {
                foreach (Match u in FirstUrl.Matches(text))
                {
                    if (u.Value.Contains("accounts.google.com", StringComparison.Ordinal) || u.Value.Contains("oauth", StringComparison.Ordinal))
                    {
                        f.Url = u.Value;
                        break;
                    }
                }
                if (f.Url.Length == 0)
                {
                    var m = FirstUrl.Match(text);
                    if (m.Success) f.Url = m.Value;
                }
                var lower = text.ToLowerInvariant();
                if (f.Url.Length > 0 && (lower.Contains("paste the authorization code", StringComparison.Ordinal) || lower.Contains("press enter", StringComparison.Ordinal)))
                {
                    f.State = "waiting";
                    f.NeedsCode = true;
                }
                return;
            }
            // Claude names its sign-in page, then asks for the code that page
            // shows.
            foreach (Match u in FirstUrl.Matches(text))
            {
                if (u.Value.Contains("oauth/authorize", StringComparison.Ordinal)) f.Url = u.Value;
            }
            if (f.Url.Length > 0 && text.Contains("Paste code here", StringComparison.Ordinal))
            {
                f.State = "waiting";
                f.NeedsCode = true;
            }
        }
    }

    private void Expire(string agent, Flow f)
    {
        lock (f.Mu)
        {
            if (f.State is not ("starting" or "waiting" or "verifying")) return;
            f.State = "expired";
            f.Message = "The sign-in took longer than 10 minutes.";
            f.NeedsCode = false;
        }
        try { f.Proc?.Kill(true); } catch (Exception) { }
    }

    // Finish records how the CLI ended. Called once its process exits.
    private static void Finish(Flow f)
    {
        lock (f.Mu)
        {
            if (f.State == "expired") return;
            if (f.State == "cancelled")
            {
                // Already recorded by Cancel.
            }
            else if (f.Proc != null && f.Proc.HasExited && f.Proc.ExitCode == 0)
            {
                f.State = "done";
                f.Message = "";
            }
            else
            {
                var code = f.Proc != null && f.Proc.HasExited ? f.Proc.ExitCode : -1;
                f.State = "failed";
                f.Message = f.Last.Length > 300 ? f.Last[..300] : f.Last;
                if (f.Message.Length == 0) f.Message = $"the sign-in exited with {code}";
            }
            f.NeedsCode = false;
            try { f.Stdin?.Close(); } catch (Exception) { }
            f.Timer?.Dispose();
            f.Timer = null;
        }
    }

    // Code gives the CLI the code its sign-in page showed.
    public (JsonObject? state, string? error) Code(string agent, string code)
    {
        code = code.Trim();
        if (code.Length == 0 || code.Length > 4096 || code.Contains('\r') || code.Contains('\n'))
        {
            return (null, "paste the code the sign-in page shows");
        }
        Flow? f;
        lock (mu)
        {
            flows.TryGetValue(agent, out f);
        }
        if (f == null) return (null, "no sign-in under way");
        lock (f.Mu)
        {
            if (f.State != "waiting" || !f.NeedsCode)
            {
                return (Shape(f), "the sign-in is not waiting for a code");
            }
            try
            {
                f.Stdin?.Write(code + "\n");
                f.Stdin?.Flush();
            }
            catch (Exception ex)
            {
                return (Shape(f), ex.Message);
            }
            f.State = "verifying";
            f.NeedsCode = false;
            return (Shape(f), null);
        }
    }

    // Cancel ends an agent's login and forgets it.
    public void Cancel(string agent)
    {
        Flow? f;
        lock (mu)
        {
            flows.TryGetValue(agent, out f);
            flows.Remove(agent);
        }
        if (f == null) return;
        var running = false;
        lock (f.Mu)
        {
            running = f.State is "starting" or "waiting" or "verifying";
            if (running)
            {
                f.State = "cancelled";
                f.Cancelled = true;
            }
            f.NeedsCode = false;
            f.Timer?.Dispose();
            f.Timer = null;
        }
        if (running)
        {
            try { f.Proc?.Kill(true); } catch (Exception) { }
        }
    }
}