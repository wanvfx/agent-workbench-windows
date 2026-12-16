using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;

namespace AgentWorkbench;

// IProcess is one engine: the CLI started in the session's launch directory,
// spoken to over stdin and stdout (manager.go's Process interface).
internal interface IProcess
{
    // Input writes one record as a line.
    void Input(JsonNode? v);

    // Stop asks the engine and everything it started to exit, and kills what
    // is left after ten seconds, as a job object lets a process group go.
    void Stop();
}

// DirectProcess is an engine run as a child of the client. Everything it
// spawns stays in one Job Object, which plays the part of the systemd unit the
// Go workbench uses: Stop and the engine's exit end the whole group
// (launch_direct.go, proc_windows.go).
internal sealed class DirectProcess : IProcess
{
    private readonly object mu = new();
    private readonly StreamWriter stdin;
    private readonly JobHandle job;
    private readonly Process proc;

    private DirectProcess(Process proc, StreamWriter stdin, JobHandle job)
    {
        this.proc = proc;
        this.stdin = stdin;
        this.job = job;
    }

    public int Pid => proc.Id;

    // Start runs binary with args in cwd. onMessage gets every record the
    // engine writes on stdout, and every stderr line as {"type":"stderr"}; a
    // read thread that ends runs onExit, after the process has exited.
    public static DirectProcess Start(
        string binary, string[] args, string cwd, string? env,
        Action<JsonObject> onMessage, Action<Exception?> onExit)
        => Start(binary, args, cwd, env, null, onMessage, onExit);

    // Start with more than one environment variable: the extra map is applied
    // after `env` (DeepSeek Harness takes its model keys as env vars named by
    // its CC Switch providers, apiKeyEnv).
    public static DirectProcess Start(
        string binary, string[] args, string cwd, string? env,
        IReadOnlyDictionary<string, string>? extraEnv,
        Action<JsonObject> onMessage, Action<Exception?> onExit)
    {
        var psi = new ProcessStartInfo(binary)
        {
            WorkingDirectory = string.IsNullOrEmpty(cwd) ? Environment.CurrentDirectory : cwd,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            // What the engine reads is UTF-8 too: a task sent on stdin (dsh's
            // "-") keeps every character a message may hold.
            StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }
        if (!string.IsNullOrEmpty(env))
        {
            // CLAUDE_CONFIG_DIR or CODEX_HOME, only when Settings chose a
            // home (agents_setup.go).
            var eq = env!.IndexOf('=');
            psi.Environment[env[..eq]] = env[(eq + 1)..];
        }
        if (extraEnv != null)
        {
            foreach (var kv in extraEnv)
            {
                psi.Environment[kv.Key] = kv.Value;
            }
        }
        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        if (!proc.Start())
        {
            throw new IOException($"could not start {binary}");
        }
        var job = JobHandle.Create(proc);
        var p = new DirectProcess(proc, proc.StandardInput, job);
        proc.Exited += (_, _) => job.Kill();
        var stderr = new Thread(() => Pump(proc.StandardError, l =>
        {
            onMessage(new JsonObject { ["type"] = "stderr", ["line"] = l });
        }, null)) { IsBackground = true, Name = $"stderr-{proc.Id}" };
        stderr.Start();
        var stdout = new Thread(() => Pump(proc.StandardOutput, l =>
        {
            if (Json.Parse(l) is { } v)
            {
                onMessage(v);
            }
        }, () =>
        {
            proc.WaitForExit(30_000);
            onExit(proc.HasExited && proc.ExitCode == 0 ? null : new IOException($"the engine exited ({proc.ExitCode})"));
        })) { IsBackground = true, Name = $"stdout-{proc.Id}" };
        stdout.Start();
        return p;
    }

    // Pump reads lines until the stream ends. StreamReader.ReadLine has no
    // line limit, so a Codex turn that carries base64 images comes through in
    // one piece; the Go workbench needs a hand-rolled reader only because
    // bufio.Scanner caps a line at 64 KiB (lines.go).
    private static void Pump(System.IO.TextReader reader, Action<string> each, Action? done)
    {
        try
        {
            for (string? l; (l = reader.ReadLine()) != null;)
            {
                each(l);
            }
        }
        catch (Exception)
        {
            // The stream closing is the engine stopping; the exit says so.
        }
        done?.Invoke();
    }

    public void Input(JsonNode? v)
    {
        lock (mu)
        {
            stdin.WriteLine(Json.Dump(v));
            stdin.Flush();
        }
    }

    // WriteText sends raw text (a task read from stdin, as dsh's "-" takes it)
    // and closes the stream, so the engine sees the end of its input.
    public void WriteText(string text)
    {
        lock (mu)
        {
            try
            {
                stdin.Write(text);
                stdin.Flush();
                stdin.Close();
            }
            catch (Exception)
            {
                // Already closed: the engine has what it needs or is gone.
            }
        }
    }

    public void Stop()
    {
        try
        {
            stdin.Close();
        }
        catch (Exception)
        {
            // Already closed.
        }
        if (proc.HasExited)
        {
            job.Release();
            return;
        }
        job.Kill();
        if (!proc.WaitForExit(10_000))
        {
            try
            {
                proc.Kill(entireProcessTree: true);
            }
            catch (Exception)
            {
                // Gone between the wait and the kill.
            }
        }
        job.Release();
    }
}

// JobHandle owns a Windows Job Object with kill-on-close, so an engine's
// children die with it, including when this client crashes: the kernel closes
// the handle (proc_windows.go).
internal sealed class JobHandle : IDisposable
{
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;

    private IntPtr handle;

    private JobHandle(IntPtr h) => handle = h;

    public static JobHandle Create(Process proc)
    {
        var job = Win32.CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero)
        {
            throw new IOException("CreateJobObject failed: " + Marshal.GetLastWin32Error());
        }
        var info = new Win32.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags = JobObjectLimitKillOnJobClose;
        var size = Marshal.SizeOf<Win32.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, ptr, false);
            Win32.SetInformationJobObject(job, JobObjectExtendedLimitInformation, ptr, (uint)size);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
        // PROCESS_SET_QUOTA (0x0100) | PROCESS_TERMINATE (0x0001).
        var hp = Win32.OpenProcess(0x0101, false, proc.Id);
        if (hp != IntPtr.Zero)
        {
            Win32.AssignProcessToJobObject(job, hp);
            Win32.CloseHandle(hp);
        }
        return new JobHandle(job);
    }

    public void Kill()
    {
        if (handle != IntPtr.Zero)
        {
            Win32.TerminateJobObject(handle, 1);
        }
    }

    public void Release()
    {
        if (handle != IntPtr.Zero)
        {
            Win32.CloseHandle(handle);
            handle = IntPtr.Zero;
        }
    }

    public void Dispose() => Release();
}
