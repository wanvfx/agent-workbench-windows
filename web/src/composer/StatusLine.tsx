import { agentLabel } from "../lib/agents";
import { useEffect, useState } from "react";
import { formatDuration } from "../transcript/Timeline";
import { toolTitle } from "../transcript/summarize";
import type { State } from "../transcript/reducer";
import { useI18n, type UiLanguage } from "../i18n";
import {
  composerEnglish,
  type ComposerTranslate,
} from "../i18n/parts/composer";

// What an agent does while it starts, before any turn.
export function startingMcp(
  mcp: { done: number; total: number; waiting?: string[] },
  t: ComposerTranslate = composerEnglish,
): string {
  const names = mcp.waiting ?? [];
  const more = names.length - 3;
  return (
    t("composer.status.mcpStarting", { done: mcp.done, total: mcp.total }) +
    (names.length
      ? ` · ${names.slice(0, 3).join(", ")}${more > 0 ? ` +${more}` : ""}`
      : "")
  );
}

export const startingVerb = (
  agent?: string,
  t: ComposerTranslate = composerEnglish,
) =>
  agent === "codex"
    ? t("composer.status.startingCodex")
    : agent === "agy"
      ? t("composer.status.startingAgy")
      : !agent || agent === "claude"
        ? t("composer.status.startingClaude")
        : t("composer.status.startingAgent", { agent: agentLabel(agent) });
// What the agent is doing right now, derived from the newest live block.
export function activity(
  state: State,
  status: string,
  t: ComposerTranslate = composerEnglish,
): string {
  if (status === "waiting") return t("composer.status.awaitingApproval");
  if (status === "starting") return t("composer.status.startingEngine");
  if (status === "stopping") return t("composer.status.stopping");
  for (
    let i = state.keys.length - 1;
    i >= Math.max(0, state.keys.length - 30);
    i--
  ) {
    const b = state.blocks.get(state.keys[i])!;
    if (b.tool?.status === "running") {
      const { name, arg } = toolTitle(b.tool);
      return t("composer.status.runningTool", {
        tool: `${name}${
          arg ? `(${arg.length > 48 ? arg.slice(0, 47) + "…" : arg})` : ""
        }`,
      });
    }
    if (b.streaming)
      return b.kind === "thinking"
        ? t("composer.status.thinking")
        : t("composer.status.responding");
    if (b.kind === "user") break;
  }
  return t("composer.status.working");
}

// What the turn is doing between visible output, from the server's telemetry.
const PHASE: Record<string, string> = {
  thinking: "composer.status.thinking",
  responding: "composer.status.responding",
  tool: "composer.status.runningToolPhase",
  requesting: "composer.status.requesting",
  compacting: "composer.status.compacting",
};

// Verbs a caller may hand us in English (App.tsx, side panels) so the
// component can still show them in the chosen language.
const VERB_KEYS: Record<string, string> = {
  Working: "composer.status.working",
  Thinking: "composer.status.thinking",
  Responding: "composer.status.responding",
  "Awaiting approval": "composer.status.awaitingApproval",
  "Starting engine": "composer.status.startingEngine",
  Stopping: "composer.status.stopping",
  Sending: "composer.status.sending",
  Closing: "composer.status.closing",
};
const VERB_KEY_LIST = Object.values(VERB_KEYS);

function localizeVerb(verb: string, t: ComposerTranslate): string {
  if (VERB_KEYS[verb]) return t(VERB_KEYS[verb]);
  // Already translated by the caller: keep it.
  if (VERB_KEY_LIST.some((k) => t(k) === verb)) return verb;
  const starting = /^Starting (.+)$/.exec(verb);
  if (starting)
    return t("composer.status.startingAgent", { agent: starting[1] });
  if (verb.startsWith("Running "))
    return t("composer.status.runningTool", {
      tool: verb.slice("Running ".length),
    });
  return verb;
}

// A specific verb (a running tool, streaming text) wins over the phase;
// waiting for MCP servers is shown whatever the local guess.
export const statusVerb = (
  verb: string,
  phase: string,
  mcp?: { done: number; total: number },
  t: ComposerTranslate = composerEnglish,
) =>
  phase === "mcp" && mcp?.total
    ? t("composer.status.mcpStarting", {
        done: mcp.done,
        total: mcp.total,
      })
    : (verb === "Working" || verb === t("composer.status.working")) &&
        PHASE[phase]
      ? t(PHASE[phase])
      : localizeVerb(verb, t);

