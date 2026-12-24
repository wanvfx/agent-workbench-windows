import { useEffect, useRef, useState } from "react";
import { useI18n } from "./i18n";
import { liveT, type Translate } from "./transcript/liveI18n";
import { storageKey } from "./lib/base";
import { agentLabel } from "./lib/agents";

// Sessions that wait for the user (an approval, a question, a plan to decide
// on; computed by the server, internal/workbench/attention.go): counted in
// the tab title, and announced by a desktop notification while the page is
// in the background.

export type Attention = "approval" | "question" | "plan";
type Waiting = {
  id: string;
  agent: string;
  title: string;
  attention?: string;
};

// Keys resolved at access time, so consumers that already render this map
// follow the current interface language without holding stale text.
const ATTENTION_LABEL_KEYS: Record<string, string> = {
  approval: "attention.label.approval",
  question: "attention.label.question",
  plan: "attention.label.plan",
};
export const ATTENTION_LABEL: Record<string, string> = {
  get approval() {
    return liveT()(ATTENTION_LABEL_KEYS.approval);
  },
  get question() {
    return liveT()(ATTENTION_LABEL_KEYS.question);
  },
  get plan() {
    return liveT()(ATTENTION_LABEL_KEYS.plan);
  },
};
const ATTENTION_PHRASE: Record<string, string> = {
  approval: "attention.phrase.approval",
  question: "attention.phrase.question",
  plan: "attention.phrase.plan",
};
// On the button that takes the reader to what the session waits for, in its
// timeline. Resolved at access time like the labels, so it follows the
// interface language.
const ATTENTION_SHORT_KEYS: Record<string, string> = {
  approval: "attention.short.approval",
  question: "attention.short.question",
  plan: "attention.short.plan",
};
export const ATTENTION_SHORT: Record<string, string> = {
  get approval() {
    return liveT()(ATTENTION_SHORT_KEYS.approval);
  },
  get question() {
    return liveT()(ATTENTION_SHORT_KEYS.question);
  },
  get plan() {
    return liveT()(ATTENTION_SHORT_KEYS.plan);
  },
};

export const needsYou = (s: { attention?: string }) =>
  !!s.attention && s.attention in ATTENTION_LABEL;

export const titleWith = (base: string, count: number) =>
  count > 0 ? `(${count}) ${base}` : base;

// The sessions to announce: those that now wait for something they did not
// wait for before. The first list a page sees is taken as known.
export function newlyWaiting<S extends Waiting>(
  before: Map<string, string> | null,
  sessions: S[],
): S[] {
  if (!before) return [];
  return sessions.filter(
    (s) => needsYou(s) && before.get(s.id) !== s.attention,
  );
}

export function notificationFor(
  s: Waiting,
  tr: Translate = liveT(),
): { title: string; body: string } {
  const agent = agentLabel(s.agent);
  const phraseKey = ATTENTION_PHRASE[s.attention ?? ""];
  return {
    title: tr("attention.notifyTitle", {
      agent,
      phrase: phraseKey
        ? tr(phraseKey)
        : tr("attention.phrase.default"),
    }),
    body: s.title,
  };
}

// Desktop notifications, per browser. They need a secure page (https or
// localhost) and the browser's permission, asked for when turned on.
const NOTIFY_KEY = "workbench:notify";
export type NotifyState =
  "unsupported" | "blocked" | "off" | "on" | "needs-permission";

const supported = () =>
  typeof window !== "undefined" &&
  "Notification" in window &&
  window.isSecureContext;

function wanted(): boolean {
  try {
    return localStorage.getItem(NOTIFY_KEY) !== "off";
  } catch {
    return true;
  }
}

export function notifyState(): NotifyState {
  if (!supported()) return "unsupported";
  if (Notification.permission === "denied") return "blocked";
  if (!wanted()) return "off";
  return Notification.permission === "granted" ? "on" : "needs-permission";
}

export async function setNotify(on: boolean): Promise<NotifyState> {
  try {
    localStorage.setItem(NOTIFY_KEY, on ? "on" : "off");
  } catch {
    // Remembered for this page view only.
  }
  if (on && supported() && Notification.permission === "default")
    await Notification.requestPermission().catch(() => "default");
  window.dispatchEvent(new CustomEvent("workbench:notify"));
  return notifyState();
}

export function useNotifyState(): NotifyState {
  const [state, setState] = useState(notifyState);
  useEffect(() => {
    const update = () => setState(notifyState());
    window.addEventListener("workbench:notify", update);
    window.addEventListener("focus", update);
    return () => {
      window.removeEventListener("workbench:notify", update);
      window.removeEventListener("focus", update);
    };
  }, []);
  return state;
}

