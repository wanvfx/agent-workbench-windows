using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace AgentWorkbench;

// Uploaded is an image the page added to a message, kept once by its content
// so the same picture sent twice costs one file (uploads.go). The event that
// shows the message carries its address, never its bytes: events are kept a
// week, and a 4 MB screenshot in each one would fill the database.
internal sealed class Uploaded
{
    public required string ID { get; init; }
    public required string Mime { get; init; }
    public required string Base64 { get; init; }

    public string Path => System.IO.Path.Combine(Paths.UploadsDir, ID);

    // Save writes the bytes of an image, at most uploadMax, and answers its
    // id: the SHA-256 of the content, so re-sending it is free.
    public static Uploaded Save(byte[] data)
    {
        if (data.Length == 0)
        {
            throw new ArgumentException("an image is empty");
        }
        if (data.Length > uploadMax)
        {
            throw new ArgumentException($"an image can be at most {uploadMax >> 20} MB");
        }
        var mime = Sniff(data);
        if (mime.Length == 0)
        {
            throw new ArgumentException("not an image the page can paste: PNG, JPEG, GIF or WebP");
        }
        var id = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant()[..32];
        var path = System.IO.Path.Combine(Paths.UploadsDir, id);
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Paths.UploadsDir);
            File.WriteAllBytes(path, data);
        }
        return new Uploaded { ID = id, Mime = mime, Base64 = Convert.ToBase64String(data) };
    }

    // SaveFile keeps any file the composer was given (a document, a log), not
    // only an image: the reply names it by id, and the page downloads it back.
    public static Uploaded SaveFile(byte[] data, string name)
    {
        if (data.Length == 0)
        {
            throw new ArgumentException("a file is empty");
        }
        var id = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant()[..32];
        Directory.CreateDirectory(Paths.UploadsDir);
        var path = System.IO.Path.Combine(Paths.UploadsDir, id);
        if (!File.Exists(path))
        {
            File.WriteAllBytes(path, data);
        }
        // The name rides beside the bytes so a download keeps it.
        var safe = string.Concat((name ?? "file").Split(System.IO.Path.GetInvalidFileNameChars()));
        if (safe.Length > 0)
        {
            File.WriteAllText(path + ".name", safe);
        }
        return new Uploaded
        {
            ID = id,
            Mime = Sniff(data) is { Length: > 0 } m ? m : "application/octet-stream",
            Base64 = Convert.ToBase64String(data),
        };
    }

    // Load reads one back, by id; null when it is gone.
    public static Uploaded? Load(string id)
    {
        if (id.Length != 32 || !IsHex(id))
        {
            return null;
        }
        var path = System.IO.Path.Combine(Paths.UploadsDir, id);
        try
        {
            var data = File.ReadAllBytes(path);
            return new Uploaded { ID = id, Mime = Sniff(data), Base64 = Convert.ToBase64String(data) };
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static List<Uploaded> Load(IEnumerable<string> ids)
    {
        var list = new List<Uploaded>();
        foreach (var id in ids)
        {
            if (Load(id) is { } up)
            {
                list.Add(up);
            }
        }
        return list;
    }

    private const int uploadMax = 5 * 1024 * 1024 * 3 / 4;

    private static bool IsHex(string s)
    {
        foreach (var c in s)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return false;
            }
        }
        return true;
    }

    // Sniff names the image by its first bytes, never by its extension: an
    // SVG or HTML renamed .png is not an image here (server.go's media).
    public static string Sniff(byte[] b)
    {
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G')
        {
            return "image/png";
        }
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)
        {
            return "image/jpeg";
        }
        if (b.Length >= 6 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F')
        {
            return "image/gif";
        }
        if (b.Length >= 12 && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P')
        {
            return "image/webp";
        }
        return "";
    }
}
