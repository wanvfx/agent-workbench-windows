using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// Wiki is the read-only browser for the shared wiki (upstream wiki.go): the
// page reads every Markdown page of the assistants' repository in one answer
// and works out titles, links, backlinks, groups and the graph itself. Moss
// keeps the wiki; this side only reads it, so a write is a 405 and a path
// that leaves the wiki is refused.
internal static class Wiki
{
    // The wiki's folder inside the repository of assistants.
    public const string Dir = "shared/wiki";

    // Bounds on one answer: the wiki is a few hundred KB of Markdown, and a
    // page over the editor's limit is not one a person reads.
    private const int MaxPages = 2000;
    private const long MaxBytes = 16 << 20;
    private const int MaxText = 2 << 20;

    // Page is one Markdown file; Path is relative to the wiki, with forward
    // slashes, so the page's own link resolution works the same on every OS.
    public static JsonObject Page(string path, long size, long mtime, string text) => new()
    {
        ["path"] = path,
        ["size"] = size,
        ["mtime"] = mtime,
        ["text"] = text,
    };

    public sealed class Result
    {
        public required string Root { get; init; }
        public required JsonArray Pages { get; init; }
        public bool Truncated { get; init; }
    }

    // The folder the wiki lives in, links followed, once it is known to be
    // inside the repository of assistants; null (no error) while it is
    // missing. A root that resolves outside is refused, as upstream does.
    public static string? Root(out string? error)
    {
        error = null;
        var repo = AssistantRoot();
        if (repo.Length == 0)
        {
            error = "Set up assistants first: the wiki is kept in their repository.";
            return null;
        }
        string real;
        try
        {
            real = ResolveLinks(repo);
        }
        catch (Exception)
        {
            return null;
        }
        var wiki = Path.Combine(real, "shared", "wiki");
        if (!Directory.Exists(wiki))
        {
            return null;
        }
        string target;
        try
        {
            target = ResolveLinks(wiki);
        }
        catch (Exception)
        {
            return null;
        }
        if (!Under(real, target))
        {
            error = "The wiki folder leads outside the repository of assistants.";
            return null;
        }
        return target;
    }

    // AssistantRoot is the repository of assistants: the user's own
    // ~/assistants, the same folder /api/assistants reports. It is not made
    // here: a missing folder is a real "no wiki yet", not a 500.
    // Home is the user's profile folder. The environment is read first so a
    // test (and a portable run) can point the wiki at a fixture without
    // touching the real profile.
    internal static string Home()
    {
        var over = Environment.GetEnvironmentVariable("AGENT_WORKBENCH_HOME");
        if (!string.IsNullOrWhiteSpace(over))
        {
            return over!;
        }
        var profile = Environment.GetEnvironmentVariable("USERPROFILE");
        return string.IsNullOrWhiteSpace(profile)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : profile!;
    }

    private static string AssistantRoot()
    {
        var dir = Path.Combine(Home(), "assistants");
        return Directory.Exists(dir) ? dir : "";
    }

    // ResolveLinks follows the folder links the way the Go side does, so a
    // symlinked wiki is judged by where it really is.
    private static string ResolveLinks(string path)
    {
        var info = new DirectoryInfo(path);
        if ((info.Attributes & FileAttributes.ReparsePoint) == 0)
        {
            return Path.GetFullPath(path);
        }
        return info.ResolveLinkTarget(true)?.FullName ?? Path.GetFullPath(path);
    }

