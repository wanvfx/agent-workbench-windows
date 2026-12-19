using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace AgentWorkbench;

// IAgentClient is what the client knows of one engine's protocol: the record
// that sends a message, the answer to a waiting request, and how to tell
// whether a record is a request at all. The Go workbench keeps the same
// knowledge inline in manager.go's receive and replyLocked, one branch per
// agent; here it is one class per agent, so a protocol change touches one
// file (push.go).
internal interface IAgentClient
{
    // Message is the record that sends text as this session's next input: a
    // user record for Claude, turn/start for Codex, session/prompt for agy.
    // The session's options come along, as a tool takes some of them with the
    // message (Codex's sandbox policy).
    JsonNode Message(Session s, string text, IReadOnlyList<JsonObject> images, Options options);

    // Answer replies to a waiting request in the agent's own words.
    // decision is allow, allowAlways, deny or cancel; mode is the permission
    // mode an approved plan continues in (empty otherwise).
    JsonNode Answer(Session s, string requestId, JsonNode request, string decision, string message, JsonNode? answers, string mode);

    // Control is a request the client sends on its own (settings, interrupt).
    JsonNode Control(Session s, string subtype, JsonNode body);

    // Kind says what a request waits for: approval, question or plan; empty
    // when the record is not a request at all.
    string Kind(JsonObject v);
}

// For is the protocol of a session's agent; an unknown name is Claude's, as
// the Go side's default branch is (manager.go).
internal static class Protocols
{
    private static readonly ClaudeProtocol Claude = new();
    private static readonly CodexProtocol Codex = new();
    private static readonly AgyProtocol Agy = new();
    private static readonly DshProtocol Dsh = new();

    public static IAgentClient For(string agent) => agent switch
    {
        "codex" => Codex,
        // OpenCode's `acp` subcommand is the same Agent Client Protocol agy
        // speaks: session/new, session/prompt, session/set_config_option and
        // session/update carry the same shapes, so it shares the reader.
        "agy" or "opencode" => Agy,
        "dsh" => Dsh,
        _ => Claude,
    };

    // Supports says whether this client can drive the agent in a conversation
    // (multi-tool plan 搂5.3). The other installed tools are configuration-only
    // until a protocol adapter for them lands.
    public static bool Supports(string agent) => agent is "claude" or "codex" or "agy" or "opencode" or "codebuddy" or "dsh";

    // Text is one text block of a message, the shape every agent takes.
    public static JsonObject Text(string text) => new() { ["type"] = "text", ["text"] = text };

    // ImageBlock is one image as the agent takes it: base64 with its media
    // type, which is what all three protocols carry.
    public static JsonObject ImageBlock(Uploaded up) => new()
    {
        ["type"] = "image",
        ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = up.Mime, ["data"] = up.Base64 },
    };
}

// ClaudeProtocol is stream-json: a JSON line per record, control requests the
// CLI sends for approvals and questions, control responses back (manager.go's
// Claude branch, and replyLocked's).
internal sealed class ClaudeProtocol : IAgentClient
{
    public JsonNode Message(Session s, string text, IReadOnlyList<JsonObject> images, Options options)
    {
        // claudeContent: text alone is a string; with images it is a list of
        // blocks, image first, then the text (manager.go's claudeContent).
        JsonNode content;
        if (images.Count == 0)
        {
            content = text;
        }
        else
        {
            var blocks = new JsonArray();
            foreach (var img in images)
            {
                blocks.Add(img.DeepClone());
            }
            if (text.Trim().Length > 0)
            {
                blocks.Add(Protocols.Text(text));
            }
            content = blocks;
        }
        return new JsonObject
        {
            ["type"] = "user",
            ["message"] = new JsonObject { ["role"] = "user", ["content"] = content },
            ["parent_tool_use_id"] = null,
            ["session_id"] = s.NativeID,
        };
    }

