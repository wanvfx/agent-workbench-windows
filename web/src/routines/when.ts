// Routines: messages and commands the workbench runs on a schedule
// (internal/workbench/routine.go, docs/architecture.md#routines). Types and the pure parts of
// the form.
import type { Options } from "../AgentControls";
import type { AgentId } from "../lib/agents";
import { routinesPart } from "../i18n/parts/routines";

// A translator: useI18n()'s t, or the English fallback below.
export type Translate = (
  key: string,
  vars?: Record<string, string | number>,
) => string;

const fillVars = (s: string, v?: Record<string, string | number>) =>
  v ? s.replace(/\{(\w+)\}/g, (m, k) => (k in v ? String(v[k]) : m)) : s;

// English fallback for pure helpers called without a translator (tests, and
// callers that do not render UI).
export const englishT: Translate = (key, vars) =>
  fillVars(
    (routinesPart.en as unknown as Record<string, string>)[key] ?? key,
    vars,
  );

export type When =
  | { kind: "once"; at: string }
  | { kind: "daily"; time: string; days?: number[] }
  | { kind: "interval"; minutes: number }
  | { kind: "cron"; cron: string };

export type RoutineTarget =
  | { kind: "session"; session: string }
  | { kind: "assistant"; assistant: string; background?: boolean }
  | { kind: "new"; agent: AgentId; cwd: string; options?: Options };

export type RoutineCommand = {
  run: string;
  dir: string;
  timeoutMin?: number;
  notifyOnOutput?: boolean;
};

export type RoutineRun = {
  id: string;
  routine: string;
  name: string;
  due: string;
  started: string;
  finished?: string;
  status:
    | "running"
    | "waiting"
    | "held"
    | "sent"
    | "queued"
    | "done"
    | "failed"
    | "skipped"
    | "merged";
  session?: string;
  // The assistant whose lane it went through (docs/architecture.md#routines).
  assistant?: string;
  // merged: the run that carried its output; on that run, how many runs
  // went with it.
  mergedInto?: string;
  merged?: number;
  // held: the routine whose work holds the lane now, and its session.
  behind?: string;
  behindSession?: string;
  exit?: number;
  output?: string;
  error?: string;
  notify?: boolean;
  // A message run: the agent's last reply in its turn (in a list, its first
  // line). forYou: the reply is for the user, shown to them until seen.
  report?: string;
  forYou?: boolean;
  seen?: string;
};

export type Routine = {
  id: string;
  name: string;
  message?: string;
  enabled: boolean;
  when: When;
  target?: RoutineTarget;
  command?: RoutineCommand;
  createdBy: string;
  created: string;
  next?: string;
  last?: RoutineRun;
  // Its latest runs, newest first, outputs cut to their first line
  // (routineRecentShown in routine.go): the heartbeat.
  recent?: RoutineRun[];
  // Its assistant is turned off: it waits.
  assistantOff?: boolean;
  // What its command prints waits for the user's approval (docs/architecture.md#background-runs), with
  // a file to look at first; its runs that wait, oldest first.
  approve?: boolean;
  preview?: string;
  // Its runs that wait for their assistant's other routine work to finish
  // (docs/architecture.md#routines), oldest first.
  held?: RoutineRun[];
  waiting?: RoutineRun[];
  // Its newest run whose report is for the user and not yet seen.
  report?: RoutineRun;
};

// Keys: the names are shown in the routine dialog and its schedule text.
export const DAYS = [
  "routines.day.sun",
  "routines.day.mon",
  "routines.day.tue",
  "routines.day.wed",
  "routines.day.thu",
  "routines.day.fri",
  "routines.day.sat",
];

const two = (n: number) => String(n).padStart(2, "0");

