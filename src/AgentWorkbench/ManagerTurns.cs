using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace AgentWorkbench;

// Manager, part three: the turn. A message starts one (or joins the running
// one as a steer), the engine's records arrive in OnMessage, and the turn ends
// at the CLI's own end-of-turn record: Claude's result, Codex's
// turn/completed, agy's answer to the last prompt (manager.go's receive).
internal sealed partial class Manager
{
    // Send is one message from the page: a turn when the session is idle,
    // queued behind the running turn when the agent refuses to take it in
    // mid-turn, and a steer into the running turn when it does (steer.go).
    public async Task<SteerResult> Send(string id, string text, IReadOnlyList<string>? images, bool queue, bool steer, bool now = false, string tag = "")
    {
        var pics = Uploaded.Load(images ?? []);
        if (string.IsNullOrWhiteSpace(text) && pics.Count == 0)
        {
            throw new ArgumentException("a message is empty");
        }
        var r = await Start(id).ConfigureAwait(false);
        if (r == null)
        {
            throw new InvalidOperationException("the engine did not start; see the session's errors");
        }
        // An ACP engine names the session only when session/new answers. A
        // prompt sent before that carries an empty session id and is dropped
        // (OpenCode rejects it; agy tolerates it), so wait for readiness.
        if (!r.Ready && r.Session.Agent is "agy" or "opencode")
        {
            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (!r.Ready && DateTime.UtcNow < deadline)
            {
                if (r.Session.Status == "error")
                {
                    break;
                }
                await Task.Delay(200).ConfigureAwait(false);
            }
            if (!r.Ready && r.Session.Status == "error")
            {
                throw new InvalidOperationException("the engine did not start; see the session's errors");
            }
        }
        lock (mu)
        {
            if (r.Turn && steer && r.Session.Agent != "dsh")
            {
                Emit(r.Session.ID, "user", UserShown(text, pics, new JsonObject { ["steered"] = true }));
                SendPrompt(r, text, pics);
                if (tag.Length > 0)
                {
                    r.SteeredTags.Add(tag);
                    _ = Task.Run(() => AgentMessages.MessageStarted(this, tag));
                }
                return new SteerResult(true, false, false, "");
            }
            if (r.Turn || r.Pending.Count > 0 || queue)
            {
                EnqueueLocked(r, text, pics, tag);
                return new SteerResult(false, true, false, r.Pending.Count > 0 ? "the agent is answering a request" : "the turn is running");
            }
            Emit(r.Session.ID, "user", UserShown(text, pics, new JsonObject()));
            r.Reply = "";
            r.TurnTag = tag;
            r.SteeredTags.Clear();
            BeginTurn(r);
            if (tag.Length > 0) _ = Task.Run(() => AgentMessages.MessageStarted(this, tag));
            if (r.Session.Agent == "dsh")
            {
                // DeepSeek Harness: one headless process per message.
                DshStartTurn(r, text);
            }
            else
            {
                SendPrompt(r, text, pics);
            }
            return new SteerResult(false, false, true, "");
        }
    }

    // SendPrompt sends one prompt and, for the ACP engines, remembers its id:
    // their turn ends when the last prompt's answer arrives, and an id that
    // was never recorded made every answer look like a steer's (agy and
    // OpenCode both kept running after replying).
    private void SendPrompt(Runtime r, string text, List<Uploaded> pics)
    {
        var message = Protocols.For(r.Session.Agent).Message(r.Session, text, Blocks(pics), r.Options);
        if (r.Session.Agent is "agy" or "opencode")
        {
            var id = Json.Str(message["id"]);
            if (id.StartsWith("turn:", StringComparison.Ordinal))
            {
                r.AgyPrompts.Add(id);
            }
        }
        r.Proc!.Input(message);
    }

