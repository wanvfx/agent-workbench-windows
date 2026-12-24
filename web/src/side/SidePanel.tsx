import { useEffect, useMemo, useState } from "react";
import {
  ArrowUp,
  ChevronsRight,
  MessagesSquare,
  Plus,
  RefreshCw,
  Square,
  X,
} from "lucide-react";
import { api, checkAccess } from "../lib/api";
import { newlineKey } from "../lib/newline";
import { randomUUID } from "../lib/uuid";
import type { Detail } from "../transcript/details";
import type { Agent, WorkbenchEvent } from "../transcript/model";
import {
  applyEvents,
  emptyState,
  prepend,
  fromHistory,
  settled,
  withSending,
  type State,
} from "../transcript/reducer";
import { Timeline } from "../transcript/Timeline";
import { useI18n, type StringKey } from "../i18n";
import { ApprovalCard } from "../approval/ApprovalCard";
import { StatusLine } from "../composer/StatusLine";
import { Button } from "../components/ui/button";
import { Dialog, DialogContent, DialogTitle } from "../components/ui/dialog";
import {
  canSteer,
  echoed,
  lastQuestion,
  liveSide,
  sideVerb,
  terminal,
} from "./status";

export type SideChat = {
  id: string;
  parent: string;
  agent: Agent;
  status: string;
  created: string;
  error?: string;
  // While running: when the question was sent, and what it waits on.
  since?: string;
  phase?: string;
};
const path = (id: string) => `side-chats/${encodeURIComponent(id)}`;
// Worded and colored like the session status pill in the conversation header.
const statusKey: Record<string, StringKey> = {
  idle: "side.status.idle",
  running: "side.status.running",
  closing: "side.status.closing",
  closed: "side.status.closed",
  interrupted: "side.status.interrupted",
  cleanup_failed: "side.status.cleanup_failed",
};
const pill = (s: string) => (s === "cleanup_failed" ? "error" : s);

type Page = { events: WorkbenchEvent[]; before: number; hasMore: boolean };

