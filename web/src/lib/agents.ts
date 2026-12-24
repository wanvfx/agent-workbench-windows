// The Agents settings (internal/workbench/agents_api.go): which program runs
// each agent and where it keeps its data, and signing a CLI in from here.
//
// An agent is any CLI the registry knows about (multi-tool plan §5.1), not a
// fixed set: the id is a string and the list comes from /api/agents/setup.

export type AgentId = "claude" | "codex" | "agy" | "dsh";

export type Tr = (
  key: string,
  vars?: Record<string, string | number>,
) => string;

// Every agent, in the order lists show them: a short name for buttons and
// rows, and the product's own.
const AGENTS: Record<AgentId, { label: string; name: string }> = {
  claude: { label: "Claude", name: "Claude Code" },
  codex: { label: "Codex", name: "Codex" },
  agy: { label: "Antigravity", name: "Antigravity" },
  dsh: { label: "DSH", name: "DeepSeek Harness" },
};
export const AGENT_IDS = Object.keys(AGENTS) as AgentId[];

export const isAgent = (v: string | undefined): v is AgentId =>
  !!v && Object.hasOwn(AGENTS, v);

export const agentLabel = (agent: string): string =>
  isAgent(agent) ? AGENTS[agent].label : agent;

export const agentName = (agent: string): string =>
  isAgent(agent) ? AGENTS[agent].name : agent;

export type SignIn = {
  checked: boolean;
  signedIn: boolean;
  method?: string;
  account?: string;
  error?: string;
};

export type LoginState = {
  state:
    | "none"
    | "starting"
    | "waiting"
    | "verifying"
    | "done"
    | "failed"
    | "cancelled"
    | "expired";
  url?: string;
  code?: string;
  needsCode?: boolean;
  message?: string;
  started?: string;
};

export type AgentView = {
  name: string;
  // Whether this client can drive the agent in a conversation; false means
  // detected and configurable only (multi-tool plan §5.3).
  conversation?: boolean;
  // Found on this computer (or chosen in Settings): only an installed tool
  // can be shown in the picker; its switch is off and fixed otherwise.
  installed?: boolean;
  // A conversation can start now (installed, supported and configured): the
  // picker lists only these; the rest show in Settings → Agents alone.
  ready?: boolean;
  // The CLI can archive its own sessions (Codex): the sidebar offers Archive.
  archivable?: boolean;
  // This client can delete the CLI's own record: the sidebar offers Delete.
  deletable?: boolean;
  // Settings → Agents: hidden tools are left out of the picker.
  enabled?: boolean;
  program: {
    value?: string;
    source: "setting" | "path";
    path?: string;
    version?: string;
    error?: string;
    candidates: string[];
  };
  home: {
    value?: string;
    source: "setting" | "environment" | "default";
    path: string;
    env?: string;
    default: string;
    exists: boolean;
    error?: string;
    signIn: SignIn;
    loginCommand: string;
    readOnly?: boolean;
  };
  busy: number;
  login?: LoginState;
};

export type AgentsView = Record<AgentId, AgentView>;
export type AgentSetup = { path?: string; home?: string };
export type AgentsSetup = Record<AgentId, AgentSetup>;

// The ids the view reports, in registry order; used where a component iterates
// every tool instead of the fixed CORE_AGENTS.
export const agentIds = (view: AgentsView): AgentId[] =>
  Object.keys(view) as AgentId[];

// Whether a tool belongs in the new-session picker: a conversation can start
// with it now, and Settings has not hidden it. A tool that is installed but
// unconfigured (listed in CC Switch with no key, or never signed in) is left
// to Settings → Agents, where it still shows with its detection state.
export const pickable = (v: AgentView | undefined): boolean =>
  !!v && v.ready !== false && v.enabled !== false;

// The tools whose sessions this client can remove: it deletes the CLI's own
// record (Claude's .jsonl, DSH's session folder, agy's clean command, Codex's
// thread) and then its own row. Used by the sidebar's Delete (archive.go).
export const deletable: string[] = [
  "claude",
  "codex",
  "agy",
  "codebuddy",
  "dsh",
];

// The tools whose CLI has its own archive (Codex's `codex archive <id>`).
export const archivable: string[] = ["codex"];

