import type { RemoteAccess } from "./access";

type Tr = (key: string, vars?: Record<string, string | number>) => string;

// What the About tab shows (internal/workbench/about.go).
export type AboutAgent = {
  name: string;
  path?: string;
  version?: string;
  error?: string;
  features?: string[];
  missing?: string[];
  // Where the program and the home come from (Settings → Agents).
  source?: "setting" | "path";
  home?: string;
  homeSource?: "setting" | "environment" | "default";
};
// The last update, as the updater wrote it (update.json).
export type UpdateStatus = {
  state:
    | "starting"
    | "downloading"
    | "verifying"
    | "installing"
    | "done"
    | "failed"
    | "rolled-back";
  from?: string;
  to?: string;
  error?: string;
  log?: string;
  at: string;
};

export type About = {
  workbench: {
    version: string;
    build?: string;
    go?: string;
    platform?: string;
    dataDir?: string;
    instance?: string;
    listen?: string;
    engines?: string;
    started?: string;
    autostart?: string;
    repo?: string;
    license?: string;
  };
  // Install and restart (docs/architecture.md#this-computer): whether it can, and the last update.
  update?: {
    can: boolean;
    blocked?: string;
    last?: UpdateStatus;
  };
  agents: AboutAgent[];
  data: {
    storageBytes?: number;
    retentionDays?: number;
    sessions?: Record<string, number>;
  };
};

export const AGENT_NAMES: Record<string, string> = {
  claude: "Claude Code",
  codex: "Codex",
  agy: "Antigravity",
  gemini: "Gemini CLI",
  opencode: "OpenCode",
  kimi: "Kimi Code",
  grok: "Grok Build",
  codebuddy: "CodeBuddy CLI",
  copilot: "GitHub Copilot CLI",
  mcode: "MiniMax Code",
  omp: "Oh My Pi",
  pi: "Pi",
  hermes: "Hermes Agent",
  dsh: "DeepSeek",
  openclaw: "OpenClaw",
  qoder: "Qoder CLI",
  zcode: "ZCode",
  workbuddy: "WorkBuddy",
};

// The display name of a tool; an unknown id shows itself.
export const agentName = (id: string): string => AGENT_NAMES[id] ?? id;

// How long the workbench has run: "3d 4h", "2h 5m", "4m".
export function uptime(
  started: string | undefined,
  now = Date.now(),
  tr?: Tr,
): string {
  if (!started) return "";
  const ms = now - Date.parse(started);
  if (!Number.isFinite(ms) || ms < 0) return "";
  const m = Math.floor(ms / 60000);
  const h = Math.floor(m / 60);
  const d = Math.floor(h / 24);
  if (d > 0)
    return tr
      ? tr("lib.about.uptime.dh", { d, h: h % 24 })
      : `${d}d ${h % 24}h`;
  if (h > 0)
    return tr ? tr("lib.about.uptime.hm", { h, m: m % 60 }) : `${h}h ${m % 60}m`;
  return tr
    ? tr("lib.about.uptime.m", { m: Math.max(m, 0) })
    : `${Math.max(m, 0)}m`;
}

export function bytes(n: number | undefined): string {
  if (n === undefined) return "";
  return n >= 1048576
    ? (n / 1048576).toFixed(1) + " MB"
    : Math.ceil(n / 1024) + " KB";
}

const parts = (v: string) => {
  const m = /^v?(\d+)\.(\d+)\.(\d+)/.exec(v.trim());
  return m ? m.slice(1).map(Number) : null;
};

// Whether latest is a newer release than current; never for builds that
// are not releases ("dev", a commit).
export function newer(current: string, latest: string): boolean {
  const a = parts(current);
  const b = parts(latest);
  if (!a || !b) return false;
  for (let i = 0; i < 3; i++) if (a[i] !== b[i]) return b[i] > a[i];
  return false;
}

export const ENGINES: Record<string, string> = {
  systemd: "systemd units",
  direct: "child processes",
};

// The engine's name for the page, translated when a translator is given.
export function engineText(engines: string | undefined, tr?: Tr): string {
  if (!engines) return "";
  if (tr)
    return engines === "systemd"
      ? tr("lib.about.engine.systemd")
      : engines === "direct"
        ? tr("lib.about.engine.direct")
        : engines;
  return ENGINES[engines] ?? engines;
}