// The side chats of one session. It stays mounted while that session is
// open, hidden or not: hiding keeps a side chat, its stream and its draft;
// only closing it (confirmed) releases it, and its record stays in view.
export function SidePanel({
  parent,
  open,
  focus,
  details,
  onHide,
  onLive,
}: {
  parent: string;
  open: boolean;
  focus?: string;
  // Whether the session shows the work behind its replies.
  details: Detail;
  onHide: () => void;
  // The live side chat's status, or null when there is none.
  onLive: (status: string | null) => void;
}) {
  const [list, setList] = useState<SideChat[]>([]);
  const [selected, setSelected] = useState(focus ?? "");
  const [error, setError] = useState("");
  const [ask, setAsk] = useState(false);
  const [refreshing, setRefreshing] = useState(false);
  const { t } = useI18n();
  const report = (e: unknown) =>
    setError(e instanceof Error ? e.message : String(e));
  const listPath = `sessions/${encodeURIComponent(parent)}/side-chats`;
  const refresh = () => {
    setRefreshing(true);
    return api<SideChat[]>(listPath)
      .then((xs) => {
        setList(xs);
        if (!selected) setSelected(liveSide(xs)?.id ?? xs[0]?.id ?? "");
      })
      .finally(() => setRefreshing(false));
  };
  const create = () => {
    api<SideChat>(listPath, "POST")
      .then((x) => {
        setList((xs) => [x, ...xs.filter((v) => v.id !== x.id)]);
        setSelected(x.id);
      })
      .catch(report);
  };
  useEffect(() => {
    let live = true;
    api<SideChat[]>(listPath)
      .then((xs) => {
        if (!live) return;
        setList(xs);
        // The live one, else the newest record (one just closed).
        setSelected(focus ?? liveSide(xs)?.id ?? xs[0]?.id ?? "");
      })
      .catch(report);
    return () => {
      live = false;
    };
  }, [parent, focus]);
  const live = liveSide(list);
  useEffect(() => onLive(live?.status ?? null), [live?.status]);
  useEffect(() => () => onLive(null), []);
  const current = list.find((x) => x.id === selected);
  const closable =
    !!current && !terminal(current.status) && current.status !== "closing";
  return (
    // In the right panel, in place of the Outputs. Esc hides it
    // only while focus is in it (a running answer stops first, SideView);
    // elsewhere Esc keeps interrupting the main turn.
    <aside
      className={"side-chat" + (open ? "" : " hidden")}
      aria-label={t("side.title")}
      aria-hidden={!open}
      onKeyDown={(e) => {
        if (
          e.key !== "Escape" ||
          e.defaultPrevented ||
          e.nativeEvent.isComposing ||
          ask
        )
          return;
        e.preventDefault();
        onHide();
      }}
    >
      <header className="panel-header">
        <MessagesSquare size={15} aria-hidden />
        <h3>{t("side.title")}</h3>
        <Button
          variant="ghost"
          size="icon"
          aria-label={t("side.new")}
          title={live ? t("side.newBlocked") : t("side.new")}
          disabled={!!live}
          onClick={create}
        >
          <Plus size={17} />
        </Button>
        <Button
          variant="ghost"
          size="icon"
          aria-label={t("side.refresh")}
          title={t("side.refresh")}
          disabled={refreshing}
          onClick={() => void refresh().catch(report)}
        >
          <RefreshCw size={15} className={refreshing ? "spin" : undefined} />
        </Button>
        {closable && (
          <Button
            variant="ghost"
            size="icon"
            aria-label={t("side.close")}
            title={t("side.closeTitle")}
            onClick={() => setAsk(true)}
          >
            <X size={17} />
          </Button>
        )}
        <Button
          variant="ghost"
          size="icon"
          aria-label={t("side.hide")}
          title={t("side.hideTitle")}
          onClick={onHide}
        >
          <ChevronsRight size={17} />
        </Button>
      </header>
      <div className="side-chat-nav">
        <select
          aria-label={t("side.history")}
          value={selected}
          onChange={(e) => setSelected(e.target.value)}
        >
          {!list.length && <option value="">{t("side.none")}</option>}
          {list.map((x) => (
            <option value={x.id} key={x.id}>
              {terminal(x.status) ? t("side.readOnly") : t("side.live")} ·{" "}
              {new Date(x.created).toLocaleString()}
            </option>
          ))}
        </select>
      </div>
      {error && (
        <div className="error-banner" role="alert">
          {error}
        </div>
      )}
      {selected ? (
        <SideView
          key={selected}
          id={selected}
          ask={ask}
          setAsk={setAsk}
          details={details}
          onStatus={(x) =>
            setList((xs) => xs.map((v) => (v.id === x.id ? x : v)))
          }
        />
      ) : (
        <div className="artifact-empty side-chat-empty">
          <MessagesSquare size={28} />
          <p>{t("side.empty")}</p>
          <Button variant="outline" size="sm" onClick={create}>
            <Plus size={14} />
            {t("side.new")}
          </Button>
        </div>
      )}
    </aside>
  );
}