    public JsonNode Answer(Session s, string requestId, JsonNode request, string decision, string message, JsonNode? answers, string mode)
    {
        var req = Json.Obj(request["request"]);
        // An approved plan leaves plan mode with the permission mode the user
        // picked; the CLI's own ExitPlanMode answers that way (manager.go).
        var body = new JsonObject();
        switch (decision)
        {
            case "allow" or "allowAlways":
                body["behavior"] = "allow";
                body["updatedInput"] = req["input"]?.DeepClone() ?? new JsonObject();
                if (answers != null)
                {
                    body["updatedInput"] = answers.DeepClone();
                }
                if (decision == "allowAlways" && req["permission_suggestions"] is { } ps)
                {
                    body["updatedPermissions"] = ps.DeepClone();
                }
                break;
            case "deny":
                body["behavior"] = "deny";
                body["message"] = message;
                break;
            default:
                // Cancel: deny and end the turn, the CLI's own interrupt of a
                // request (replyLocked cancel).
                body["behavior"] = "deny";
                body["interrupt"] = true;
                body["message"] = message.Length > 0 ? message : "interrupted";
                break;
        }
        if (mode.Length > 0)
        {
            // The plan's own input, plus the mode it continues in.
            var input = Json.Obj(body["updatedInput"]?.DeepClone());
            input["mode"] = mode;
            body["updatedInput"] = input;
        }
        return new JsonObject
        {
            ["type"] = "control_response",
            ["response"] = new JsonObject { ["subtype"] = "success", ["request_id"] = requestId, ["response"] = body },
        };
    }

    public JsonNode Control(Session s, string subtype, JsonNode body) => new JsonObject
    {
        ["type"] = "control_request",
        ["request_id"] = "ctl:" + Id.Next(),
        ["request"] = new JsonObject { ["subtype"] = subtype, ["request"] = body },

    };

    public string Kind(JsonObject v) => Json.Str(v["type"]) == "control_request"
        ? Json.Str(Json.Obj(v["request"])["subtype"]) switch
        {
            "can_use_tool" => Json.Str(Json.Obj(v["request"])["tool_name"]) == "AskUserQuestion" ? "question" : "approval",
            "elicitation" => "question",
            _ => "approval",
        }
        : "";
}

// CodexProtocol is app-server's JSON-RPC: turn/* to run, thread/* to start
// and resume, and server-initiated requests for approvals and questions
// (manager.go's Codex branch).
internal sealed class CodexProtocol : IAgentClient
{
    public JsonNode Message(Session s, string text, IReadOnlyList<JsonObject> images, Options options)
    {
        var input = new JsonArray();
        foreach (var img in images)
        {
            input.Add(img.DeepClone());
        }
        input.Add(Protocols.Text(text));
        var param = new JsonObject { ["threadId"] = s.NativeID, ["input"] = input };
        // The permission choice is Codex's sandbox policy (read-only,
        // workspace-write, danger-full-access): sent with the turn so it
        // takes effect, as the CLI's own --sandbox does.
        var permissions = options.Permissions;
        if (permissions.Length > 0)
        {
            param["sandboxPolicy"] = CodexSandbox(permissions);
        }
        return new JsonObject
        {
            ["id"] = "turn:" + Id.Next(),
            ["method"] = "turn/start",
            ["params"] = param,
        };
    }

    // CodexSandbox is a sandbox policy in app-server's shape: a mode, with
    // workspace-write allowing writes under the working directory.
    public static JsonObject CodexSandbox(string permissions)
    {
        var mode = permissions switch
        {
            "read-only" => "read-only",
            "danger-full-access" => "danger-full-access",
            _ => "workspace-write",
        };
        var policy = new JsonObject { ["mode"] = mode };
        if (mode == "workspace-write")
        {
            policy["writableRoots"] = new JsonArray();
        }
        return policy;
    }

