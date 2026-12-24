import { useEffect, useState } from "react";
import { api } from "../lib/api";
import { formatDuration } from "../transcript/model";
import { unwrapShell } from "../transcript/summarize";
import type { UiLanguage } from "../i18n";
import {
  composerEnglish,
  type ComposerTranslate,
} from "../i18n/parts/composer";

// What a session runs outside its turns (internal/workbench/background.go):
// Claude's background shells, monitors and subagents, Codex's background
// terminals and subagents, or other processes the engine left running; and Claude's
// scheduled tasks (CronCreate, /loop), "scheduled" until they run.
export type BackgroundTask = {
  id: string;
  source: "claude" | "codex" | "agy" | "dsh" | "process";
  kind: string;
  description: string;
  // running, scheduled, or how it ended: completed, failed, stopped, ended.
  status: string;
  // A scheduled task's next run.
  next?: string;
  started?: string;
  ended?: string;
  summary?: string;
  progress?: string;
  output?: boolean;
  pid?: number;
  cpu?: number;
  rssKb?: number;
  // An agent's own session, which Open shows.
  session?: string;
  // It cannot be stopped from here.
  noStop?: boolean;
};

// Whether the page offers Stop for it.
export const stoppable = (t: BackgroundTask) =>
  t.status === "running" && !t.noStop;

export const KIND_LABEL: Record<string, string> = {
  shell: "composer.bg.kind.shell",
  monitor: "composer.bg.kind.monitor",
  agent: "composer.bg.kind.agent",
  mcp: "composer.bg.kind.mcp",
  workflow: "composer.bg.kind.workflow",
  terminal: "composer.bg.kind.terminal",
  process: "composer.bg.kind.process",
  task: "composer.bg.kind.task",
  schedule: "composer.bg.kind.schedule",
};

export const kindLabel = (
  kind: string,
  t: ComposerTranslate = composerEnglish,
) => (KIND_LABEL[kind] ? t(KIND_LABEL[kind]) : kind);

export const running = (tasks: BackgroundTask[]) =>
  tasks.filter((t) => t.status === "running");

export const scheduled = (tasks: BackgroundTask[]) =>
  tasks.filter((t) => t.status === "scheduled");

const locale = (lang?: UiLanguage) =>
  lang === "zh" ? "zh-CN" : lang === "en" ? "en" : [];

const clock = (iso: string, lang?: UiLanguage) =>
  new Date(iso).toLocaleTimeString(locale(lang), {
    hour: "2-digit",
    minute: "2-digit",
  });

// The command as typed, without the shell wrapper Codex adds.
export const taskTitle = (
  t: BackgroundTask,
  tr: ComposerTranslate = composerEnglish,
) =>
  (t.kind === "terminal" ? unwrapShell(t.description) : t.description) ||
  kindLabel(t.kind, tr) ||
  t.kind;

export function elapsed(t: BackgroundTask, now: number): string {
  const start = t.started ? Date.parse(t.started) : NaN;
  if (Number.isNaN(start)) return "";
  const end = t.ended ? Date.parse(t.ended) : now;
  return formatDuration(Math.max(0, end - start));
}

const ENDED: Record<string, string> = {
  completed: "composer.bg.ended.completed",
  failed: "composer.bg.ended.failed",
  stopped: "composer.bg.ended.stopped",
  ended: "composer.bg.ended.ended",
};

// The second column of a row: progress while running, how it ended after.
export function taskState(
  t: BackgroundTask,
  tr: ComposerTranslate = composerEnglish,
  lang?: UiLanguage,
): string {
  if (t.status === "scheduled")
    return t.next
      ? tr("composer.bg.next", { time: clock(t.next, lang) })
      : tr("composer.bg.scheduled");
  if (t.status !== "running")
    return ENDED[t.status] ? tr(ENDED[t.status]) : t.status;
  const parts: string[] = [];
  if (t.progress) parts.push(t.progress);
  if (t.cpu != null && t.cpu > 0) parts.push(`${t.cpu.toFixed(0)}% CPU`);
  if (t.rssKb) parts.push(memory(t.rssKb));
  return parts.join(" · ") || tr("composer.bg.running");
}