function SideView({
  id,
  ask,
  setAsk,
  onStatus,
}: {
  id: string;
  ask: boolean;
  setAsk: (v: boolean) => void;
  details: Detail;
  onStatus: (v: SideChat) => void;
}) {
  const { t } = useI18n();
  const [side, setSide] = useState<SideChat>();
  const [state, setState] = useState<State>(emptyState);
  const [pending, setPending] = useState<WorkbenchEvent[]>([]);
  const [before, setBefore] = useState(0);
  const [loading, setLoading] = useState(false);
  const [text, setText] = useState("");
  const [error, setError] = useState("");
  // A message sent from here, shown until the server's copy arrives.
  const [sending, setSending] = useState<{
    text: string;
    at: number;
    from: number;
  } | null>(null);
  const report = (e: unknown) =>
    setError(e instanceof Error ? e.message : String(e));
  useEffect(() => {
    const controller = new AbortController();
    let source: EventSource | undefined;
    let cancelled = false;
    setState(emptyState());
    setPending([]);
    const get = async <T,>(suffix: string): Promise<T> => {
      const r = await fetch(`/api/${path(id)}/${suffix}`, {
        signal: controller.signal,
      });
      checkAccess(r, suffix);
      if (!r.ok) throw Error(await r.text());
      return r.json();
    };
    Promise.all([
      get<Page>("history"),
      get<{ side: SideChat; pending: { id: string; request: unknown }[] }>(
        "live",
      ),
    ])
      .then(([page, live]) => {
        if (cancelled) return;
        setSide(live.side);
        onStatus(live.side);
        setState(
          applyEvents(emptyState(), page.events, {
            agent: live.side.agent,
            history: true,
          }),
        );
        setBefore(page.before);
        setPending(
          live.pending.map((p) => ({
            seq: 0,
            session: id,
            kind: "approval",
            data: p,
            time: "",
          })),
        );
        if (terminal(live.side.status)) return;
        source = new EventSource(
          `/api/${path(id)}/events?after=${page.events.at(-1)?.seq ?? 0}`,
        );
        source.onmessage = (e) => {
          const v = JSON.parse(e.data) as WorkbenchEvent;
          setState((s) =>
            applyEvents(s, [v], { agent: live.side.agent, history: false }),
          );
          if (v.kind === "approval")
            setPending((xs) => [
              ...xs.filter((x) => x.data.id !== v.data.id),
              v,
            ]);
          if (v.kind === "approval_resolved")
            setPending((xs) => xs.filter((x) => x.data.id !== v.data.id));
        };
        source.addEventListener("status", (e) => {
          const v = JSON.parse((e as MessageEvent).data) as SideChat;
          setSide(v);
          onStatus(v);
          // The answer's end is no event of its own here.
          if (v.status === "idle" || terminal(v.status)) setState(settled);
          if (terminal(v.status)) {
            source?.close();
            setPending([]);
          }
        });
        source.onerror = () => {
          if (!cancelled)
            setError(t("side.connInterrupted"));
        };
        source.onopen = () => setError("");
      })
      .catch((e) => {
        if (!cancelled) report(e);
      });
    return () => {
      cancelled = true;
      controller.abort();
      source?.close();
    };
  }, [id]);
  useEffect(() => {
    if (sending && echoed(state, sending.from, sending.text)) setSending(null);
  }, [state, sending]);
  const shown = useMemo(
    () =>
      sending
        ? withSending(state, sending.text, "sending:" + sending.at)
        : state,
    [state, sending],
  );
  const close = async () => {
    setAsk(false);
    try {
      await api(`${path(id)}/close`, "POST", { confirmed: true });
      // The stream may already have said it is closed (it closes at once
      // when no engine runs): never go back to closing from there.
      setSide((v) =>
        v && !terminal(v.status) ? { ...v, status: "closing" } : v,
      );
    } catch (e) {
      report(e);
    }
  };
  const running = side?.status === "running";
  const agent = side?.agent ?? "claude";
  const steering = canSteer(agent, side?.status, side?.phase);
  const ready = (side?.status === "idle" || steering) && !sending;
  const send = async () => {
    if (!text.trim() || !ready) return;
    const message = { text, at: Date.now(), from: state.keys.length };
    setSending(message);
    setText("");
    setError("");
    try {
      await api(`${path(id)}/send`, "POST", { text, requestId: randomUUID() });
    } catch (e) {
      // Not sent: the text goes back to the box.
      setSending(null);
      setText((t) => t || message.text);
      report(e);
    }
  };
  // Stops the answer; the side chat stays open and the question comes back
  // to the box (unless something else is written there) to ask again.
  const stop = async () => {
    try {
      await api(`${path(id)}/interrupt`, "POST", {});
      setText((t) => (t.trim() ? t : lastQuestion(state)));
    } catch (e) {
      report(e);
    }
  };
  return (
    <>
      {side && (
        <div className="side-chat-status" role="status">
          <span className={"status-pill " + pill(side.status)}>
            {statusKey[side.status] ? t(statusKey[side.status]) : side.status}
          </span>
          {terminal(side.status) && <span>{t("side.readOnlyRecord")}</span>}
        </div>
      )}
      {(error || side?.error) && (
        <div className="error-banner" role="alert">
          {error || side?.error}
        </div>
      )}
      <Timeline
        state={shown}
        verbose={false}
        hasMore={before > 0}
        loadingEarlier={loading}
        onLoadEarlier={() => {
          if (loading) return;
          setLoading(true);
          api<Page>(`${path(id)}/history?before=${before}`)
            .then((p) => {
              setState((s) =>
                prepend(s, fromHistory(p.events, side!.agent, false)),
              );
              setBefore(p.before);
            })
            .catch(report)
            .finally(() => setLoading(false));
        }}
      />
      {side &&
        !terminal(side.status) &&
        side.status !== "closing" &&
        side.status !== "cleanup_failed" &&
        pending.length > 0 && (
          <div className="approvals">
            {pending.map((e) => (
              <ApprovalCard
                key={String(e.data.id)}
                event={e}
                agent={side.agent}
                lookup={(key) => state.blocks.get(key)}
                onInterrupt={() => void stop()}
                reply={async (key, decision, _message, answers) => {
                  await api(`${path(id)}/reply`, "POST", {
                    id: key,
                    decision,
                    answers,
                  });
                  setPending((xs) => xs.filter((x) => x.data.id !== key));
                }}
              />
            ))}
          </div>
        )}
      {(running || sending || side?.status === "closing") && (
        <div className="side-chat-working">
          <StatusLine
            sessionId={id}
            status={
              side?.status === "closing"
                ? "stopping"
                : side?.phase === "waking" || !running
                  ? "starting"
                  : "running"
            }
            startedAt={
              side?.since ? Date.parse(side.since) : (sending?.at ?? null)
            }
            verb={
              side?.status === "closing"
                ? "Closing"
                : running
                  ? sideVerb(agent, side?.phase)
                  : "Sending"
            }
            hint={
              side?.status === "closing"
                ? t("side.hintReleasing")
                : t("side.hintEscStops")
            }
          />
        </div>
      )}
      {side?.status === "cleanup_failed" ? (
        <Button
          variant="outline"
          size="sm"
          className="side-chat-retry"
          onClick={() => setAsk(true)}
        >
          <RefreshCw size={14} />
          {t("side.retryCleanup")}
        </Button>
      ) : (
        side &&
        !terminal(side.status) &&
        side.status !== "closing" && (
          <div className="side-chat-compose">
            <form
              className="composer"
              onSubmit={(e) => {
                e.preventDefault();
                void send();
              }}
            >
              <textarea
                aria-label={t("side.question")}
                placeholder={
                  steering
                    ? t("side.placeholderSteer")
                    : ready
                      ? t("side.placeholderAsk")
                      : t("side.placeholderWait")
                }
                value={text}
                onChange={(e) => setText(e.target.value)}
                onKeyDown={(e) => {
                  // Like the main composer, Esc stops a running answer;
                  // otherwise it hides the panel (SidePanel).
                  if (
                    e.key === "Escape" &&
                    running &&
                    !e.nativeEvent.isComposing
                  ) {
                    e.preventDefault();
                    void stop();
                    return;
                  }
                  // Same keys as the main composer: Enter sends.
                  if (newlineKey(e)) return;
                  if (e.key === "Enter" && !e.nativeEvent.isComposing) {
                    e.preventDefault();
                    void send();
                  }
                }}
              />
              <div className="composer-bottom">
                <div className="composer-actions">
                  {running && (
                    <Button
                      size="icon"
                      type="button"
                      variant="outline"
                      className="composer-stop"
                      aria-label={t("side.stop")}
                      title={t("side.stopTitle")}
                      onClick={() => void stop()}
                    >
                      <Square size={11} fill="currentColor" />
                    </Button>
                  )}
                  <Button
                    size="icon"
                    type="submit"
                    className="composer-send"
                    aria-label={
                      steering ? t("side.ariaSteer") : t("side.ariaSend")
                    }
                    title={
                      steering
                        ? t("side.titleSteer")
                        : ready
                          ? t("side.titleSend")
                          : t("side.titleWait")
                    }
                    disabled={!ready || !text.trim()}
                  >
                    <ArrowUp size={16} />
                  </Button>
                </div>
              </div>
            </form>
            <div className="composer-hint">
              {running ? t("side.hintRunning") : t("side.hintIdle")}
            </div>
          </div>
        )
      )}
      <Dialog open={ask} onOpenChange={setAsk}>
        <DialogContent className="modal modal-content confirm-dialog">
          <DialogTitle asChild>
            <h2>{t("side.closeAsk")}</h2>
          </DialogTitle>
          <p>{t("side.closeBody")}</p>
          {text && <p>{t("side.draftDiscarded")}</p>}
          <div className="confirm-actions">
            <Button variant="ghost" onClick={() => setAsk(false)}>
              {t("common.cancel")}
            </Button>
            <Button className="danger-button" onClick={() => void close()}>
              <X size={14} />
              {t("side.closeRelease")}
            </Button>
          </div>
        </DialogContent>
      </Dialog>
    </>
  );
}