    public JsonNode Answer(Session s, string requestId, JsonNode request, string decision, string message, JsonNode? answers, string mode)
    {
        // decision is a string or an object, by request kind; the workspace
        // profile choice is the object form (manager.go replyLocked).
        JsonNode? decisionNode = decision switch
        {
            "allow" => "accept",
            "allowAlways" => "acceptForSession",
            "deny" => "decline",
            _ => "cancel",
        };
        return new JsonObject
        {
            ["id"] = requestId,
            ["result"] = new JsonObject { ["decision"] = decisionNode },
        };
    }

    public JsonNode Control(Session s, string subtype, JsonNode body) => new JsonObject
    {
        ["id"] = subtype + ":" + Id.Next(),
        ["method"] = subtype,
        ["params"] = body,
    };

    public string Kind(JsonObject v) => Json.Str(v["method"]) switch
    {
        "item/commandExecution/requestApproval" or "item/fileChange/requestApproval" or "item/permissions/requestApproval" => "approval",
        "item/tool/requestUserInput" or "mcpServer/elicitation/request" => "question",
        _ => "",
    };
}

// AgyProtocol is ACP's JSON-RPC: session/prompt per turn, another prompt as a
// steer, and permission or question requests from the server (agy.go,
// steer.go's prompt ordering).
internal sealed class AgyProtocol : IAgentClient
{
    public JsonNode Message(Session s, string text, IReadOnlyList<JsonObject> images, Options options)
    {
        var prompt = new JsonArray();
        foreach (var img in images)
        {
            prompt.Add(img.DeepClone());
        }
        prompt.Add(Protocols.Text(text));
        return new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = "turn:" + Id.Next(),
            ["method"] = "session/prompt",
            ["params"] = new JsonObject { ["sessionId"] = s.NativeID, ["prompt"] = prompt },
        };
    }

    public JsonNode Answer(Session s, string requestId, JsonNode request, string decision, string message, JsonNode? answers, string mode)
    {
        // agy names its own options; the answer picks one (agy.go's
        // allowOption), and a question sends the form back filled.
        var options = Json.List(Json.Obj(request["params"])["options"]);
        var want = decision switch
        {
            "allow" => "allow_once",
            "allowAlways" => "allow_always",
            _ => "reject_once",
        };
        if (Json.Str(request["method"]) == "elicitation/create")
        {
            return new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = requestId,
                ["result"] = new JsonObject
                {
                    ["action"] = decision == "allow" ? "accept" : "decline",
                    ["content"] = answers?.DeepClone() ?? new JsonObject(),
                },
            };
        }
        if (decision == "cancel")
        {
            return new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = requestId,
                ["result"] = new JsonObject { ["outcome"] = "cancelled", ["optionId"] = "" },
            };
        }
        var chosen = "";
        for (var i = 0; i < options.Count; i++)
        {
            var o = Json.Obj(options[i]);
            if (Json.Str(o["kind"]) == want || Json.Str(o["optionId"]) == want)
            {
                chosen = Json.Str(o["optionId"]);
                break;
            }
        }
        // Only an option agy offered: an id it does not know could be read as
        // another choice. Without one to reject with, a deny cancels; without
        // one to allow with, the user has to deny or cancel it.
        if (chosen.Length == 0)
        {
            if (decision == "deny")
            {
                return new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = requestId,
                    ["result"] = new JsonObject { ["outcome"] = "cancelled", ["optionId"] = "" },
                };
            }
            throw new InvalidOperationException("the agent offered no option to allow this; deny or cancel it");
        }
        return new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = requestId,
            ["result"] = new JsonObject
            {
                ["outcome"] = "selected",
                ["optionId"] = chosen,
            },
        };
    }

    public JsonNode Control(Session s, string method, JsonNode body) => new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = method + ":" + Id.Next(),
        ["method"] = method,
        ["params"] = body,
    };

    public string Kind(JsonObject v) => Json.Str(v["method"]) switch
    {
        "session/request_permission" => "approval",
        "elicitation/create" => "question",
        _ => "",
    };
}

// Id makes the ids the protocols carry: a uuid for a turn, a short token for
// a control request, the same shapes the Go side sends.
internal static class Id
{
    public static string Next() => Guid.NewGuid().ToString("N");
}
