import { ATTENTION_LABEL } from "../attention";
import { useI18n } from "../i18n";
import { agentLabel, isAgent, type AgentId } from "../lib/agents";
import {
  ALERT,
  DOT,
  PixelBell,
  PixelChase,
  PixelDots,
  PixelIcon,
  PixelMonitor,
  PixelPulse,
  Pixels,
  PixelSvg,
} from "./pixel";

// Agent marks in pixels, to the sidebar icons' spec (pixel.tsx): 16×16,
// ink 14 wide within the middle 14×14, centred. Claude is the figure Claude
// Code draws on its own welcome screen (" ▐▛███▜▌ / ▝▜█████▛▘ /   ▘▘ ▝▝ "),
// its quarter blocks laid out as pixels with each row doubled, as a terminal
// cell is twice as tall as wide: eyes, arms and four legs; the arms are a
// pixel shorter than there, to keep within 14. Codex is a slate prompt
// tile. Drawn at 16 or 48.
export const CLAUDE_ICON = [
  "................",
  "................",
  "................",
  "..CCCCCCCCCCCC..",
  "..CCCCCCCCCCCC..",
  "..CC.CCCCCC.CC..",
  "..CC.CCCCCC.CC..",
  ".CCCCCCCCCCCCCC.",
  ".CCCCCCCCCCCCCC.",
  "..CCCCCCCCCCCC..",
  "..CCCCCCCCCCCC..",
  "...C.C....C.C...",
  "...C.C....C.C...",
  "................",
  "................",
  "................",
];
export const CODEX_ICON = [
  "................",
  "..XXXXXXXXXXXX..",
  ".XXXXXXXXXXXXXX.",
  ".XXXXXXXXXXXXXX.",
  ".XXXXXXXXXXXXXX.",
  ".XXXooXXXXXXXXX.",
  ".XXXXooXXXXXXXX.",
  ".XXXXXooXXXXXXX.",
  ".XXXXooXXXXXXXX.",
  ".XXXooXXooooXXX.",
  ".XXXXXXXXXXXXXX.",
  ".XXXXXXXXXXXXXX.",
  ".XXXXXXXXXXXXXX.",
  ".XXXXXXXXXXXXXX.",
  "..XXXXXXXXXXXX..",
  "................",
];
export const AGY_ICON = [
  "................",
  "......AAAA......",
  ".....AAAAAA.....",
  "....AAA..AAA....",
  "...AAA....AAA...",
  "...AAA.AA.AAA...",
  "..AAA..AA..AAA..",
  "..AAAAAAAAAAAA..",
  "..AAAAAAAAAAAA..",
  ".AAA........AAA.",
  ".AAA........AAA.",
  ".AAA........AAA.",
  "..AA........AA..",
  "................",
  "................",
  "................",
];
export const DSH_ICON = [
  "................",
  "................",
  "..........D...D.",
  "..........DD.DD.",
  "...........DDD..",
  "....DDDDD...DD..",
  "..DDDDDDDDD.DD..",
  ".DDDDDDDDDDDDD..",
  ".DDD.DDDDDDDDD..",
  ".DDDDDDDDDDDDD..",
  ".DDDDDDDDDDDD...",
  "..DDDDDDDDDD....",
  "...DDDDDDDD.....",
  "......DD........",
  "................",
  "................",
];

const GRIDS: Record<AgentId, string[]> = {
  claude: CLAUDE_ICON,
  codex: CODEX_ICON,
  agy: AGY_ICON,
  dsh: DSH_ICON,
};
const AGENT_COLORS = {
  C: "var(--agent-claude)",
  X: "var(--agent-codex)",
  A: "var(--agent-agy)",
  D: "var(--agent-dsh)",
};

