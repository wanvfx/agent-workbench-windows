using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// Manager, part five: archive and delete. Both are handed to the CLI that
// owns the record where it has such a command (Codex's thread requests,
// agy's `conversations clean`, Claude's own file), and this client then drops
// what it kept about the session. A tool whose records this client cannot
// remove at all keeps Hide in the sidebar (archive.go).
internal sealed partial class Manager
{
    // Archive hides a session in the CLI's own list; only Codex has it (its
    // thread/archive request, made through the engine).
    public void Archive(string id, bool archived)
    {
        Runtime? r;
        lock (mu)
        {
            r = Find(id);
        }
        if (r == null)
        {
            throw new ArgumentException("no such session: " + id);
        }
        if (r.Session.Agent != "codex")
        {
            throw new InvalidOperationException($"the {r.Session.Agent} CLI has no archive; hide it from the sidebar instead");
        }
        lock (mu)
        {
            if (r.Proc == null || !r.Ready)
            {
                throw new InvalidOperationException("wake the session first: Codex archives through its engine");
            }
            r.Proc.Input(new JsonObject
            {
                ["id"] = "archive:" + Id.Next(),
                ["method"] = archived ? "thread/archive" : "thread/unarchive",
                ["params"] = new JsonObject { ["threadId"] = r.Session.NativeID },
            });
            r.Session.Archived = archived;
            Store.Save(r.Session);
            Emit(r.Session.ID, "status", r.Session.ToJson());
        }
    }

    // Delete removes a session for good: the CLI's own record first, then
    // everything this client kept. A session that cannot be removed is
    // reported, not silently forgotten, so its row never lies.
    public void Delete(string id)
    {
        Runtime? r;
        lock (mu)
        {
            r = Find(id);
        }
        if (r == null)
        {
            throw new ArgumentException("no such session: " + id);
        }
        var s = r.Session;
        lock (mu)
        {
            if (r.Turn || r.Pending.Count > 0 || r.Queue.Count > 0)
            {
                throw new InvalidOperationException("finish or interrupt the current turn first");
            }
        }
        // The engine must not be writing while its record goes.
        Stop(id);
        var native = s.NativeID;
        var removed = RemoveNative(s, native);
        if (!removed && !s.CanForget)
        {
            throw new InvalidOperationException(
                $"the {s.Agent} CLI could not remove this session; hide it from the sidebar instead");
        }
        lock (mu)
        {
            sessions.Remove(s.ID);
            if (native.Length > 0)
            {
                sessions.Remove(Session.NativeKey(s.Agent, native));
            }
        }
        Store.Forget(s.ID, s.Agent, native);
        Emit(s.ID, "deleted", new JsonObject { ["id"] = s.ID });
    }

    // RemoveNative asks the CLI (or its reader) to drop the record. A session
    // this client made and no CLI ever wrote (no native id) has nothing to
    // remove: that is a success.
    private bool RemoveNative(Session s, string native)
    {
        if (native.Length == 0)
        {
            return true;
        }
        // agy owns a clean command; it compacts its own index as well.
        if (s.Agent == "agy" && CleanCommand("agy", ["conversations", "clean", "--yes", native]))
        {
            return true;
        }
        return DeleteNative?.Invoke(s.Agent, native) ?? false;
    }

    // CleanCommand runs a CLI command that deletes records, and reports
    // whether it succeeded (a missing CLI or a non-zero exit is a no).
    private static bool CleanCommand(string binary, string[] args)
    {
        var path = Proc.LookPath(binary);
        if (path == null)
        {
            return false;
        }
        try
        {
            var psi = new ProcessStartInfo(path)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in args)
            {
                psi.ArgumentList.Add(a);
            }
            using var p = Process.Start(psi);
            if (p == null)
            {
                return false;
            }
            // Drain both pipes so a chatty CLI cannot block on a full one.
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            p.WaitForExit(30_000);
            return p.HasExited && p.ExitCode == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