// The connection this page has, one line each, for the Access tab's card.
export type ConnectionLine = { text: string; warn?: boolean };
export function connection(
  o: {
    thisComputer: boolean;
    localSignin: boolean;
    remoteAccess: RemoteAccess;
    signedIn?: number;
    protocol: string;
    originRefused: boolean;
  },
  tr?: Tr,
): ConnectionLine[] {
  const text = (
    key: string,
    vars: Record<string, string | number>,
    en: string,
  ) => (tr ? tr(key, vars) : en);
  const method =
    o.remoteAccess === "password"
      ? tr
        ? tr("lib.about.method.password")
        : "a password"
      : tr
        ? tr("lib.about.method.pairing")
        : "the pairing code";
  const lines: ConnectionLine[] = [
    {
      text: o.thisComputer
        ? o.localSignin
          ? text(
              "lib.about.conn.localSignedIn",
              { method },
              `This computer, signed in with ${method} (sign in on this computer is on)`,
            )
          : text(
              "lib.about.conn.localOpen",
              {},
              "This computer: no sign-in needed",
            )
        : text(
            "lib.about.conn.remoteSignedIn",
            { method },
            `Another device, signed in with ${method}`,
          ),
    },
  ];
  if (o.protocol === "https:")
    lines.push({ text: text("lib.about.conn.https", {}, "Encrypted (HTTPS)") });
  else if (o.thisComputer)
    lines.push({
      text: text(
        "lib.about.conn.localHttp",
        {},
        "Plain HTTP, within this computer",
      ),
    });
  else
    lines.push({
      text: text(
        "lib.about.conn.remoteHttp",
        {},
        "Plain HTTP: what you send crosses the network unencrypted. Use HTTPS or a VPN on networks you don't trust.",
      ),
      warn: true,
    });
  if (o.originRefused)
    lines.push({
      text: text(
        "lib.about.conn.origin",
        {},
        "This address is not an allowed origin: changes made here are refused.",
      ),
      warn: true,
    });
  lines.push({
    text:
      o.remoteAccess === "off"
        ? text("lib.about.conn.remoteOff", {}, "Other devices: off")
        : o.remoteAccess === "pairing"
          ? text(
              "lib.about.conn.remotePairing",
              { n: o.signedIn ?? 0 },
              `Other devices: pairing code · ${o.signedIn ?? 0} signed in`,
            )
          : text(
              "lib.about.conn.remotePassword",
              {},
              "Other devices: password",
            ),
  });
  return lines;
}

// A plain-text summary for bug reports, as `agent-workbench doctor` prints.
export function diagnostics(a: About, now = Date.now(), tr?: Tr): string {
  const w = a.workbench;
  const text = (
    key: string,
    vars: Record<string, string | number>,
    en: string,
  ) => (tr ? tr(key, vars) : en);
  const sourceName = (source: string) =>
    tr ? tr(`lib.about.source.${source}`) : source;
  const lines = [
    `agent-workbench ${w.version} (${w.platform ?? ""}, ${w.go ?? ""})`,
    w.build &&
      text("lib.about.diag.webBuild", { build: w.build }, `web build: ${w.build}`),
    w.started &&
      text(
        "lib.about.diag.runningFor",
        { time: uptime(w.started, now, tr) },
        `running for: ${uptime(w.started, now)}`,
      ),
    w.engines &&
      text(
        "lib.about.diag.engines",
        { engines: engineText(w.engines, tr) },
        `engines: ${ENGINES[w.engines] ?? w.engines}`,
      ),
    w.instance &&
      text(
        "lib.about.diag.instance",
        { instance: w.instance },
        `instance: ${w.instance}`,
      ),
    w.listen &&
      text("lib.about.diag.listen", { listen: w.listen }, `listen: ${w.listen}`),
    w.dataDir &&
      text("lib.about.diag.dataDir", { dir: w.dataDir }, `data dir: ${w.dataDir}`),
    w.autostart &&
      text(
        "lib.about.diag.autostart",
        { autostart: w.autostart },
        `autostart: ${w.autostart}`,
      ),
    ...a.agents.flatMap((g) => [
      g.path
        ? text(
            "lib.about.diag.agentPath",
            {
              name: g.name,
              path: g.path,
              version:
                g.version ||
                g.error ||
                text(
                  "lib.about.diag.unknownVersion",
                  {},
                  "unknown version",
                ),
            },
            `${g.name}: ${g.path} (${g.version || g.error || "unknown version"})`,
          ) +
          (g.source === "setting"
            ? text(
                "lib.about.diag.chosenInSettings",
                {},
                " [chosen in Settings]",
              )
            : "") +
          (g.missing?.length
            ? text(
                "lib.about.diag.lacks",
                { missing: g.missing.join(", ") },
                ` — lacks ${g.missing.join(", ")}`,
              )
            : "")
        : text(
            "lib.about.diag.agentError",
            {
              name: g.name,
              error:
                g.error ?? text("lib.about.diag.notFound", {}, "not found"),
            },
            `${g.name}: ${g.error ?? "not found"}`,
          ),
      g.home &&
        text(
          "lib.about.diag.home",
          {
            name: g.name,
            home: g.home,
            source: sourceName(g.homeSource ?? "default"),
          },
          `${g.name} home: ${g.home} (${g.homeSource ?? "default"})`,
        ),
    ]),
    a.data.storageBytes !== undefined &&
      text(
        "lib.about.diag.localData",
        {
          size: bytes(a.data.storageBytes),
          days: a.data.retentionDays ?? 7,
        },
        `local data: ${bytes(a.data.storageBytes)}, events kept ${a.data.retentionDays ?? 7} days`,
      ),
    a.data.sessions &&
      text(
        "lib.about.diag.sessions",
        {
          sessions: Object.entries(a.data.sessions)
            .map(([k, n]) => `${k} ${n}`)
            .join(", "),
        },
        `sessions: ${Object.entries(a.data.sessions)
          .map(([k, n]) => `${k} ${n}`)
          .join(", ")}`,
      ),
  ];
  return lines.filter(Boolean).join("\n");
}