    // DshStartTurn runs one DeepSeek headless task for a message:
    //   node bin.js headless --json [--session-id <native>] <text>
    // Its stdout is newline-delimited JSON events; "final" (or the process
    // exiting) ends the turn (ManagerReceive.DshRecord).
    private void DshStartTurn(Runtime r, string text)
    {
        var run = r.Session.Run ?? Agents.RunFor("dsh");
        if (run == null || !DshCli.Available)
        {
            Emit(r.Session.ID, "error", new JsonObject { ["message"] = "the dsh CLI was not found (install DeepSeek Harness or set DSH_INSTALL_DIR)" });
            EndTurn(r, true);
            return;
        }
        try
        {
            DirectProcess? started = null;
            // DSH takes its model keys from environment variables its CC
            // Switch providers name (apiKeyEnv); the desktop app starts it
            // with them, and so does this client.
            var keys = CcSwitch.EnvKeys("dsh");
            started = DirectProcess.Start(
                run.Binary, DshCli.Args(r.Session, text, r.Options.Permissions, r.Options.Mode), r.Session.Cwd, run.Env,
                AgentRoutes.WithEnv(keys.Count > 0 ? keys : null, r.Session.ID),
                msg => OnMessage(r, msg),
                err => OnExit(r, err, started));
            r.Proc = started;
            // The task goes on stdin (the "-" argument): a command line cannot
            // carry every character a message may hold.
            started.WriteText(text);
        }
        catch (Exception ex)
        {
            Emit(r.Session.ID, "error", new JsonObject { ["message"] = ex.Message });
            EndTurn(r, true);
        }
    }

    private static List<JsonObject> Blocks(List<Uploaded> pics)
    {
        var list = new List<JsonObject>();
        foreach (var up in pics)
        {
            list.Add(Protocols.ImageBlock(up));
        }
        return list;
    }

    // UserShown is a sent message as the page shows it at once: the images by
    // their address, never their bytes (events are kept).
    private static JsonObject UserShown(string text, List<Uploaded> pics, JsonObject more)
    {
        var v = new JsonObject { ["text"] = text };
        if (pics.Count > 0)
        {
            var urls = new JsonArray();
            foreach (var up in pics)
            {
                urls.Add("/api/uploads/" + up.ID);
            }
            v["images"] = urls;
        }
        foreach (var kv in more)
        {
            v[kv.Key] = kv.Value?.DeepClone();
        }
        return v;
    }

    private void BeginTurn(Runtime r)
    {
        r.Turn = true;
        r.Interrupted = false;
        r.StopAsked = false;
        r.DshFinal = false;
        r.DshSawText = false;
        r.AgyDeltaChan = "";
        r.AgyPrompts.Clear();
        r.Session.Status = "running";
        r.Last = DateTime.UtcNow;
        Store.Save(r.Session);
        Emit(r.Session.ID, "status", r.Session.ToJson());
        Emit(r.Session.ID, "turn_started", new JsonObject());
    }

