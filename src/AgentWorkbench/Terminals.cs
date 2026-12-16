using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace AgentWorkbench;

// Terminals are the shells the preview panel opens: one PowerShell per tab,
// started in a session's folder. Output is kept as it arrives so a tab that
// reconnects sees what it missed, and a line typed goes to the shell's stdin.
// The page reads output over its socket; this keeps the process and its log.
internal sealed class Terminals : IDisposable
{
    internal sealed class Terminal
    {
        public required string Id { get; init; }
        public required string Title { get; init; }
        public required string Cwd { get; init; }
        public Process? Proc { get; set; }
        public readonly List<string> Lines = [];
        public readonly object Mu = new();
        public bool Exited { get; set; }
        public int Code { get; set; }
        // Watchers are the sockets reading this terminal; each is told every
        // chunk as it comes, and the exit at the end.
        public readonly ConcurrentDictionary<string, Action<string>> Watchers = new();
    }

    private readonly ConcurrentDictionary<string, Terminal> byId = new();

    public Terminal Create(string cwd)
    {
        var dir = cwd.Length > 0 && Directory.Exists(cwd)
            ? cwd
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var id = "t" + Id.Next();
        var t = new Terminal
        {
            Id = id,
            Title = Path.GetFileName(dir.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : "shell",
            Cwd = dir,
        };
        byId[id] = t;
        Start(t);
        return t;
    }

    private static void Start(Terminal t)
    {
        try
        {
            var shell = Proc.LookPath("pwsh") ?? Proc.LookPath("powershell") ?? "cmd";
            var psi = new ProcessStartInfo(shell)
            {
                WorkingDirectory = t.Cwd,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                StandardInputEncoding = new UTF8Encoding(false),
            };
            // No profile and no banner: the tab shows the shell's own output.
            if (!shell.EndsWith("cmd", StringComparison.OrdinalIgnoreCase))
            {
                psi.ArgumentList.Add("-NoLogo");
                psi.ArgumentList.Add("-NoProfile");
            }
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            if (!p.Start())
            {
                Append(t, "could not start the shell\r\n");
                t.Exited = true;
                t.Code = 1;
                return;
            }
            t.Proc = p;
            Pump(p.StandardOutput, t);
            Pump(p.StandardError, t);
            p.Exited += (_, _) =>
            {
                t.Exited = true;
                try
                {
                    t.Code = p.ExitCode;
                }
                catch (Exception)
                {
                    t.Code = 0;
                }
                Tell(t, $"{{\"exit\":{t.Code}}}");
            };
        }
        catch (Exception ex)
        {
            Append(t, ex.Message + "\r\n");
            t.Exited = true;
            t.Code = 1;
        }
    }

    private static void Pump(StreamReader reader, Terminal t)
    {
        var thread = new Thread(() =>
        {
            var buf = new char[4096];
            try
            {
                for (var n = reader.Read(buf, 0, buf.Length); n > 0; n = reader.Read(buf, 0, buf.Length))
                {
                    Append(t, new string(buf, 0, n));
                }
            }
            catch (Exception)
            {
                // The stream closing is the shell ending.
            }
        }) { IsBackground = true, Name = "term-" + t.Id };
        thread.Start();
    }

    private static void Append(Terminal t, string text)
    {
        lock (t.Mu)
        {
            t.Lines.Add(text);
            // Keep the last few hundred chunks: a tab that reconnects sees the
            // recent screen, not an unbounded log.
            if (t.Lines.Count > 600)
            {
                t.Lines.RemoveRange(0, t.Lines.Count - 600);
            }
        }
        Tell(t, text);
    }

    private static void Tell(Terminal t, string text)
    {
        foreach (var kv in t.Watchers)
        {
            try
            {
                kv.Value(text);
            }
            catch (Exception)
            {
                t.Watchers.TryRemove(kv.Key, out _);
            }
        }
    }

    public Terminal? Find(string id) => byId.TryGetValue(id, out var t) ? t : null;

    public string History(string id)
    {
        if (Find(id) is not { } t)
        {
            return "";
        }
        lock (t.Mu)
        {
            return string.Concat(t.Lines);
        }
    }

    public bool Write(string id, string text)
    {
        if (Find(id) is not { } t || t.Proc == null || t.Exited)
        {
            return false;
        }
        try
        {
            t.Proc.StandardInput.Write(text);
            t.Proc.StandardInput.Flush();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool Remove(string id)
    {
        if (!byId.TryRemove(id, out var t))
        {
            return false;
        }
        try
        {
            if (t.Proc is { HasExited: false } p)
            {
                p.Kill(entireProcessTree: true);
            }
            t.Proc?.Dispose();
        }
        catch (Exception)
        {
            // Already gone.
        }
        return true;
    }

    public IEnumerable<object> List(string cwd) =>
        byId.Values.Where(t => cwd.Length == 0 || t.Cwd == cwd)
            .Select(t => new { id = t.Id, title = t.Title, running = !t.Exited, code = t.Exited ? t.Code : (int?)null });

    public void Dispose()
    {
        foreach (var id in byId.Keys.ToList())
        {
            Remove(id);
        }
    }
}