export function memory(kb: number): string {
  if (kb < 1024) return `${Math.round(kb)} KB`;
  if (kb < 1024 * 1024) return `${Math.round(kb / 1024)} MB`;
  return `${(kb / 1024 / 1024).toFixed(1)} GB`;
}

// One line for the collapsed tray: how many run, and the first of them.
export function summary(
  tasks: BackgroundTask[],
  now: number,
  tr: ComposerTranslate = composerEnglish,
  lang?: UiLanguage,
): string {
  const live = running(tasks);
  const waiting = scheduled(tasks);
  if (!live.length && waiting.length) {
    const first = waiting[0];
    const head =
      waiting.length === 1
        ? tr("composer.bg.summary.scheduledOne")
        : tr("composer.bg.summary.scheduledMany", {
            count: waiting.length,
          });
    return `${head} · ${taskTitle(first, tr)}${
      first.next
        ? " · " + tr("composer.bg.next", { time: clock(first.next, lang) })
        : ""
    }`;
  }
  if (!live.length) {
    const last = tasks[tasks.length - 1];
    return last
      ? tr("composer.bg.summary.finished", {
          kind: kindLabel(last.kind, tr),
          state: ENDED[last.status] ? tr(ENDED[last.status]) : last.status,
        })
      : "";
  }
  const head =
    live.length === 1
      ? tr("composer.bg.summary.backgroundOne")
      : tr("composer.bg.summary.backgroundMany", { count: live.length });
  const first = live[0];
  const time = elapsed(first, now);
  return `${head} · ${taskTitle(first, tr)}${time ? " " + time : ""}`;
}

const same = (a: BackgroundTask[], b: BackgroundTask[]) =>
  JSON.stringify(a) === JSON.stringify(b);

// The session's background work: read once, then from each telemetry update.
export function useBackground(sessionId: string | undefined): BackgroundTask[] {
  const [state, setState] = useState<{
    id?: string;
    tasks: BackgroundTask[];
  }>({ tasks: [] });
  useEffect(() => {
    if (!sessionId) return;
    let live = true;
    const set = (tasks: BackgroundTask[]) =>
      setState((s) =>
        s.id === sessionId && same(s.tasks, tasks)
          ? s
          : { id: sessionId, tasks },
      );
    const read = () =>
      api<{ background?: BackgroundTask[] }>(
        `sessions/${encodeURIComponent(sessionId)}/telemetry`,
      )
        .then((v) => live && set(v.background ?? []))
        .catch(() => {});
    void read();
    const update = (e: Event) => {
      const v = (e as CustomEvent).detail;
      if (v.session === sessionId) set(v.data?.background ?? []);
    };
    const reread = (e: Event) => {
      if ((e as CustomEvent).detail?.session === sessionId) void read();
    };
    window.addEventListener("workbench:telemetry", update);
    window.addEventListener("workbench:background", reread);
    return () => {
      live = false;
      window.removeEventListener("workbench:telemetry", update);
      window.removeEventListener("workbench:background", reread);
    };
  }, [sessionId]);
  return state.id === sessionId ? state.tasks : [];
}

export function backgroundChanged(session: string) {
  window.dispatchEvent(
    new CustomEvent("workbench:background", { detail: { session } }),
  );
}

// The Claude tool a foreground turn waits on that can move to the
// background (a Bash command or a subagent), by its tool_use id.
export function backgroundable(
  blocks: {
    key: string;
    kind: string;
    tool?: { name: string; status: string };
  }[],
): string | undefined {
  for (let i = blocks.length - 1; i >= 0; i--) {
    const b = blocks[i];
    if (b.kind === "user") return undefined;
    if (
      b.kind === "tool" &&
      b.tool?.status === "running" &&
      ["Bash", "Agent", "Task"].includes(b.tool.name)
    )
      return b.key;
  }
  return undefined;
}