const background = () =>
  document.visibilityState !== "visible" || !document.hasFocus();

// Keeps the tab title and the notifications in step with the sessions.
export function useAttention<S extends Waiting>(
  sessions: S[],
  ready: boolean,
  onOpen: (id: string) => void,
  // Other things waiting for the user (runs to approve), counted in the title.
  extra = 0,
): S[] {
  const { t: tr } = useI18n();
  const waiting = sessions.filter(needsYou);
  const base = useRef(document.title.replace(/^\(\d+\) /, ""));
  const known = useRef<Map<string, string> | null>(null);
  const open = useRef(onOpen);
  open.current = onOpen;
  useEffect(() => {
    document.title = titleWith(base.current, waiting.length + extra);
  }, [waiting.length, extra]);
  useEffect(() => {
    if (!ready) return;
    const fresh = newlyWaiting(known.current, sessions);
    known.current = new Map(
      sessions.filter(needsYou).map((s) => [s.id, s.attention!]),
    );
    if (!fresh.length || notifyState() !== "on" || !background()) return;
    for (const s of fresh) {
      const { title, body } = notificationFor(s, tr);
      try {
        const n = new Notification(title, { body, tag: "workbench:" + s.id });
        n.onclick = () => {
          window.focus();
          open.current(s.id);
          n.close();
        };
      } catch {
        // Some browsers only notify from a service worker.
      }
    }
  }, [sessions, ready]);
  return waiting;
}

// A routine run ended (routines/when.ts): failures always notify, and so do
// runs the server marked (an agent's reply it did not say was nothing for
// the user, or a command printed what its routine asked to hear about), and
// runs that wait for approval; only while this page is in the background,
// like the attention notifications. A report also waits in its assistant's
// bell until seen, for a page that was closed or in front.
export function notifyRun(
  run: {
    id: string;
    name: string;
    status: string;
    session?: string;
    error?: string;
    output?: string;
    notify?: boolean;
    report?: string;
    forYou?: boolean;
  },
  onOpen: (id: string) => void,
  tr: Translate = liveT(),
) {
  const waiting = run.status === "waiting";
  const ended = run.status === "done" || run.status === "failed";
  if (!(ended || waiting) || !(run.notify || run.status === "failed")) return;
  if (notifyState() !== "on" || !background()) return;
  const report = run.status === "done" && run.forYou && run.report?.trim();
  const title = waiting
    ? tr("attention.run.waiting", { name: run.name })
    : run.status === "failed"
      ? tr("attention.run.failed", { name: run.name })
      : report
        ? tr("attention.run.report", { name: run.name })
        : tr("attention.run.done", { name: run.name });
  // A waiting run's output is not shown here: the user looks at it in its
  // assistant's preview first.
  const body = waiting
    ? tr("attention.run.waitingBody")
    : run.status === "failed"
      ? run.error || tr("attention.run.seeSettings")
      : report
        ? report
        : run.session
          ? tr("attention.run.answered")
          : run.output?.trim()
            ? run.output.trim().slice(-200)
            : tr("attention.run.seeSettings");
  try {
    const n = new Notification(title, {
      body,
      tag: "workbench:routine:" + run.id,
    });
    n.onclick = () => {
      window.focus();
      if (run.session) onOpen(run.session);
      n.close();
    };
  } catch {
    // Some browsers only notify from a service worker.
  }
}

// A memory update from a conversation ended (lib/assistants.ts): what it
// remembered, or that it failed; like notifyRun, only in the background.
export function notifyChange(
  c: {
    id: string;
    kind: string;
    status: string;
    title: string;
    session?: string;
    summary?: string;
    error?: string;
    files?: string[];
  },
  onOpen: (id: string) => void,
  tr: Translate = liveT(),
) {
  if (c.kind !== "ingest") return;
  const failed = c.status === "failed";
  if (!failed && !(c.status === "done" && c.files?.length)) return;
  if (notifyState() !== "on" || !background()) return;
  try {
    const n = new Notification(
      failed
        ? tr("attention.memory.failed")
        : tr("attention.memory.updated"),
      {
        body: (failed ? c.error : c.summary) || c.title,
        tag: "workbench:change:" + c.id,
      },
    );
    n.onclick = () => {
      window.focus();
      if (c.session) onOpen(c.session);
      n.close();
    };
  } catch {
    // Some browsers only notify from a service worker.
  }
}