// "Every 2 hours", "Daily at 09:00", "Mon, Fri at 17:00", "Once on …".
export function describeWhen(w: When, t: Translate = englishT): string {
  switch (w.kind) {
    case "once":
      return t("routines.when.once", {
        time: shortTime(w.at, undefined, t),
      });
    case "daily": {
      const days = [...(w.days ?? [])].sort((a, b) => a - b);
      if (!days.length || days.length === 7)
        return t("routines.when.daily", { time: w.time });
      if (days.join() === "1,2,3,4,5")
        return t("routines.when.weekdays", { time: w.time });
      return t("routines.when.days", {
        days: days
          .map((d) => t(DAYS[d]))
          .join(t("routines.when.daySeparator")),
        time: w.time,
      });
    }
    case "interval": {
      const m = w.minutes;
      if (m % (24 * 60) === 0) return every(m / (24 * 60), "day", t);
      if (m % 60 === 0) return every(m / 60, "hour", t);
      return every(m, "minute", t);
    }
    case "cron":
      return t("routines.when.cron", { cron: w.cron });
  }
}

function every(
  n: number,
  unit: "day" | "hour" | "minute",
  t: Translate,
): string {
  if (n === 1)
    return t(
      unit === "day"
        ? "routines.when.everyDay"
        : unit === "hour"
          ? "routines.when.everyHour"
          : "routines.when.everyMinute",
    );
  return t(
    unit === "day"
      ? "routines.when.everyDays"
      : unit === "hour"
        ? "routines.when.everyHours"
        : "routines.when.everyMinutes",
    { n },
  );
}

// A time as the list shows it: today's by the clock, others with the date.
export function shortTime(
  iso: string,
  now = new Date(),
  t: Translate = englishT,
): string {
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return "";
  const clock = `${two(d.getHours())}:${two(d.getMinutes())}`;
  if (d.toDateString() === now.toDateString())
    return t("routines.time.today", { time: clock });
  const tomorrow = new Date(now);
  tomorrow.setDate(now.getDate() + 1);
  if (d.toDateString() === tomorrow.toDateString())
    return t("routines.time.tomorrow", { time: clock });
  return `${d.getFullYear()}-${two(d.getMonth() + 1)}-${two(d.getDate())} ${clock}`;
}

// Whether a routine runs, and when next, as every list says it
// (routines/RoutineLine.tsx). An on routine with no next time (a once
// routine that ran) says nothing.
export function routineState(
  r: Routine,
  now = new Date(),
  t: Translate = englishT,
): string {
  if (r.assistantOff) return t("routines.state.assistantOff");
  const run = underWay(r);
  if (run)
    return t("routines.state.running", {
      time: since(run.started, now.getTime(), t),
    });
  if (!r.enabled) return t("routines.state.off");
  return r.next
    ? t("routines.state.next", { time: shortTime(r.next, now, t) })
    : "";
}

// The value of a datetime-local input for a time, and back.
export function localInput(d: Date): string {
  return `${d.getFullYear()}-${two(d.getMonth() + 1)}-${two(d.getDate())}T${two(d.getHours())}:${two(d.getMinutes())}`;
}
export function fromLocalInput(v: string): string | undefined {
  const d = new Date(v);
  return Number.isNaN(d.getTime()) ? undefined : d.toISOString();
}

// The form's state: every field, whichever kind is chosen.
export type Draft = {
  id?: string;
  name: string;
  what: "message" | "command";
  message: string;
  run: string;
  dir: string;
  timeoutMin: number;
  notifyOnOutput: boolean;
  // command only: keep the output, or hand it to the target.
  handOff: boolean;
  target: "session" | "new" | "assistant";
  session?: string;
  // The assistant's folder name (lib/assistants.ts).
  assistant: string;
  agent: AgentId;
  cwd: string;
  whenKind: When["kind"];
  at: string;
  time: string;
  days: number[];
  every: number;
  unit: "minutes" | "hours" | "days";
  // cron: the expression.
  cron: string;
  enabled: boolean;
};

