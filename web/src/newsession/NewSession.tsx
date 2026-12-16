import { useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import { ArrowUp, ChevronDown, Loader2 } from "lucide-react";
import { Button } from "../components/ui/button";
import { NewSessionOptions, type Options } from "../AgentControls";
import { api } from "../lib/api";
import { randomUUID } from "../lib/uuid";
import { newlineKey } from "../lib/newline";
import {
  shortPath,
  waitingCard,
  type Prefs,
  type Session,
} from "../sidebar/tree";
import { ProjectPicker } from "./ProjectPicker";
import { AgentIcon } from "../components/AgentIcon";
import { recentProjects } from "./recent";
import { pastedImages, useAttachments } from "../composer/attachments";
import { useComposerInbox } from "../composer/inbox";
import {
  AddFiles,
  AttachmentStrip,
  useFileDrop,
} from "../composer/AttachmentStrip";
import type { ViewItem } from "../transcript/media";
import {
  agentsOf,
  assistantsChanged,
  MAIN_ACTIONS,
  MAIN_STARTERS,
  type Assistant,
} from "../lib/assistants";
import { OPTION_KEYS } from "../agentOptions";
import {
  AGENTS_CHANGED_EVENT,
  agentIds,
  cachedAgentsView,
  keepAgentsView,
  type AgentsView,
  type AgentId,
} from "../lib/agents";
import { QuickStart } from "../assistants/QuickStart";
import { AssistantHome } from "../assistants/lazy";
import { CommandMenu } from "../composer/CommandMenu";
import {
  snippetItems,
  snippetList,
  snippetRoute,
  snippetTrigger,
  type Snippet,
} from "../composer/snippets";
import { useI18n } from "../i18n";

type Agent = string;
const STORE = "workbench-new";

function remembered(): { agent?: Agent; cwd?: string } {
  try {
    return JSON.parse(localStorage.getItem(STORE) || "{}");
  } catch {
    return {};
  }
}

// Start a session in place, like a new chat: type the first message, pick the
// project and agent, and press Enter.
export function NewSession({
  sessions,
  workspaces,
  prefs,
  initialCwd,
  assistant,
  continues,
  onCreated,
  onView,
  onEditSnippets,
  installed,
}: {
  sessions: Session[];
  workspaces: string[];
  prefs: Prefs;
  initialCwd?: string;
  // A message for an assistant: its folder and agent are its own, and the
  // server decides where it goes (lib/assistants.ts).
  assistant?: Assistant;
  // The title of the session this new topic continues from.
  continues?: string;
  onCreated: (s: Session) => void;
  // Opens added images in the viewer.
  onView?: (items: ViewItem[], index: number) => void;
  // "/snippets" (docs/architecture.md#snippets).
  onEditSnippets?: () => void;
  // Which agents' programs are installed (an assistant's choices).
  installed?: Partial<Record<AgentId, boolean>>;
}) {
  const { t: tr } = useI18n();
  // The assistant's sessions that need the user, named on its card.
  const waiting = useMemo(
    () => (assistant ? waitingCard(sessions, prefs, assistant.path) : []),
    [sessions, prefs, assistant],
  );
  const recent = useMemo(
    () => recentProjects(sessions, prefs, workspaces),
    [sessions, prefs, workspaces],
  );
  const saved = remembered();
  // Every tool the registry knows, with its display name and whether it is
  // installed (multi-tool plan §5.1): the picker lists the installed ones.
  // Starts from the last answer kept for the page, so it paints at once.
  const [agents, setAgents] = useState<AgentsView | null>(() =>
    cachedAgentsView(),
  );
  useEffect(() => {
    let live = true;
    const refresh = () =>
      api<AgentsView>("agents/setup")
        .then((v) => {
          keepAgentsView(v);
          if (live) setAgents(v);
        })
        .catch(() => live && setAgents({}));
    void refresh();
    window.addEventListener(AGENTS_CHANGED_EVENT, refresh);
    return () => {
      live = false;
      window.removeEventListener(AGENTS_CHANGED_EVENT, refresh);
    };
  }, []);
  // An assistant's request starts on its default agent each time; another
  // can be chosen for this session (docs/usage.md#assistants).
  const [agent, setAgent] = useState<Agent>(
    (assistant?.agent as Agent) || saved.agent || "claude",
  );
  // Its default changed while the page is open: start from the new one.
  const defaultAgent = useRef(assistant?.agent);
  useEffect(() => {
    if (!assistant?.agent || assistant.agent === defaultAgent.current) return;
    defaultAgent.current = assistant.agent;
    setAgent(assistant.agent as Agent);
    setOptions({});
    setStarted(null);
    setSavedDefault(false);
  }, [assistant?.agent]);
  // The tools the picker offers: the installed ones that Settings has not
  // hidden, plus the current choice so the list always has a matching entry.
  // Before the list loads, the three core engines keep the old behaviour.
  const installedAgents = useMemo<Agent[]>(() => {
    if (!agents) return ["claude", "codex", "agy"];
    const ids = agentIds(agents).filter(
      (id) =>
        agents[id].installed !== false &&
        agents[id].program.path &&
        agents[id].enabled !== false,
    );
    return ids.includes(agent) ? ids : [...ids, agent];
  }, [agents, agent]);
  // A remembered or assistant-chosen agent that cannot be driven in a
  // conversation, or was hidden in Settings, falls back to the first installed
  // one that can.
  useEffect(() => {
    if (!agents) return;
    const cur = agents[agent];
    const bad =
      cur?.installed === false ||
      cur?.conversation === false ||
      cur?.enabled === false ||
      (cur && !cur.program.path);
    if (!bad) return;
    const first = agentIds(agents).find(
      (id) =>
        agents[id].installed !== false &&
        agents[id].program.path &&
        agents[id].conversation !== false &&
        agents[id].enabled !== false,
    );
    if (first) setAgent(first);
  }, [agents, agent]);
  const [pickerOpen, setPickerOpen] = useState(false);
  const pickerRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!pickerOpen) return;
    const down = (e: MouseEvent) => {
      if (!pickerRef.current?.contains(e.target as Node)) setPickerOpen(false);
    };
    const key = (e: KeyboardEvent) => {
      if (e.key === "Escape") setPickerOpen(false);
    };
    document.addEventListener("mousedown", down);
    document.addEventListener("keydown", key);
    return () => {
      document.removeEventListener("mousedown", down);
      document.removeEventListener("keydown", key);
    };
  }, [pickerOpen]);
  const toolName = (id: Agent) =>
    agents?.[id]?.name ??
    (id === "claude"
      ? "Claude Code"
      : id === "codex"
        ? "Codex"
        : id === "agy"
          ? "Antigravity"
          : id);
  const [chosenCwd, setCwd] = useState(
    initialCwd || saved.cwd || recent[0]?.path || "",
  );
  // Why an assistant's request cannot choose an agent, if it cannot; and
  // whether the tool can be driven in a conversation at all (multi-tool plan
  // §5.3: detected and configurable, no chat yet).
  const unavailable = (a: Agent): string | undefined =>
    agents?.[a]?.conversation === false
      ? tr("newSession.configOnly")
      : !assistant
        ? undefined
        : !agentsOf(assistant).includes(a)
          ? tr("newSession.notForAgent", { name: assistant.name })
          : installed?.[a] === false
            ? tr("newSession.notInstalled")
            : undefined;
  const cwd = assistant?.path ?? chosenCwd;
  const [options, setOptions] = useState<Options>({});
  // An assistant's settings as they were loaded, to offer saving changes
  // as its own (docs/architecture.md#files-and-settings).
  const [started, setStarted] = useState<Options | null>(null);
  const [savedDefault, setSavedDefault] = useState(false);
  const changed =
    !!assistant &&
    !!started &&
    OPTION_KEYS.some((k) => (options[k] ?? "") !== (started[k] ?? ""));
  const saveAsDefault = async () => {
    if (!assistant || !started) return;
    const agentKey = agent as Agent;
    const table = { ...(assistant.options?.[agentKey] ?? {}) };
    for (const k of OPTION_KEYS)
      if ((options[k] ?? "") !== (started[k] ?? ""))
        table[k] = options[k] ?? "";
    try {
      await api(`assistants/${assistant.dir}`, "PATCH", {
        options: { [agentKey]: table },
      });
      setStarted(options);
      setSavedDefault(true);
      assistantsChanged();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  };
  const [text, setText] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const input = useRef<HTMLTextAreaElement>(null);
  const images = useAttachments();
  // The media viewer's "Paste into message" lands here.
  useComposerInbox(images);
  const drop = useFileDrop(!busy, images.add);
  const sendable =
    (!!text.trim() || images.ready.length > 0) && !images.uploading;
  useLayoutEffect(() => {
    const el = input.current;
    if (!el) return;
    el.style.height = "auto";
    el.style.height =
      Math.min(el.scrollHeight, Math.round(innerHeight * 0.4)) + "px";
  }, [text]);
  const remember = (next: { agent?: Agent; cwd?: string }) => {
    try {
      localStorage.setItem(STORE, JSON.stringify({ ...remembered(), ...next }));
    } catch {}
  };
  const project = recent.find((p) => p.path === cwd);
  // Puts text in the box, the caret at its end.
  const fill = (t: string) => {
    setText(t);
    setCaret(t.length);
    setDismissed(false);
    requestAnimationFrame(() => {
      input.current?.focus();
      input.current?.setSelectionRange(t.length, t.length);
    });
  };
  // "/s ": the snippet list, as in a session's composer (snippets.ts).
  const [caret, setCaret] = useState(0);
  const [active, setActive] = useState(0);
  const [dismissed, setDismissed] = useState(false);
  const st = busy ? null : snippetTrigger(text, caret);
  const [snippets, setSnippets] = useState<Snippet[] | null>(null);
  useEffect(() => {
    if (!st) return setSnippets(null);
    let live = true;
    snippetList()
      .then((s) => live && setSnippets(s))
      .catch(() => live && setSnippets([]));
    return () => {
      live = false;
    };
  }, [!!st]);
  const shown = st && snippets ? snippetItems(snippets, st.query) : [];
  const menuOpen = !!st && !dismissed;
  useEffect(() => setActive(0), [st?.query]);
  const submit = async () => {
    if (!sendable || busy) return;
    // "/s …" is never sent: the best match takes its place. Neither needs a
    // project.
    const sr = snippetRoute(text);
    if (sr?.kind === "edit") {
      setText("");
      return onEditSnippets?.();
    }
    if (sr) {
      if (!sr.query) return fill("/s ");
      const best = snippetItems(
        await snippetList().catch(() => []),
        sr.query,
        1,
      )[0];
      return best?.insert !== undefined
        ? fill(best.insert)
        : setDismissed(false);
    }
    if (!cwd) return;
    setBusy(true);
    setError("");
    try {
      if (assistant) {
        onCreated(
          await api<Session>(`assistants/${assistant.dir}/message`, "POST", {
            text,
            agent,
            images: images.images.map((a) => a.id),
            files: images.files.map((a) => a.id),
            options,
          }),
        );
        return;
      }
      remember({ agent, cwd });
      const s = await api<Session>("sessions", "POST", {
        agent,
        cwd,
        initialMessage: text,
        images: images.images.map((a) => a.id),
        files: images.files.map((a) => a.id),
        options,
        requestID: randomUUID(),
      });
      onCreated(s);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
      setBusy(false);
    }
  };
  const agentName = toolName(agent);
  return (
    <div className="new-session">
      <div className="new-hero">
        {assistant ? (
          <>
            <p>
              {assistant.sessions === "continuous"
                ? continues
                  ? tr("newSession.freshFrom", { title: continues })
                  : tr("newSession.fresh")
                : tr("newSession.newRequest")}
              {" · "}
              {agentName}
            </p>
          </>
        ) : (
          <>
            <h1>{tr("newSession.heading")}</h1>
            <p>
              {project?.name ??
                (cwd
                  ? cwd.split("/").filter(Boolean).pop()
                  : tr("newSession.chooseProject"))}
              {" · "}
              {agentName}
            </p>
          </>
        )}
      </div>
      {/* The assistant's home card (docs/architecture.md#files-and-settings); its examples fill the box. */}
      {assistant && (
        <AssistantHome assistant={assistant} waiting={waiting} onTry={fill} />
      )}
      {assistant?.dir === "main" && !text && (
        <QuickStart
          // Its card above has the requests to try: the actions here.
          starters={assistant.examples?.length ? MAIN_ACTIONS : MAIN_STARTERS}
          onPick={fill}
        />
      )}
      <form
        className={
          "composer new-composer" +
          (busy ? " busy" : "") +
          (drop.over ? " dropping" : "")
        }
        onSubmit={(e) => {
          e.preventDefault();
          void submit();
        }}
        {...drop.handlers}
      >
        {menuOpen && (
          <CommandMenu
            kind="snippet"
            items={shown}
            active={active}
            loading={!snippets}
            onPick={(it) => it.insert !== undefined && fill(it.insert)}
            onHover={setActive}
          />
        )}
        <AttachmentStrip
          items={images.items}
          notice={images.notice}
          onRemove={images.remove}
          onView={onView}
        />
        <textarea
          ref={input}
          rows={2}
          autoFocus
          aria-label={tr("newSession.firstMessage")}
          placeholder={tr("newSession.placeholder", { agent: agentName })}
          value={text}
          disabled={busy}
          onChange={(e) => {
            setText(e.target.value);
            setCaret(e.target.selectionStart);
            setDismissed(false);
          }}
          onSelect={(e) => setCaret(e.currentTarget.selectionStart)}
          onPaste={(e) => {
            const files = pastedImages(e.clipboardData);
            if (!files.length) return;
            e.preventDefault();
            images.add(files);
          }}
          onKeyDown={(e) => {
            if (menuOpen && !e.nativeEvent.isComposing) {
              if (e.key === "ArrowDown" || e.key === "ArrowUp") {
                e.preventDefault();
                const n = shown.length || 1;
                setActive((a) => (a + (e.key === "ArrowDown" ? 1 : n - 1)) % n);
                return;
              }
              // Shift+Enter and Alt+Enter still add a line.
              const line = e.key === "Enter" && (e.shiftKey || e.altKey);
              if (
                (e.key === "Enter" || e.key === "Tab") &&
                shown[active] &&
                !line
              ) {
                e.preventDefault();
                const it = shown[active];
                if (it.insert !== undefined) fill(it.insert);
                return;
              }
              if (e.key === "Escape") {
                e.preventDefault();
                setDismissed(true);
                return;
              }
            }
            if (newlineKey(e)) return;
            if (e.key === "Enter" && !e.nativeEvent.isComposing) {
              e.preventDefault();
              void submit();
            }
          }}
        />
        <div className="composer-bottom">
          <AddFiles disabled={busy} onFiles={images.add} />
          <div className="agent-switch" aria-label={tr("newSession.agent")}>
            <div className="agent-picker" ref={pickerRef}>
              <button
                type="button"
                className="agent-picker-trigger"
                aria-label={tr("newSession.agent")}
                aria-haspopup="listbox"
                aria-expanded={pickerOpen}
                disabled={busy}
                onClick={() => setPickerOpen((o) => !o)}
              >
                <AgentIcon agent={agent} size={16} decorative />
                <span className="agent-picker-name">{toolName(agent)}</span>
                <ChevronDown size={13} className="agent-picker-chevron" />
              </button>
              <div
                className="agent-picker-list"
                role="listbox"
                aria-label={tr("newSession.agent")}
                hidden={!pickerOpen}
              >
                {installedAgents.map((a) => {
                  const why = a === agent ? undefined : unavailable(a);
                  return (
                    <button
                      key={a}
                      type="button"
                      role="option"
                      aria-selected={a === agent}
                      data-agent={a}
                      disabled={!!why}
                      title={why ? `${toolName(a)}: ${why}` : toolName(a)}
                      className={
                        "agent-picker-item" +
                        (a === agent ? " on" : "") +
                        (why ? " disabled" : "")
                      }
                      onClick={() => {
                        if (why) return;
                        setPickerOpen(false);
                        if (a === agent) return;
                        setAgent(a);
                        setOptions({});
                        if (assistant) {
                          // Its settings for that agent load again.
                          setStarted(null);
                          setSavedDefault(false);
                        } else remember({ agent: a });
                      }}
                    >
                      <AgentIcon agent={a} size={16} decorative />
                      <span className="agent-picker-item-name">
                        {toolName(a)}
                      </span>
                      {why && (
                        <small className="agent-picker-item-why">{why}</small>
                      )}
                    </button>
                  );
                })}
              </div>
            </div>
          </div>
          {assistant ? (
            <NewSessionOptions
              agent={agent}
              cwd={cwd}
              value={options}
              onChange={(o) => {
                setOptions(o);
                setSavedDefault(false);
              }}
              defaultsFrom={`assistants/${assistant.dir}/options?agent=${agent}`}
              onDefaults={setStarted}
            />
          ) : (
            <NewSessionOptions
              agent={agent}
              cwd={cwd}
              value={options}
              onChange={setOptions}
            />
          )}
          {changed && (
            <button
              type="button"
              className="new-save-default"
              disabled={busy}
              title={tr("newSession.saveAsDefaultTitle", {
                name: assistant?.name ?? "",
              })}
              onClick={() => void saveAsDefault()}
            >
              {tr("newSession.saveAsDefault", {
                name: assistant?.name ?? "",
              })}
            </button>
          )}
          {savedDefault && !changed && (
            <span className="new-hint" role="status">
              {tr("newSession.savedDefault")}
            </span>
          )}
          <div className="composer-actions">
            <Button
              size="icon"
              type="submit"
              className="composer-send"
              aria-label={tr("newSession.startSession")}
              title={tr("newSession.start")}
              disabled={busy || !sendable || !cwd}
            >
              {busy ? (
                <Loader2 size={15} className="spin" />
              ) : (
                <ArrowUp size={16} />
              )}
            </Button>
          </div>
        </div>
      </form>
      <div className="new-meta">
        {assistant ? (
          <span className="new-hint" title={assistant.path}>
            {shortPath(assistant.path)}
          </span>
        ) : (
          <ProjectPicker
            value={cwd}
            recent={recent}
            onChange={(p) => {
              setCwd(p);
              remember({ cwd: p });
            }}
          />
        )}
        <span className="new-hint">
          {busy
            ? tr("newSession.starting", { agent: agentName })
            : tr("newSession.hint")}
        </span>
      </div>
      {error && (
        <p role="alert" className="error-text new-error">
          {error}
        </p>
      )}
    </div>
  );
}