export const compact = (n: number, lang?: UiLanguage) =>
  n < 1000
    ? String(Math.round(n))
    : new Intl.NumberFormat(lang === "zh" ? "zh-CN" : "en", {
        notation: "compact",
        maximumFractionDigits: 1,
      })
        .format(n)
        .toLowerCase();

// The turn clock: from the send on this page when the turn followed it
// (within two minutes), else from when the turn started.
export function turnClock(
  started: number | null,
  sent: number | null,
): number | null {
  if (started && sent && sent <= started && started - sent < 120_000)
    return sent;
  return started;
}

export function StatusLine({
  sessionId,
  status,
  startedAt,
  verb,
  hint,
  onBackground,
  onRetry,
}: {
  sessionId: string;
  status: string;
  startedAt: number | null;
  verb: string;
  // In place of the key hint ("esc to interrupt") where Esc does otherwise.
  hint?: string;
  // Moves the command or subagent the turn waits on to the background.
  onBackground?: () => void;
  // While Codex waits to reconnect to the model: try now (a steer).
  onRetry?: () => void;
}) {
  const { t: tr, uiLanguage } = useI18n();
  const busy = [
    "running",
    "waiting",
    "starting",
    "stopping",
    "external_running",
  ].includes(status);
  const [now, setNow] = useState(() => Date.now());
  const [live, setLive] = useState({
    speed: 0,
    tokens: 0,
    phase: "",
    detail: "",
    retrySince: "",
    mcp: { done: 0, total: 0 },
  });
  useEffect(() => {
    if (!busy) return;
    const timer = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(timer);
  }, [busy]);
  useEffect(() => {
    const update = (e: Event) => {
      const v = (e as CustomEvent).detail;
      if (v.session === sessionId)
        setLive({
          speed: Number(v.data?.speed) || 0,
          tokens: Number(v.data?.turnTokens) || 0,
          phase: String(v.data?.phase ?? ""),
          detail: String(v.data?.detail ?? ""),
          retrySince: String(v.data?.retrySince ?? ""),
          mcp: {
            done: Number(v.data?.mcpDone) || 0,
            total: Number(v.data?.mcpTotal) || 0,
          },
        });
    };
    window.addEventListener("workbench:telemetry", update);
    return () => window.removeEventListener("workbench:telemetry", update);
  }, [sessionId]);
  if (!busy) return null;
  // What the turn waits on, when the server knows (a retry, a hook, a
  // check), says more than the activity.
  const shown =
    (status !== "waiting" && live.detail) ||
    statusVerb(verb, live.phase, live.mcp, tr);
  const retrying = status === "running" && !!live.retrySince;
  const waited = retrying ? now - Date.parse(live.retrySince) : 0;
  const meta = [
    startedAt ? formatDuration(Math.max(0, now - startedAt)) : null,
    retrying && waited > 0
      ? tr("composer.status.waitingRetry", { duration: formatDuration(waited) })
      : null,
    status === "running" && live.tokens > 0
      ? tr(
          Math.round(live.tokens) === 1
            ? "composer.status.tokensOne"
            : "composer.status.tokensMany",
          { count: compact(live.tokens, uiLanguage) },
        )
      : null,
    status === "running" && live.speed >= 1
      ? tr("composer.status.speed", { speed: live.speed.toFixed(0) })
      : null,
    hint ??
      (status === "waiting"
        ? tr("composer.status.respondBelow")
        : status === "external_running"
          ? tr("composer.status.inAnotherClient")
          : tr("composer.status.escToInterrupt")),
  ].filter(Boolean);
  return (
    <div className={"status-line " + status}>
      <span className="status-glyph" aria-hidden>
        {status === "waiting" ? "◆" : "✻"}
      </span>
      <span className="status-verb" role="status">
        {shown}…
      </span>
      <span className="status-meta" aria-hidden>
        ({meta.join(" · ")})
      </span>
      {onRetry && retrying && (
        <button
          type="button"
          className="status-background"
          title={tr("composer.status.retryTitle")}
          onClick={onRetry}
        >
          {tr("composer.status.retryNow")}
        </button>
      )}
      {onBackground && status === "running" && (
        <button
          type="button"
          className="status-background"
          title={tr("composer.status.backgroundTitle")}
          onClick={onBackground}
        >
          {tr("composer.status.background")}
        </button>
      )}
    </div>
  );
}