export function newDraft(session?: string, cwd = "", now = new Date()): Draft {
  const later = new Date(now.getTime() + 60 * 60 * 1000);
  later.setMinutes(0, 0, 0);
  return {
    name: "",
    what: "message",
    message: "",
    run: "",
    dir: cwd,
    timeoutMin: 10,
    notifyOnOutput: false,
    handOff: false,
    target: session ? "session" : "new",
    session,
    assistant: "",
    agent: "claude",
    cwd,
    whenKind: "daily",
    at: localInput(later),
    time: "09:00",
    days: [],
    every: 1,
    unit: "hours",
    cron: "",
    enabled: true,
  };
}

export function draftOf(r: Routine): Draft {
  const d = newDraft(
    r.target?.kind === "session" ? r.target.session : undefined,
  );
  d.id = r.id;
  d.name = r.name;
  d.enabled = r.enabled;
  d.message = r.message ?? "";
  if (r.command) {
    d.what = "command";
    d.run = r.command.run;
    d.dir = r.command.dir;
    d.timeoutMin = r.command.timeoutMin ?? 10;
    d.notifyOnOutput = !!r.command.notifyOnOutput;
    d.handOff = !!r.target;
  }
  if (r.target?.kind === "assistant") {
    d.target = "assistant";
    d.assistant = r.target.assistant;
  }
  if (r.target?.kind === "new") {
    d.target = "new";
    d.agent = r.target.agent;
    d.cwd = r.target.cwd;
  }
  d.whenKind = r.when.kind;
  if (r.when.kind === "once") d.at = localInput(new Date(r.when.at));
  if (r.when.kind === "daily") {
    d.time = r.when.time;
    d.days = r.when.days ?? [];
  }
  if (r.when.kind === "cron") d.cron = r.when.cron;
  if (r.when.kind === "interval") {
    const m = r.when.minutes;
    if (m % (24 * 60) === 0) [d.every, d.unit] = [m / (24 * 60), "days"];
    else if (m % 60 === 0) [d.every, d.unit] = [m / 60, "hours"];
    else [d.every, d.unit] = [m, "minutes"];
  }
  return d;
}

const UNIT = { minutes: 1, hours: 60, days: 24 * 60 };

// What the server takes, or why the form cannot be sent yet.
export function routineOf(
  d: Draft,
  t: Translate = englishT,
): { routine: Partial<Routine> } | { error: string } {
  let when: When;
  if (d.whenKind === "once") {
    const at = fromLocalInput(d.at);
    if (!at) return { error: t("routines.error.chooseWhen") };
    when = { kind: "once", at };
  } else if (d.whenKind === "daily") {
    if (!/^\d\d:\d\d$/.test(d.time))
      return { error: t("routines.error.chooseTime") };
    when = { kind: "daily", time: d.time, days: d.days };
  } else if (d.whenKind === "cron") {
    const cron = d.cron.trim();
    if (!cron) return { error: t("routines.error.cron") };
    when = { kind: "cron", cron };
  } else {
    const minutes = Math.round(d.every * UNIT[d.unit]);
    if (!(minutes >= 5)) return { error: t("routines.error.minInterval") };
    when = { kind: "interval", minutes };
  }
  const sends = d.what === "message" || d.handOff;
  let target: RoutineTarget | undefined;
  if (sends) {
    if (d.target === "session") {
      if (!d.session) return { error: t("routines.error.chooseSession") };
      target = { kind: "session", session: d.session };
    } else if (d.target === "assistant") {
      if (!d.assistant) return { error: t("routines.error.chooseAssistant") };
      target = { kind: "assistant", assistant: d.assistant };
    } else {
      if (!d.cwd.trim()) return { error: t("routines.error.chooseFolder") };
      target = { kind: "new", agent: d.agent, cwd: d.cwd };
    }
  }
  if (d.what === "message" && !d.message.trim())
    return { error: t("routines.error.writeMessage") };
  let command: RoutineCommand | undefined;
  if (d.what === "command") {
    if (!d.run.trim()) return { error: t("routines.error.writeCommand") };
    if (!d.dir.trim()) return { error: t("routines.error.chooseRunFolder") };
    command = {
      run: d.run.trim(),
      dir: d.dir,
      timeoutMin: d.timeoutMin,
      notifyOnOutput: d.notifyOnOutput,
    };
  }
  return {
    routine: {
      name: d.name.trim(),
      enabled: d.enabled,
      when,
      target,
      command,
      message: sends ? d.message : "",
    },
  };
}