// One mark per tool, in the same 16×16 pixel style as Claude, Codex and
// Antigravity: a single ink character on a transparent grid, coloured by the
// tool's own CSS variable (style.css). New tools are one grid + one colour.
const GEMINI_ICON = [
  "................",
  ".......GG.......",
  "......GGGG......",
  ".....GGGGGG.....",
  "....GGGGGGGG....",
  "...GGGGGGGGGG...",
  "..GGGGGGGGGGGG..",
  ".GGGGGGGGGGGGGG.",
  ".GGGGGGGGGGGGGG.",
  "..GGGGGGGGGGGG..",
  "...GGGGGGGGGG...",
  "....GGGGGGGG....",
  ".....GGGGGG.....",
  "......GGGG......",
  ".......GG.......",
  "................",
];
const OPENCODE_ICON = [
  "................",
  "................",
  "...OO......OO...",
  "..OO........OO..",
  ".OO..........OO.",
  "OO............OO",
  "OO............OO",
  "OO............OO",
  "OO............OO",
  "OO............OO",
  "OO............OO",
  ".OO..........OO.",
  "..OO........OO..",
  "...OO......OO...",
  "................",
  "................",
];
const KIMI_ICON = [
  "................",
  "..KK......KK....",
  "..KK.....KK.....",
  "..KK....KK......",
  "..KK...KK.......",
  "..KK..KK........",
  "..KK.KK.........",
  "..KKKK..........",
  "..KKKK..........",
  "..KK.KK.........",
  "..KK..KK........",
  "..KK...KK.......",
  "..KK....KK......",
  "..KK.....KK.....",
  "..KK......KK....",
  "................",
];
const GROK_ICON = [
  "................",
  ".XX..........XX.",
  "..XX........XX..",
  "...XX......XX...",
  "....XX....XX....",
  ".....XX..XX.....",
  "......XXXX......",
  ".......XX.......",
  ".......XX.......",
  "......XXXX......",
  ".....XX..XX.....",
  "....XX....XX....",
  "...XX......XX...",
  "..XX........XX..",
  ".XX..........XX.",
  "................",
];
const CODEBUDDY_ICON = [
  "................",
  "..BBBBBBBBBBBB..",
  ".BBBBBBBBBBBBBB.",
  ".BBBBBBBBBBBBBB.",
  ".BB..BBBB..BBBB.",
  ".BB..BBBB..BBBB.",
  ".BBBBBBBBBBBBBB.",
  ".BBBBBBBBBBBBBB.",
  "..BBBBBBBBBBBB..",
  "...BBBBBBBBBB...",
  "....BBB..BBB....",
  "....BB....BB....",
  "...BB......BB...",
  "..BB........BB..",
  "................",
  "................",
];
const COPILOT_ICON = [
  "................",
  "................",
  "...CCCC..CCCC...",
  "..CCCCCCCCCCCC..",
  ".CCCCCCCCCCCCCC.",
  ".CCCC..CC..CCCC.",
  ".CCC....C...CCC.",
  ".CCC....C...CCC.",
  ".CCCC..CC..CCCC.",
  ".CCCCCCCCCCCCCC.",
  "..CCCCCCCCCCCC..",
  "...CCCC..CCCC...",
  "................",
  "................",
  "................",
  "................",
];
const MCODE_ICON = [
  "................",
  "..MM......MM....",
  "..MMM....MMM....",
  "..MMMM..MMMM....",
  "..MM.MMMM.MM....",
  "..MM..MM..MM....",
  "..MM......MM....",
  "..MM......MM....",
  "..MM......MM....",
  "..MM......MM....",
  "..MM......MM....",
  "..MM......MM....",
  "..MM......MM....",
  "..MM......MM....",
  "................",
  "................",
];
const OMP_ICON = [
  "................",
  "....OOOOOOOO....",
  "...OOOOOOOOOO...",
  "..OOOO....OOOO..",
  "..OOO......OOO..",
  "..OO........OO..",
  "..OO........OO..",
  "..OO........OO..",
  "..OO........OO..",
  "..OO........OO..",
  "..OOO......OOO..",
  "..OOOO....OOOO..",
  "...OOOOOOOOOO...",
  "....OOOOOOOO....",
  "................",
  "................",
];
const PI_ICON = [
  "................",
  "................",
  ".PPPPPPPPPPPPPP.",
  ".PPPPPPPPPPPPPP.",
  "....PP....PP....",
  "....PP....PP....",
  "....PP....PP....",
  "....PP....PP....",
  "....PP....PP....",
  "....PP....PP....",
  "....PP....PP....",
  "....PP....PP....",
  "....PP....PP....",
  "....PP....PP....",
  "................",
  "................",
];
const HERMES_ICON = [
  "................",
  "........HHHH....",
  ".......HHHH.....",
  "......HHHH......",
  ".....HHHH.......",
  "....HHHHHHHH....",
  "...HHHHHHHH.....",
  "......HHHH......",
  ".....HHHH.......",
  "....HHHH........",
  "...HHHH.........",
  "..HHHH..........",
  "..HHH...........",
  "................",
  "................",
  "................",
];
const OPENCLAW_ICON = [
  "................",
  "..CC..CCCC..CC..",
  "..CC..CCCC..CC..",
  "..CC..CCCC..CC..",
  "..CC..CCCC..CC..",
  "..CC..CCCC..CC..",
  "..CCCCCCCCCCCC..",
  "..CCCCCCCCCCCC..",
  "...CCCCCCCCCC...",
  "....CCCCCCCC....",
  ".....CCCCCC.....",
  "......CCCC......",
  ".......CC.......",
  "................",
  "................",
  "................",
];
const QODER_ICON = [
  "................",
  "...QQQQQQQQQQ...",
  "..QQQQQQQQQQQQ..",
  "..QQ........QQ..",
  "..QQ........QQ..",
  "..QQ........QQ..",
  "..QQ........QQ..",
  "..QQ........QQ..",
  "..QQ........QQ..",
  "..QQ........QQ..",
  "..QQ........QQ..",
  "..QQ........QQ..",
  "..QQQQQQQQQQQQ..",
  "...QQQQQQQQQQ...",
  "..........QQ....",
  "...........QQQ..",
];
const ZCODE_ICON = [
  "................",
  "..ZZZZZZZZZZZZ..",
  "..ZZZZZZZZZZZZ..",
  "..........ZZZZ..",
  ".........ZZZZ...",
  "........ZZZZ....",
  ".......ZZZZ.....",
  "......ZZZZ......",
  ".....ZZZZ.......",
  "....ZZZZ........",
  "...ZZZZ.........",
  "..ZZZZ..........",
  "..ZZZZZZZZZZZZ..",
  "..ZZZZZZZZZZZZ..",
  "................",
  "................",
];
const WORKBUDDY_ICON = [
  "................",
  ".WW..........WW.",
  ".WW..........WW.",
  ".WW..........WW.",
  ".WW..........WW.",
  ".WW..........WW.",
  ".WW..........WW.",
  ".WW..........WW.",
  ".WW....WW....WW.",
  ".WW....WW....WW.",
  ".WW....WW....WW.",
  ".WW....WW....WW.",
  "..WW..WWWW..WW..",
  "..WW..WWWW..WW..",
  "...WWWW..WWWW...",
  "................",
];