// What the sidebar offers for a tool, from the last agents/setup answer (a
// tool it has no answer for keeps the old default, Claude's Hide only).
export function sessionOps(
  view: AgentsView | null,
  agent: string,
): { canArchive: boolean; canDelete: boolean } {
  const v = (view as Record<string, AgentView> | null)?.[agent];
  return {
    canArchive: v?.archivable ?? archivable.includes(agent),
    canDelete: v?.deletable ?? deletable.includes(agent),
  };
}

// The last agents/setup answer, kept for the whole page so the picker opens
// at once instead of waiting for the request (the server probes versions in
// the background now, but a cached answer is still the fastest first paint).
let cached: AgentsView | null = null;
export const cachedAgentsView = (): AgentsView | null => cached;
export const keepAgentsView = (v: AgentsView): void => {
  cached = v;
};

// Told when Settings changes an agent (saved path/home, or the show-in-picker
// switch): a page holding its own copy (the picker) reads again.
export const AGENTS_CHANGED_EVENT = "workbench:agents";
export const agentsChanged = (): void => {
  window.dispatchEvent(new CustomEvent(AGENTS_CHANGED_EVENT));
};

// What Settings saved, as the form edits it. Every tool the view reports is
// included, so a newly installed CLI's saved path and home are not dropped.
export function setupOf(view: AgentsView): AgentsSetup {
  return Object.fromEntries(
    agentIds(view).map((id) => [
      id,
      {
        path: view[id]?.program.value ?? "",
        home: view[id]?.home.value ?? "",
      },
    ]),
  ) as AgentsSetup;
}

const trim = (s?: string) => (s ?? "").trim();

export function sameSetup(a: AgentsSetup, b: AgentsSetup): boolean {
  const A = a as Record<string, AgentSetup>;
  const B = b as Record<string, AgentSetup>;
  const ids = new Set([...Object.keys(A), ...Object.keys(B)]);
  return [...ids].every(
    (id) =>
      trim(A[id]?.path) === trim(B[id]?.path) &&
      trim(A[id]?.home) === trim(B[id]?.home),
  );
}

// The automatic home, in words.
export function automaticHome(home: AgentView["home"], tr?: Tr): string {
  return home.env
    ? tr
      ? tr("lib.agents.home.env", { env: home.env })
      : `From the environment: ${home.env}`
    : tr
      ? tr("lib.agents.home.default", { path: home.default })
      : `Default: ${home.default}`;
}

// What the CLI says of its login.
export function signInText(s: SignIn | undefined, tr?: Tr): string {
  if (!s || (!s.checked && !s.error)) return "";
  if (s.error) return s.error;
  if (!s.signedIn) return tr ? tr("lib.agents.notSignedIn") : "Not signed in";
  return [tr ? tr("lib.agents.signedIn") : "Signed in", s.method, s.account]
    .filter(Boolean)
    .join(" · ");
}

export const LOGIN_METHODS = [
  {
    id: "claudeai",
    label: "Claude subscription",
    labelKey: "lib.agents.method.claudeai",
  },
  {
    id: "console",
    label: "Anthropic Console (API billing)",
    labelKey: "lib.agents.method.console",
  },
  { id: "sso", label: "Single sign-on", labelKey: "lib.agents.method.sso" },
];

// Whether a login still needs the page.
export function loginActive(l?: LoginState): boolean {
  return (
    !!l &&
    (l.state === "starting" || l.state === "waiting" || l.state === "verifying")
  );
}

export function loginText(l: LoginState, tr?: Tr): string {
  switch (l.state) {
    case "starting":
      return tr
        ? tr("lib.agents.login.starting")
        : "Starting the sign-in…";
    case "waiting":
      return l.needsCode
        ? tr
          ? tr("lib.agents.login.waitingCode")
          : "Open the sign-in page, sign in, then paste the code it shows."
        : tr
          ? tr("lib.agents.login.waiting")
          : "Open the link on any device and enter the code.";
    case "verifying":
      return tr ? tr("lib.agents.login.verifying") : "Checking the code…";
    case "done":
      return tr ? tr("lib.agents.login.done") : "Signed in.";
    case "cancelled":
      return tr ? tr("lib.agents.login.cancelled") : "Sign-in cancelled.";
    case "expired":
      return l.message || (tr ? tr("lib.agents.login.expired") : "The sign-in expired.");
    case "failed":
      return l.message || (tr ? tr("lib.agents.login.failed") : "The sign-in failed.");
  }
  return "";
}