    // Under: p is under dir, not dir itself.
    private static bool Under(string dir, string p)
    {
        var d = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var f = Path.GetFullPath(p);
        return f.StartsWith(d, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(f, Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase);
    }

    // IsLocal refuses a relative path that climbs out or is rooted: the
    // managed equivalent of Go's filepath.IsLocal.
    private static bool IsLocal(string rel)
    {
        if (rel.Length == 0 || Path.IsPathRooted(rel))
        {
            return false;
        }
        var parts = rel.Split(new[] { '/', Path.DirectorySeparatorChar, '\\' }, StringSplitOptions.RemoveEmptyEntries);
        var depth = 0;
        foreach (var s in parts)
        {
            if (s == "..")
            {
                if (depth == 0)
                {
                    return false;
                }
                depth--;
            }
            else if (s != ".")
            {
                depth++;
            }
        }
        return depth > 0;
    }

    // Read resolves a page path relative to the wiki, links followed, when it
    // stays inside it. Null when the path is outside or the file is missing.
    public static string? Resolve(string wikiRoot, string path, out string? error)
    {
        error = null;
        // A rooted path is never a wiki-relative one: refuse it before the
        // separator is swapped, or "/etc/passwd" would read as "etc/passwd".
        if (Path.IsPathRooted(path) || path.StartsWith('/') || path.StartsWith('\\')
            || (path.Length > 1 && path[1] == ':'))
        {
            error = "outside";
            return null;
        }
        var rel = path.Replace('/', Path.DirectorySeparatorChar);
        if (!IsLocal(rel))
        {
            error = "outside";
            return null;
        }
        var full = Path.Combine(wikiRoot, rel);
        string real;
        try
        {
            real = ResolveLinks(full);
        }
        catch (Exception)
        {
            return null;
        }
        if (!Under(wikiRoot, real) || !File.Exists(real))
        {
            error = "outside";
            return null;
        }
        return real;
    }

    // Read lists the whole wiki. The pages' text is included; a page that is
    // not UTF-8 text or is over the limit is left out, and past the total
    // budget the rest are, exactly as upstream bounds one answer.
    public static Result Read(string root)
    {
        var pages = new JsonArray();
        var entries = Entries(root, out var truncated);
        var total = 0L;
        var over = false;
        foreach (var e in entries)
        {
            if (e.Size > MaxText)
            {
                continue;
            }
            if (total + e.Size > MaxBytes)
            {
                over = true;
                break;
            }
            byte[] data;
            try
            {
                data = File.ReadAllBytes(e.Full);
            }
            catch (Exception)
            {
                continue;
            }
            if (data.Length > MaxText || !LooksText(data))
            {
                continue;
            }
            total += data.Length;
            pages.Add(Page(e.Path, data.Length, new DateTimeOffset(e.Time).ToUnixTimeMilliseconds(), Encoding.UTF8.GetString(data)));
        }
        return new Result { Root = root, Pages = pages, Truncated = truncated || over };
    }

    private sealed record Entry(string Path, string Full, long Size, DateTime Time);

    // Entries lists the wiki's Markdown files, sorted by path. Folders whose
    // name starts with a dot (an editor's settings) are left out, folder links
    // are not followed, and a file link counts only when it stays in the wiki.
    private static List<Entry> Entries(string root, out bool truncated)
    {
        var list = new List<Entry>();
        truncated = false;
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            IEnumerable<string> files, dirs;
            try
            {
                files = Directory.EnumerateFiles(dir);
                dirs = Directory.EnumerateDirectories(dir);
            }
            catch (Exception)
            {
                // An unreadable folder is skipped, not the whole wiki.
                continue;
            }
            foreach (var d in dirs)
            {
                var name = Path.GetFileName(d);
                if (name.StartsWith('.'))
                {
                    continue;
                }
                if (IsLink(d))
                {
                    continue;
                }
                stack.Push(d);
            }
            foreach (var f in files)
            {
                var name = Path.GetFileName(f);
                if (name.StartsWith('.') || !name.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                var full = f;
                if (IsLink(f))
                {
                    try
                    {
                        var target = new FileInfo(f).ResolveLinkTarget(true)?.FullName;
                        if (target == null || !Under(root, target))
                        {
                            continue;
                        }
                        full = target;
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                }
                FileInfo info;
                try
                {
                    info = new FileInfo(full);
                    if (!info.Exists)
                    {
                        continue;
                    }
                }
                catch (Exception)
                {
                    continue;
                }
                if (list.Count == MaxPages)
                {
                    truncated = true;
                    return list;
                }
                var rel = Path.GetRelativePath(root, f).Replace(Path.DirectorySeparatorChar, '/');
                list.Add(new Entry(rel, full, info.Length, info.LastWriteTimeUtc));
            }
        }
        list.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return list;
    }

    private static bool IsLink(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // LooksText accepts UTF-8 without a byte-order mark and without control
    // bytes, the way upstream's looksText does: a binary file is not a page.
    private static bool LooksText(byte[] data)
    {
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
        {
            return false;
        }
        var i = 0;
        while (i < data.Length)
        {
            var b = data[i];
            if (b < 0x20 && b != (byte)'\t' && b != (byte)'\n' && b != (byte)'\r' && b != 0x0C)
            {
                return false;
            }
            if (b < 0x80)
            {
                i++;
                continue;
            }
            var n = b >= 0xF0 ? 4 : b >= 0xE0 ? 3 : b >= 0xC0 ? 2 : 0;
            if (n == 0 || i + n > data.Length)
            {
                return false;
            }
            for (var k = 1; k < n; k++)
            {
                if ((data[i + k] & 0xC0) != 0x80)
                {
                    return false;
                }
            }
            i += n;
        }
        return true;
    }

    // Tag names one version of the whole wiki: every page's path, size and
    // time, so an unchanged wiki costs a 304.
    public static string Tag(string root)
    {
        var entries = Entries(root, out _);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var chunk in Parts(root, entries))
        {
            sha.AppendData(chunk);
        }
        return "\"w-" + Convert.ToHexString(sha.GetHashAndReset())[..24].ToLowerInvariant() + "\"";
    }

    private static IEnumerable<byte[]> Parts(string root, List<Entry> entries)
    {
        yield return Encoding.UTF8.GetBytes(root + "\0");
        foreach (var e in entries)
        {
            yield return Encoding.UTF8.GetBytes($"{e.Path}\0{e.Size}\0{e.Time.Ticks}\0");
        }
    }

    // Mime names a media file by its extension, as the page's <img> needs it.
    // The bytes are still sniffed by the caller before they are served.
    public static string Mime(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".avif" => "image/avif",
        ".svg" => "image/svg+xml",
        _ => "",
    };
}