type IconSpec = { grid: string[]; color: string; name: string };
const ICONS: Record<string, IconSpec> = {
  claude: { grid: CLAUDE_ICON, color: "var(--agent-claude)", name: "Claude" },
  codex: { grid: CODEX_ICON, color: "var(--agent-codex)", name: "Codex" },
  agy: { grid: AGY_ICON, color: "var(--agent-agy)", name: "Antigravity" },
  gemini: { grid: GEMINI_ICON, color: "var(--agent-gemini)", name: "Gemini CLI" },
  opencode: { grid: OPENCODE_ICON, color: "var(--agent-opencode)", name: "OpenCode" },
  kimi: { grid: KIMI_ICON, color: "var(--agent-kimi)", name: "Kimi Code" },
  grok: { grid: GROK_ICON, color: "var(--agent-grok)", name: "Grok Build" },
  codebuddy: { grid: CODEBUDDY_ICON, color: "var(--agent-codebuddy)", name: "CodeBuddy CLI" },
  copilot: { grid: COPILOT_ICON, color: "var(--agent-copilot)", name: "GitHub Copilot CLI" },
  mcode: { grid: MCODE_ICON, color: "var(--agent-mcode)", name: "MiniMax Code" },
  omp: { grid: OMP_ICON, color: "var(--agent-omp)", name: "Oh My Pi" },
  pi: { grid: PI_ICON, color: "var(--agent-pi)", name: "Pi" },
  hermes: { grid: HERMES_ICON, color: "var(--agent-hermes)", name: "Hermes Agent" },
  dsh: { grid: DSH_ICON, color: "var(--agent-dsh)", name: "DeepSeek" },
  openclaw: { grid: OPENCLAW_ICON, color: "var(--agent-openclaw)", name: "OpenClaw" },
  qoder: { grid: QODER_ICON, color: "var(--agent-qoder)", name: "Qoder CLI" },
  zcode: { grid: ZCODE_ICON, color: "var(--agent-zcode)", name: "ZCode" },
  workbuddy: { grid: WORKBUDDY_ICON, color: "var(--agent-workbuddy)", name: "WorkBuddy" },
};