    // EndTurn is the CLI's end of a turn: the last reply is kept for a
    // routine's report, the queue goes on unless the turn failed, and the
    // session is idle again (manager.go turnEnded).
    private void EndTurn(Runtime r, bool failed)
    {
        if (!r.Turn)
        {
            return;
        }
        r.Turn = false;
        r.TurnId = "";
        // The context the turn left: a continuous assistant's topic turns
        // over once a turn leaves its context past the limit (queue.go's
        // turnEnded → assistantTurnEnded).
        if (r.ContextWindow > 0)
        {
            var used = r.ContextUsed;
            var window = r.ContextWindow;
            var cwd = r.Session.Cwd;
            var ended = r.Session.ID;
            _ = Task.Run(() => AssistantTopics.TurnEnded(this, ended, cwd, used, window));
        }
        r.Session.Status = failed ? "idle" : "idle";
        r.Last = DateTime.UtcNow;
        Store.Save(r.Session);
        Emit(r.Session.ID, "status", r.Session.ToJson());
        // The messages this turn handled, and its last words for the fallback
        // (queue.go's turn end): a receiver that never replies has them
        // forwarded to the sender.
        var handled = new List<string>();
        foreach (var tag in new[] { r.TurnTag }.Concat(r.SteeredTags))
        {
            if (tag.StartsWith("msg:", StringComparison.Ordinal)) handled.Add(tag["msg:".Length..]);
            else if (tag.StartsWith("rep:", StringComparison.Ordinal)) handled.Add(tag["rep:".Length..]);
        }
        var words = r.Reply;
        var wasTagged = r.TurnTag.Length > 0 || r.SteeredTags.Count > 0;
        var selfTurn = r.SelfTurn;
        r.TurnTag = "";
        r.SteeredTags.Clear();
        if (wasTagged || selfTurn)
        {
            _ = Task.Run(() => AgentMessages.NoteLastWords(this, r.Session.ID, words, failed ? "the turn failed" : "", handled, selfTurn));
        }
        if (failed)
        {
            // A failed turn pauses the queue: the next message would fail the
            // same way (queue.go).
            r.QueuePaused = r.Queue.Count > 0;
            Emit(r.Session.ID, "queue", new JsonObject { ["items"] = Items(r), ["paused"] = r.QueuePaused });
            return;
        }
        _ = Dispatch(r);
    }

    private async Task Dispatch(Runtime r)
    {
        while (true)
        {
            Queued next;
            lock (mu)
            {
                if (r.Queue.Count == 0 || r.QueuePaused || r.Turn)
                {
                    return;
                }
                next = r.Queue[0];
                r.Queue.RemoveAt(0);
                Emit(r.Session.ID, "queue", new JsonObject { ["items"] = Items(r), ["paused"] = r.QueuePaused });
            }
            try
            {
                await Send(r.Session.ID, next.Text, next.Images, false, false, tag: next.Tag).ConfigureAwait(false);
                return;
            }
            catch (Exception ex)
            {
                lock (mu)
                {
                    // Back to the front, and paused: nothing else goes out on a
                    // send that failed (queue.go dispatchQueued).
                    r.Queue.Insert(0, next);
                    r.QueuePaused = true;
                    Emit(r.Session.ID, "error", new JsonObject { ["message"] = ex.Message });
                    Emit(r.Session.ID, "queue", new JsonObject { ["items"] = Items(r), ["paused"] = true });
                }
                return;
            }
        }
    }

    private static JsonArray Items(Runtime r)
    {
        var items = new JsonArray();
        foreach (var q in r.Queue)
        {
            items.Add(q.ToJson());
        }
        return items;
    }

    private void EnqueueLocked(Runtime r, string text, List<Uploaded> pics, string tag)
    {
        if (r.Queue.Count >= QueueLimit)
        {
            throw new InvalidOperationException($"the queue holds {QueueLimit} messages; wait for the turn");
        }
        var q = new Queued { ID = Id.Next(), Text = text, Images = [.. pics.Select(p => p.ID)], Tag = tag };
        r.Queue.Add(q);
        Emit(r.Session.ID, "queue", new JsonObject { ["items"] = Items(r), ["paused"] = r.QueuePaused });
    }

    private const int QueueLimit = 20;

    // RemoveQueued takes a queued message out, by id.
    public void RemoveQueued(string id, string qid)
    {
        string removedTag = "";
        string sessionId = "";
        lock (mu)
        {
            if (Find(id) is not { } r)
            {
                return;
            }
            removedTag = r.Queue.FirstOrDefault(q => q.ID == qid)?.Tag ?? "";
            sessionId = r.Session.ID;
            r.Queue.RemoveAll(q => q.ID == qid);
            Emit(r.Session.ID, "queue", new JsonObject { ["items"] = Items(r), ["paused"] = r.QueuePaused });
        }
        if (removedTag.Length > 0)
        {
            _ = Task.Run(() => AgentMessages.EndTagged(this, removedTag, sessionId, "the user removed it from the queue"));
        }
    }

