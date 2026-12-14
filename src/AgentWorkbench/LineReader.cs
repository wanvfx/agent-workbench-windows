using System;
using System.IO;
using System.Text;

namespace AgentWorkbench;

// LineReader reads newline-delimited output of any length, like StreamReader's
// ReadLine without its line limit. Engines and app-servers can write a single
// record of tens of megabytes (a page of Codex turns carries every generated
// image as base64), and a capped reader would stop at it, losing the record
// and everything after (lines.go: the same reason, the same shape).
//
// The pump owns it: the engine's reader thread calls Next, and only that
// thread touches the buffered bytes.
internal sealed class LineReader(Stream stream)
{
    private readonly byte[] buf = new byte[64 * 1024];
    private int pos;
    private int len;
    private bool eof;
    private bool ended;

    // Next blocks for the next line without its ending; null at the end of
    // the stream. The last line of a stream with no final newline is a line.
    public string? Next()
    {
        if (ended)
        {
            return null;
        }
        var line = new MemoryStream(1024);
        while (true)
        {
            if (pos >= len)
            {
                if (eof)
                {
                    ended = true;
                    return Text(line);
                }
                len = stream.Read(buf, 0, buf.Length);
                pos = 0;
                if (len <= 0)
                {
                    eof = true;
                    continue;
                }
            }
            var b = buf[pos++];
            if (b == (byte)'\n')
            {
                return Text(line);
            }
            line.WriteByte(b);
        }
    }

    private static string? Text(MemoryStream line)
    {
        var n = (int)line.Length;
        var bytes = line.GetBuffer();
        if (n > 0 && bytes[n - 1] == (byte)'\r')
        {
            n--;
        }
        return n == 0 ? (line.Length == 0 ? null : "") : Encoding.UTF8.GetString(bytes, 0, n);
    }
}
