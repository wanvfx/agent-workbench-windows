using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentWorkbench;

// Standing approvals (approvals.go): shared/approvals.toml in the repository of
// assistants lists rules the user wrote once. A routine rule lets a file
// routine's run go on when its command says so (its first line is
// "auto-approve", printed before anything it fetched, so outside content
// cannot be it).
internal static class Approvals
{
    public const string FileName = "shared/approvals.toml";
    public const string AutoApproveLine = "auto-approve";

    public sealed class Rule
    {
        public string ID { get; set; } = "";
        // tool | ask | routine
        public string Kind { get; set; } = "";
        // routine: "<folder>/<name>".
        public string Routine { get; set; } = "";
        // Empty: runs on every computer.
        public List<string> Computers { get; set; } = [];
    }

    // AutoApproveSaid: the command's first line is the marker, which it prints
    // before anything it fetched.
    public static bool AutoApproveSaid(string output)
    {
        var nl = output.IndexOf('\n');
        var first = nl < 0 ? output : output[..nl];
        return first.Trim() == AutoApproveLine;
    }

    // WithoutAutoApprove is the output the agent gets: without the marker.
    public static string WithoutAutoApprove(string output)
    {
        if (!AutoApproveSaid(output)) return output;
        var nl = output.IndexOf('\n');
        return nl < 0 ? "" : output[(nl + 1)..];
    }

    // RunsHere: a rule with no computers runs everywhere; otherwise this
    // computer's host name (short form) must be named.
    public static bool RunsHere(List<string> computers)
    {
        if (computers.Count == 0) return true;
        string host;
        try { host = Environment.MachineName.ToLowerInvariant(); }
        catch (Exception) { return true; }
        if (host.Length == 0) return true;
        var shortName = host.Split('.')[0];
        foreach (var raw in computers)
        {
            var c = raw.Trim().ToLowerInvariant();
            var dot = c.IndexOf('.');
            if (dot > 0) c = c[..dot];
            if (c == shortName || c == host) return true;
        }
        return false;
    }

    // Read reads the rules of the repository of assistants; a file that is
    // not there allows nothing; one that does not parse allows nothing either.
    public static List<Rule> Read(string root)
    {
        var rules = new List<Rule>();
        if (root.Length == 0) return rules;
        var path = Path.Combine(root, FileName.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path)) return rules;
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception) { return rules; }
        var cur = new Rule();
        var inRule = false;
        var inComputers = false;
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith("[[", StringComparison.Ordinal))
            {
                if (inRule) { rules.Add(cur); cur = new Rule(); }
                inRule = line == "[[rule]]";
                inComputers = false;
                continue;
            }
            if (line.StartsWith('['))
            {
                inRule = false;
                continue;
            }
            if (!inRule) continue;
            if (inComputers)
            {
                if (line.StartsWith(']'))
                {
                    inComputers = false;
                    continue;
                }
                var item = Str(line.Trim().TrimEnd(',').Trim());
                if (item.Length > 0) cur.Computers.Add(item);
                if (line.Contains(']')) inComputers = false;
                continue;
            }
            var eq = line.IndexOf('=');
            if (eq < 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            switch (key)
            {
                case "id": cur.ID = Str(value); break;
                case "kind": cur.Kind = Str(value); break;
                case "routine": cur.Routine = Str(value); break;
                case "computers":
                    cur.Computers = List(value);
                    if (value.StartsWith('[') && !value.Contains(']')) inComputers = true;
                    break;
            }
        }
        if (inRule) rules.Add(cur);
        return rules;
    }

    private static string Str(string v)
    {
        v = v.Trim();
        if (v.Length >= 2 && v[0] == '"' && v[^1] == '"') return v[1..^1];
        if (v.Length >= 2 && v[0] == '\'' && v[^1] == '\'') return v[1..^1];
        return v;
    }

    private static List<string> List(string v)
    {
        var list = new List<string>();
        v = v.Trim();
        if (v.StartsWith('[')) v = v[1..];
        if (v.EndsWith(']')) v = v[..^1];
        foreach (var part in v.Split(','))
        {
            var s = Str(part.Trim());
            if (s.Length > 0) list.Add(s);
        }
        return list;
    }

    // RoutineAutoApproved: a rule lets this file routine's run go on, and its
    // command said so (its first line "auto-approve").
    public static bool RoutineAutoApproved(string root, Routine v, string output)
    {
        if (!v.CreatedBy.StartsWith("file:", StringComparison.Ordinal)) return false;
        if (!AutoApproveSaid(output)) return false;
        var dir = v.CreatedBy["file:".Length..];
        foreach (var r in Read(root))
        {
            if (r.Kind == "routine" && r.Routine == dir + "/" + v.Name && RunsHere(r.Computers)) return true;
        }
        return false;
    }
}