export function AgentIcon({
  agent,
  size = 16,
  title,
  decorative,
}: {
  agent: string;
  // A multiple of 16 keeps the pixels sharp.
  size?: number;
  title?: string;
  // Next to a visible agent name the icon adds nothing for screen readers.
  decorative?: boolean;
}) {
  const kind = isAgent(agent) ? agent : "claude";
  return (
    <PixelSvg
      w={16}
      h={16}
      scale={size / 16}
      label={decorative ? undefined : (title ?? agentLabel(kind))}
      className={"agent-icon " + kind}
    >
      <Pixels grid={GRIDS[kind]} palette={AGENT_COLORS} />
    </PixelSvg>
  );
}

export const statusLabel: Record<string, string> = {
  running: "side.status.running",
  starting: "sidebar.status.starting",
  waiting: "sidebar.status.waiting",
  external: "sidebar.agentStatus.external",
  external_running: "sidebar.agentStatus.external_running",
  error: "sidebar.status.error",
  idle: "sidebar.agentStatus.idle",
};

const ATTENTION_KEYS: Record<string, string> = {
  approval: "sidebar.attention.approval",
  question: "sidebar.attention.question",
  plan: "sidebar.attention.plan",
};

// What a session is doing right now; null when it is asleep or stopped. A
// session that waits for the user (attention) says so instead, loudly. All
// are pixel icons to the sidebar's spec (pixel.tsx); only work in progress
// keeps moving.
export function StatusIcon({
  status,
  attention,
  background,
}: {
  status: string;
  attention?: string;
  // Tasks or processes running outside the turns.
  background?: number;
}) {
  const { t: tr } = useI18n();
  // A pending request always comes with its kind; "waiting" alone is the
  // moment before the kind arrives.
  const wants = attention
    ? ATTENTION_KEYS[attention]
      ? tr(ATTENTION_KEYS[attention])
      : undefined
    : status === "waiting"
      ? tr(statusLabel.waiting)
      : undefined;
  if (wants)
    return (
      // Not the kind as a class: .approval and .question style the cards.
      <span className="status-icon needs-you" title={wants}>
        <PixelBell label={wants} />
      </span>
    );
  // Work in the background: how much, then a pulse. Alone (between turns)
  // it names itself; next to a turn's mark the pair does.
  const bgLabel =
    background === 1
      ? tr("sidebar.bg.one")
      : tr("sidebar.bg.other", { n: background ?? 0 });
  const bgMark = (alone: boolean) => (
    <span
      className="status-icon background"
      title={bgLabel}
      {...(alone ? { role: "img", "aria-label": bgLabel } : {})}
    >
      {background! > 1 && <span className="bg-count">{background}</span>}
      <PixelPulse />
    </span>
  );
  // Between turns it stands alone, at the column's edge like every other
  // icon (it implies a loaded engine).
  if (background && !["running", "starting"].includes(status))
    return bgMark(true);
  const labelKey = statusLabel[status];
  if (!labelKey) return null;
  const label = tr(labelKey);
  const icon =
    status === "running" ? (
      <PixelChase label={label} />
    ) : status === "starting" ? (
      <PixelDots label={label} />
    ) : status === "external" || status === "external_running" ? (
      <PixelMonitor label={label} busy={status === "external_running"} />
    ) : status === "error" ? (
      <PixelIcon grid={ALERT} label={label} />
    ) : (
      <PixelIcon grid={DOT} label={label} />
    );
  const mark = (
    <span className={"status-icon " + status} title={label}>
      {icon}
    </span>
  );
  // Working on a turn while work runs in the background: both, the turn's
  // icon at the column's edge.
  if (background)
    return (
      <span
        className="status-pair"
        role="img"
        aria-label={`${label} · ${bgLabel}`}
        title={`${label} · ${bgLabel}`}
      >
        {bgMark(false)}
        {mark}
      </span>
    );
  return mark;
}