    // ResumeQueue lets a paused queue go on (the user's own click).
    public async Task ResumeQueue(string id)
    {
        Runtime r;
        lock (mu)
        {
            r = Find(id) ?? throw new ArgumentException("no such session: " + id);
            r.QueuePaused = false;
            Emit(r.Session.ID, "queue", new JsonObject { ["items"] = Items(r), ["paused"] = false });
        }
        await Dispatch(r).ConfigureAwait(false);
    }

    // Interrupt ends the running turn, in the agent's own words.
    public void Interrupt(string id)
    {
        lock (mu)
        {
            if (Find(id) is not { } r || r.Proc == null)
            {
                return;
            }
            r.Interrupted = true;
            if (r.Session.Agent == "dsh")
            {
                // One headless process per message: stopping it ends the turn.
                r.Proc.Stop();
                EndTurn(r, false);
                return;
            }
            switch (r.Session.Agent)
            {
                case "codex":
                    if (r.TurnId.Length == 0)
                    {
                        // Codex names its turn after the start; the stop goes
                        // out on turn/started (manager.go).
                        r.StopAsked = true;
                        break;
                    }
                    r.Proc.Input(Protocols.For("codex").Control(r.Session, "turn/interrupt", new JsonObject { ["threadId"] = r.Session.NativeID, ["turnId"] = r.TurnId }));
                    break;
                case "agy":
                    r.Proc.Input(Protocols.For("agy").Control(r.Session, "session/cancel", new JsonObject { ["sessionId"] = r.Session.NativeID }));
                    break;
                default:
                    r.Proc.Input(new JsonObject { ["type"] = "control_request", ["request_id"] = "interrupt:" + Id.Next(), ["request"] = new JsonObject { ["subtype"] = "interrupt" } });
                    break;
            }
        }
    }

    // DismissPlan says the user decided about a plan the page showed; the
    // agent is not told, it only stops counting as waiting (manager.go
    // DismissPlan).
    public void DismissPlan(string id)
    {
        lock (mu)
        {
            if (Find(id) is not { } r)
            {
                return;
            }
            if (r.Session.Attention == "plan")
            {
                r.Session.Attention = "";
                Store.Save(r.Session);
                Emit(r.Session.ID, "status", r.Session.ToJson());
            }
        }
    }

    // SetOptions changes a session's settings; each agent takes them in its
    // own records (options.go, telemetry.go).
    public Options SetOptions(string id, Options o)
    {
        lock (mu)
        {
            var r = Find(id) ?? throw new ArgumentException("no such session: " + id);
            r.Options = o;
            Store.Set("options:" + r.Session.Key, o.ToJson().ToJsonString());
            ApplyOptions(r);
            return r.Options;
        }
    }

    public Options OptionsOf(string id)
    {
        lock (mu)
        {
            return Find(id)?.Options ?? new Options();
        }
    }

