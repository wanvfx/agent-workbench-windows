using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// value returns the shape a native record uses everywhere: objects are
// JsonObject, lists JsonArray, text string, numbers double. The Go code reads
// map[string]any with the same helpers, so a record read here looks the same
// as one read there (native.go, obj/str/num).
internal static class Json
{
    public static readonly JsonSerializerOptions Write = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static JsonObject Obj(JsonNode? v) => v as JsonObject ?? new JsonObject();
    public static JsonArray List(JsonNode? v) => v as JsonArray ?? new JsonArray();

    public static string Str(JsonNode? v) => v switch
    {
        null => "",
        JsonValue x when x.GetValueKind() == JsonValueKind.String => x.GetValue<string>(),
        JsonValue x when x.GetValueKind() == JsonValueKind.Number => x.ToJsonString(),
        JsonValue x when x.GetValueKind() == JsonValueKind.True => "true",
        JsonValue x when x.GetValueKind() == JsonValueKind.False => "false",
        _ => "",
    };

    public static double Num(JsonNode? v)
    {
        if (v is not JsonValue x || x.GetValueKind() != JsonValueKind.Number) return 0;
        // A node made in code (not parsed) may hold an int or a long.
        if (x.TryGetValue<double>(out var d)) return d;
        if (x.TryGetValue<long>(out var l)) return l;
        if (x.TryGetValue<int>(out var i)) return i;
        if (x.TryGetValue<decimal>(out var m)) return (double)m;
        return 0;
    }

    public static bool Bool(JsonNode? v) => v is JsonValue x && x.GetValueKind() == JsonValueKind.True;

    // Parse reads one line of a native record; a line that is not JSON is
    // null, and the caller logs it once by shape (claude_records.go does the
    // same).
    public static JsonObject? Parse(string line)
    {
        if (line.Length == 0)
        {
            return null;
        }
        try
        {
            return JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string Dump(JsonNode? v) => v?.ToJsonString(Write) ?? "null";

    public static void WriteLine(StreamWriter w, JsonNode? v)
    {
        w.WriteLine(Dump(v));
        w.Flush();
    }
}