// A message a routine sent starts with "[Routine: name]" and a blank line
// (routineText in routine.go); the transcript shows that as a label.
// Agent Workbench's own messages (a welcome, setting an assistant up) start
// "[Workbench: name]" (welcome.go).
export function routineLabel(
  text: string,
): { kind: "Routine" | "Workbench"; name: string; rest: string } | undefined {
  const m = /^\[(Routine|Workbench): ([^\]\n]*)\]\n\n?/.exec(text);
  if (!m) return undefined;
  return {
    kind: m[1] as "Routine" | "Workbench",
    name: m[2],
    rest: text.slice(m[0].length).replace(REPORT_NOTE, ""),
  };
}

// What the workbench adds to a routine's message about the reply being its
// report (reportNote in routine.go): for the agent, not shown.
const REPORT_NOTE =
  /\n\n\(Workbench: your last reply is shown to the user as this routine's report\.[^\n]*\)$/;

// What a run did, in a few words.
export function runSummary(run: RoutineRun, t: Translate = englishT): string {
  switch (run.status) {
    case "running":
      return t("routines.summary.running");
    case "waiting":
      return t("routines.summary.waiting");
    case "held":
      return (
        t("routines.summary.held") +
        (run.behind
          ? t("routines.summary.heldAfter", { behind: run.behind })
          : "")
      );
    case "merged":
      return t("routines.summary.merged");
    case "sent":
      return (
        t("routines.summary.sent") +
        (run.merged
          ? t(
              run.merged === 1
                ? "routines.summary.sentWithOne"
                : "routines.summary.sentWithMany",
              { n: run.merged },
            )
          : "")
      );
    case "queued":
      return t("routines.summary.queued");
    case "done":
      return run.exit !== undefined && !run.session
        ? t("routines.summary.finished")
        : t("routines.summary.answered");
    case "failed":
      return run.error
        ? t("routines.summary.failedWith", { error: run.error })
        : t("routines.summary.failed");
    case "skipped":
      return run.error
        ? t("routines.summary.skippedWith", { error: run.error })
        : t("routines.summary.skipped");
  }
}

// What a run amounts to, for the heartbeat (Heartbeat.tsx):
// active: under way; waiting: its output waits for the user's approval;
// delivered: an agent answered or the command printed;
// failed; quiet: it ran and had nothing to say (a command that printed
// nothing skips sending it, routine.go endRun "nothing printed"); missed: it
// did not run (the computer slept, its assistant was off, the previous run
// still ran).
export type RunKind =
  "active" | "waiting" | "delivered" | "failed" | "quiet" | "missed";

// A run under way: its command runs, or the agent works on what it handed
// over (in a conversation or in the background), or its message waits in
// the conversation's queue. Held and waiting runs wait instead.
export const runUnderWay = (run?: RoutineRun) =>
  !!run && ["running", "sent", "queued"].includes(run.status);

// The routine's run under way, if one is.
export function underWay(r: Routine): RoutineRun | undefined {
  return [r.last, ...(r.recent ?? [])].find(runUnderWay);
}

// Where a run under way is: "running its command", "in the background", …
export function whereRuns(
  run: RoutineRun,
  t: Translate = englishT,
): string {
  if (run.status === "running") return t("routines.where.runningCommand");
  if (run.status === "queued") return t("routines.where.queued");
  return run.session
    ? t("routines.where.conversation")
    : t("routines.where.background");
}

export function runKind(run: RoutineRun): RunKind {
  switch (run.status) {
    case "running":
    case "held":
    case "sent":
    case "queued":
      return "active";
    case "merged":
      // Its output went out with another run, which shows what came of it.
      return "quiet";
    case "waiting":
      return "waiting";
    case "failed":
      return "failed";
    case "done":
      return run.session || run.output?.trim() ? "delivered" : "quiet";
    case "skipped":
      // Dismissed by the user instead of approved (routine.go ApproveRun).
      return run.error?.startsWith("nothing printed") ||
        run.error?.startsWith("dismissed")
        ? "quiet"
        : "missed";
  }
}

// How long a run took: "4.9 s", "2 min", "1 h 5 min"; "" while it runs.
export function runDuration(
  run: RoutineRun,
  t: Translate = englishT,
): string {
  if (!run.finished) return "";
  return span(Date.parse(run.finished) - Date.parse(run.started), true, t);
}

// How long since a run started, in the same words.
export function since(
  started: string,
  now = Date.now(),
  t: Translate = englishT,
): string {
  return span(Math.max(0, now - Date.parse(started)), false, t);
}

function span(ms: number, tenths = true, t: Translate = englishT): string {
  if (!(ms >= 0)) return "";
  if (!tenths && ms < 60_000)
    return t("routines.duration.seconds", { n: Math.floor(ms / 1000) });
  if (ms < 60_000)
    return t("routines.duration.seconds", {
      n: (ms / 1000).toFixed(ms < 10_000 ? 1 : 0),
    });
  const min = Math.round(ms / 60_000);
  if (min < 60) return t("routines.duration.minutes", { n: min });
  const h = Math.floor(min / 60);
  const rest = min % 60;
  return rest
    ? t("routines.duration.hoursMinutes", { h, m: rest })
    : t("routines.duration.hours", { h });
}

const KIND_WORD: Record<RunKind, string> = {
  delivered: "routines.heartbeat.word.delivered",
  failed: "routines.heartbeat.word.failed",
  quiet: "routines.heartbeat.word.quiet",
  missed: "routines.heartbeat.word.missed",
  active: "routines.heartbeat.word.active",
  waiting: "routines.heartbeat.word.waiting",
};

// The heartbeat in words: "24 runs: 22 quiet, 1 sent, 1 failed".
export function heartbeatSummary(
  runs: RoutineRun[],
  t: Translate = englishT,
): string {
  if (!runs.length) return t("routines.heartbeat.none");
  const count = new Map<RunKind, number>();
  for (const r of runs) count.set(runKind(r), (count.get(runKind(r)) ?? 0) + 1);
  const order: RunKind[] = [
    "active",
    "waiting",
    "quiet",
    "delivered",
    "failed",
    "missed",
  ];
  const parts = order
    .filter((k) => count.get(k))
    .map((k) =>
      t("routines.heartbeat.part", {
        n: count.get(k) ?? 0,
        word: t(KIND_WORD[k]),
      }),
    );
  return t(
    runs.length === 1
      ? "routines.heartbeat.summary"
      : "routines.heartbeat.summaryMany",
    {
      n: runs.length,
      parts: parts.join(t("routines.heartbeat.separator")),
    },
  );
}

// What a quiet run did, in a few words; others say it with runSummary.
export function runResult(run: RoutineRun, t: Translate = englishT): string {
  if (run.status === "merged") return t("routines.result.merged");
  if (runKind(run) === "quiet")
    return run.status !== "skipped"
      ? t("routines.result.quietFinished")
      : run.error?.startsWith("dismissed")
        ? t("routines.result.dismissed")
        : t("routines.result.printedNothing");
  if (run.status === "skipped")
    return run.error
      ? t("routines.result.missedWith", { error: run.error })
      : t("routines.result.missed");
  const printed = firstLine(run.output);
  if (run.status === "done" && !run.session && printed)
    return t("routines.result.printed", { text: printed });
  return runSummary(run, t);
}

// The first line of an output that has text, cut short.
export function firstLine(out = ""): string {
  const line = out
    .split("\n")
    .map((l) => l.trim())
    .find(Boolean);
  if (!line) return "";
  return line.length > 120 ? line.slice(0, 120) + "…" : line;
}