    private void ApplyOptions(Runtime r)
    {
        if (r.Proc == null || !r.Ready)
        {
            return;
        }
        // DeepSeek Harness runs one headless process per message: its settings
        // go on that command line (DshCli.Args takes the permission preset),
        // so there is no live engine to send them to.
        if (r.Session.Agent == "dsh")
        {
            return;
        }
        var s = r.Session;
        var o = r.Options;
        switch (s.Agent)
        {
            case "codex":
                if (o.Model.Length > 0 || o.Effort.Length > 0)
                {
                    r.Effective = r.Effective.With(o);
                }
                break;
            case "opencode":
                // OpenCode names its own config ids: model, effort and mode
                // (build/plan). It has no permission option, so none is sent.
                // Its models come from its service and rotate, so a saved one
                // may be gone: saying so beats letting the CLI refuse it every
                // turn, with the page still showing the name.
                if (o.Model.Length > 0)
                {
                    var roster = ToolModels.Models("opencode");
                    if (roster.Count > 0 && !roster.Exists(m => string.Equals(m.Id, o.Model, StringComparison.Ordinal)))
                    {
                        Emit(r.Session.ID, "error", new JsonObject
                        {
                            ["message"] = $"the model {o.Model} is no longer offered by opencode; pick another",
                        });
                        r.Effective.Model = "";
                    }
                    else
                    {
                        r.Proc.Input(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = "set_model:" + Id.Next(), ["method"] = "session/set_config_option", ["params"] = new JsonObject { ["sessionId"] = s.NativeID, ["configId"] = "model", ["value"] = o.Model } });
                    }
                }
                if (o.Effort.Length > 0)
                {
                    r.Proc.Input(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = "set_effort:" + Id.Next(), ["method"] = "session/set_config_option", ["params"] = new JsonObject { ["sessionId"] = s.NativeID, ["configId"] = "effort", ["value"] = o.Effort } });
                }
                if (o.Mode.Length > 0)
                {
                    r.Proc.Input(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = "set_mode:" + Id.Next(), ["method"] = "session/set_config_option", ["params"] = new JsonObject { ["sessionId"] = s.NativeID, ["configId"] = "mode", ["value"] = o.Mode } });
                }
                break;
            case "agy":
                if (o.Model.Length > 0)
                {
                    r.Proc.Input(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = "set_model:" + Id.Next(), ["method"] = "session/set_config_option", ["params"] = new JsonObject { ["sessionId"] = s.NativeID, ["configId"] = "model", ["value"] = o.Model } });
                }
                if (o.Effort.Length > 0)
                {
                    r.Proc.Input(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = "set_effort:" + Id.Next(), ["method"] = "session/set_config_option", ["params"] = new JsonObject { ["sessionId"] = s.NativeID, ["configId"] = "thought_level", ["value"] = o.Effort } });
                }
                // agy's mode and permission are its own words: --mode takes
                // accept-edits, auto, plan; a permission is the same choice
                // under its config id.
                if (o.Mode.Length > 0)
                {
                    r.Proc.Input(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = "set_mode:" + Id.Next(), ["method"] = "session/set_config_option", ["params"] = new JsonObject { ["sessionId"] = s.NativeID, ["configId"] = "mode", ["value"] = o.Mode } });
                }
                if (o.Permissions.Length > 0)
                {
                    r.Proc.Input(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = "set_perm:" + Id.Next(), ["method"] = "session/set_config_option", ["params"] = new JsonObject { ["sessionId"] = s.NativeID, ["configId"] = "permission", ["value"] = AgyPermission(o.Permissions) } });
                }
                break;
            default:
                if (o.Model.Length > 0)
                {
                    r.Proc.Input(new JsonObject { ["type"] = "control_request", ["request_id"] = "model:" + Id.Next(), ["request"] = new JsonObject { ["subtype"] = "set_model", ["model"] = o.Model } });
                }
                if (o.Permissions.Length > 0)
                {
                    r.Proc.Input(new JsonObject { ["type"] = "control_request", ["request_id"] = "mode:" + Id.Next(), ["request"] = new JsonObject { ["subtype"] = "set_permission_mode", ["mode"] = o.Mode == "plan" ? "plan" : ClaudeMode(o.Permissions) } });
                }
                break;
        }
    }

    // ClaudeMode is the CLI's name for a permission choice. Claude and
    // CodeBuddy take the same six values, so the id passes through unchanged;
    // the older names the page used are mapped for a saved setting.
    public static string ClaudeMode(string permissions) => permissions switch
    {
        "full-access" => "bypassPermissions",
        "read-only" => "plan",
        _ => permissions,
    };

    // AgyPermission is Antigravity's name for a permission choice: the same
    // vocabulary as its --mode, with the two the CLI does not have folded to
    // their nearest.
    public static string AgyPermission(string permissions) => permissions switch
    {
        "dontAsk" => "auto",
        "bypassPermissions" => "auto",
        "acceptEdits" => "accept-edits",
        _ => permissions,
    };

    // Reply answers a waiting request: the decision in the agent's own words,
    // the request removed, and the session back to running or idle
    // (replyLocked).
    public void Reply(string id, string requestId, string decision, string message, JsonNode? answers, string mode)
    {
        lock (mu)
        {
            if (Find(id) is not { } r || !r.Pending.TryGetValue(requestId, out var request))
            {
                throw new ArgumentException("no such request; it may have been answered already");
            }
            if (decision.Length == 0)
            {
                decision = "deny";
            }
            // agy's questions (elicitation/create) are all-or-nothing: a
            // question left blank reaches agy as "User Skipped", which reads
            // as an answer the user never gave. Accept only when every one is
            // answered (by an option or by its free-text "Other").
            if (decision == "allow" && r.Session.Agent == "agy"
                && Json.Str(request["method"]) == "elicitation/create"
                && AgyUnanswered(request, answers) > 0)
            {
                throw new ArgumentException("answer every question, or decline");
            }
            r.Proc!.Input(Protocols.For(r.Session.Agent).Answer(r.Session, requestId, request, decision, message, answers, mode));
            r.Pending.Remove(requestId);
            Emit(r.Session.ID, "approval_resolved", new JsonObject { ["id"] = requestId, ["decision"] = decision });
            if (decision == "cancel" && r.Session.Agent == "codex")
            {
                r.Interrupted = true;
                r.Proc.Input(Protocols.For("codex").Control(r.Session, "turn/interrupt", new JsonObject { ["threadId"] = r.Session.NativeID, ["turnId"] = r.TurnId }));
            }
            r.Session.Status = r.Turn ? "running" : "idle";
            r.Session.Attention = AttentionOf(r);
            Store.Save(r.Session);
            Emit(r.Session.ID, "status", r.Session.ToJson());
        }
    }

    // AgyUnanswered counts the questions of agy's elicitation/create that an
    // accept leaves empty: each property of the form's schema (a question's
    // free-text "Other" field, qN_other, belongs to its question qN) must
    // hold a non-blank string, a non-empty array, or be boolean.
    private static int AgyUnanswered(JsonObject request, JsonNode? answers)
    {
        var props = Json.Obj(Json.Obj(Json.Obj(request["params"])["requestedSchema"])["properties"]);
        var given = Json.Obj(answers);
        var n = 0;
        foreach (var kv in props)
        {
            if (kv.Key.EndsWith("_other", StringComparison.Ordinal)
                && props.ContainsKey(kv.Key[..^"_other".Length]))
            {
                continue;
            }
            if (!AgyFilled(given[kv.Key]) && !AgyFilled(given[kv.Key + "_other"]))
            {
                n++;
            }
        }
        return n;
    }

    private static bool AgyFilled(JsonNode? v)
    {
        if (v == null)
        {
            return false;
        }
        if (v is JsonValue val)
        {
            return val.GetValueKind() switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined => false,
                JsonValueKind.String => val.GetValue<string>().Trim().Length > 0,
                JsonValueKind.Array => val.GetValue<JsonArray>().Count > 0,
                _ => true,
            };
        }
        if (v is JsonArray arr)
        {
            return arr.Count > 0;
        }
        return true;
    }

    // AttentionOf is what the session waits for from the user: a plan first,
    // then a question, then an approval (attention.go).
    public static string AttentionOf(Runtime r)
    {
        var question = false;
        foreach (var v in r.Pending.Values)
        {
            switch (Protocols.For(r.Session.Agent).Kind(v))
            {
                case "plan":
                    return "plan";
                case "question":
                    question = true;
                    break;
                case "approval":
                    return question ? "question" : "approval";
            }
        }
        return question ? "question" : "";
    }
}
