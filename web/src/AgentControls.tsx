import { useEffect, useRef, useState } from "react";
import { Loader2 } from "lucide-react";
import { AgentUsage } from "./components/settings/UsageTab";
import { useI18n } from "./i18n";
import type { AgentId } from "./lib/agents";
import {
  QUOTA_EVERY,
  quotaDue,
  quotaSummary,
  quotaWindows,
  resetTime,
} from "./lib/quota";
import {
  Brain,
  ChevronDown,
  ListChecks,
  Shield,
  Zap,
  type LucideIcon,
} from "lucide-react";
import { Button } from "./components/ui/button";
import {
  cachedCapabilities,
  cachedQuota,
  capabilitiesPath,
  keepCapabilities,
  keepQuota,
} from "./lib/capabilities";
import {
  findModel,
  modelName,
  optionName,
  resolveOption,
  type OptionItem,
  type Options,
} from "./agentOptions";
export type { Options } from "./agentOptions";

const ICONS: Partial<Record<keyof Options, LucideIcon>> = {
  effort: Brain,
  speed: Zap,
  mode: ListChecks,
  permissions: Shield,
};
type Model = {
  resolvedModel?: string;
  isDefault?: boolean;
  id?: string;
  model?: string;
  value?: string;
  displayName: string;
  supportedReasoningEfforts?: { reasoningEffort: string }[];
  defaultReasoningEffort?: string;
  supportedEffortLevels?: string[];
  serviceTiers?: {
    id?: string;
    serviceTier?: string;
    name?: string;
    displayName?: string;
  }[];
  supportsFastMode?: boolean;
};
type Usage = {
  options: Options;
  effective: Options;
  pending: boolean;
  total?: Record<string, number>;
  last?: Record<string, number>;
  context?: {
    used: number;
    window: number;
    estimated: boolean;
    autoCompactThreshold?: number;
    categories?: { name: string; tokens: number }[];
  };
  speed: number;
  average?: number;
  scope: string;
  updated?: string;
  // Usage is being read from a compressed record; it follows.
  reading?: boolean;
  // What the user would likely type next, after a turn.
  suggestion?: string;
};
type Meta = {
  models?: Model[];
  permissions?: {
    id: string;
    name?: string;
    displayName?: string;
    allowed?: boolean;
    disabledReason?: string;
  }[];
  modes?: { mode: string; name: string }[];
  usage?: Record<string, any>;
  // What the CLI uses for each setting without an override.
  defaults?: Options;
  updated?: string;
  error?: string;
};
async function request<T>(
  path: string,
  method = "GET",
  body?: unknown,
): Promise<T> {
  const r = await fetch("/api/" + path, {
    method,
    headers: body ? { "Content-Type": "application/json" } : {},
    body: body ? JSON.stringify(body) : undefined,
  });
  if (!r.ok) throw new Error(await r.text());
  return r.json();
}
const count = (n: number | undefined, unavailable: string) =>
  n == null
    ? unavailable
    : new Intl.NumberFormat("en", {
        notation: "compact",
        maximumFractionDigits: 1,
      }).format(n);
function tokens(u?: Record<string, number>) {
  if (!u) return undefined;
  if (u.totalTokens != null) return u.totalTokens;
  if (u.total_tokens != null) return u.total_tokens;
  const input = u.inputTokens ?? u.input_tokens ?? 0;
  return (
    input +
    (u.outputTokens ?? u.output_tokens ?? 0) +
    (u.cacheReadInputTokens ?? 0) +
    (u.cacheCreationInputTokens ?? 0) +
    (u.input_tokens != null
      ? (u.cache_read_input_tokens ?? 0) + (u.cache_creation_input_tokens ?? 0)
      : 0)
  );
}
export function useAgentControls({
  session,
}: {
  session: {
    id: string;
    agent: string;
    cwd: string;
    readOnly?: boolean;
    archived?: boolean;
    status: string;
  };
}) {
  const { t: tr } = useI18n();
  const [meta, setMeta] = useState<Meta>({}),
    [usage, setUsage] = useState<Record<string, any>>(),
    [data, setData] = useState<Usage>(),
    [options, setOptions] = useState<Options>({}),
    // Which session the capabilities and settings above were loaded for:
    // until both are this session's, the pills show "Loading…" rather than
    // what the previous session (or agent) had.
    [metaFor, setMetaFor] = useState(""),
    [dataFor, setDataFor] = useState(""),
    [usageFor, setUsageFor] = useState(""),
    [error, setError] = useState(""),
    [saving, setSaving] = useState(false);
  const loading = metaFor !== session.id || dataFor !== session.id;
  // Reads the quotas again; and when that last happened.
  const reload = useRef<(refresh: boolean) => void>(() => {});
  const lastRead = useRef(0);
  useEffect(() => {
    let cancel = false;
    const id = session.id;
    // Capabilities known from another session show at once; the read below
    // (answered from the server's cache) corrects them.
    const known = cachedCapabilities<Meta>(session.agent, session.cwd);
    setMeta(known ?? {});
    setMetaFor(known ? id : "");
    const quota = cachedQuota(session.agent);
    setUsage(quota);
    setUsageFor(quota ? id : "");
    setData(undefined);
    setOptions({});
    setError("");
    const capabilities = () =>
      request<Meta>(capabilitiesPath(session.agent, session.cwd))
        .then((v) => {
          keepCapabilities(session.agent, session.cwd, v);
          if (!cancel) {
            setMeta(v);
            setMetaFor(id);
          }
        })
        .catch((e) => {
          if (!cancel) {
            setError(e.message);
            setMetaFor(id);
          }
        });
    void capabilities();
    const load = (refresh: boolean) => {
      if (refresh && document.visibilityState !== "visible") return;
      lastRead.current = Date.now();
      request<Meta>(`agents/${session.agent}/usage`)
        .then((v) => {
          keepQuota(session.agent, v.usage);
          if (!cancel) {
            setUsage(v.usage);
            setUsageFor(id);
          }
        })
        .catch(() => {});
    };
    reload.current = load;
    load(false);
    // Quotas move slowly: every 5 minutes, sooner after work (below).
    const timer = setInterval(() => load(true), QUOTA_EVERY);
    request<Usage>(`sessions/${session.id}/telemetry`)
      .then((v) => {
        if (!cancel) {
          setData(v);
          setOptions(v.options);
          setDataFor(id);
        }
      })
      .catch((e) => {
        if (!cancel) {
          setError(e.message);
          setDataFor(id);
        }
      });
    const update = (e: Event) => {
      const v = (e as CustomEvent).detail;
      if (v.session !== session.id || !v.data) return;
      setData(v.data);
      // Settings changed elsewhere (a /plan command, another page).
      if (v.data.options) setOptions(v.data.options);
      setDataFor(id);
    };
    window.addEventListener("workbench:telemetry", update);
    const changed = (e: Event) => {
      const v = (e as CustomEvent).detail;
      if (v.session === session.id) setOptions(v.options);
    };
    window.addEventListener("workbench:options", changed);
    const usageChanged = (e: Event) => {
      if ((e as CustomEvent).detail?.agent === session.agent) load(false);
    };
    window.addEventListener("workbench:usage", usageChanged);
    // A scheduled or manual refresh changed this agent's capabilities.
    const refreshed = (e: Event) => {
      if ((e as CustomEvent).detail?.agent === session.agent)
        void capabilities();
    };
    window.addEventListener("workbench:capabilities", refreshed);
    return () => {
      cancel = true;
      clearInterval(timer);
      window.removeEventListener("workbench:telemetry", update);
      window.removeEventListener("workbench:options", changed);
      window.removeEventListener("workbench:usage", usageChanged);
      window.removeEventListener("workbench:capabilities", refreshed);
    };
  }, [session.id, session.agent, session.cwd]);
  // The context changed on its own: the agent worked and spent quota, so
  // the 5h and weekly figures are read again (at most once a minute).
  const used = data?.context?.used;
  const seen = useRef<{ session: string; used?: number }>({ session: "" });
  useEffect(() => {
    const before =
      seen.current.session === session.id ? seen.current.used : undefined;
    // An update without the figure keeps the last one known.
    if (used === undefined && seen.current.session === session.id) return;
    seen.current = { session: session.id, used };
    if (quotaDue(before, used, lastRead.current, Date.now()))
      reload.current(true);
  }, [session.id, used]);
  useEffect(() => {
    if (session.status === "idle")
      void request<Usage>(`sessions/${session.id}/telemetry`)
        .then(setData)
        .catch(() => {});
  }, [session.id, session.status]);
  const save = async (change: Options) => {
    setSaving(true);
    setError("");
    try {
      const v = await request<Usage>(
        `sessions/${session.id}/options`,
        "PATCH",
        change,
      );
      setData(v);
      setOptions(v.options);
      // A changed model is also written into the CLI's own config, so the
      // tool keeps it as its default (multi-tool plan §5.2).
      if (change.model && change.model !== options.model) {
        void request(`agents/${session.agent}/model`, "POST", {
          model: change.model,
        }).catch(() => {});
      }
    } catch (e) {
      setError(String(e));
    } finally {
      setSaving(false);
    }
  };
  const live = data?.effective;
  const modelId = resolveOption("model", options, live, meta.defaults);
  // An unlisted model still gets the default model's effort and speed lists.
  const chosenModel =
    findModel(meta.models, modelId) ?? findModel(meta.models, "");
  const effort =
    chosenModel?.supportedEffortLevels ??
    chosenModel?.supportedReasoningEfforts?.map((e) => e.reasoningEffort) ??
    [];
  const quota = quotaWindows(session.agent, usage, tr);
  const summaries = quotaSummary(
    session.agent,
    usageFor === session.id ? usage : undefined,
    undefined,
    tr,
  );
  const select = (label: string, key: keyof Options, items: OptionItem[]) => {
    const override = options[key] ?? "";
    // Choosing Default hands the setting back to the CLI. Live values already
    // include applied overrides, so an overridden setting falls back to the
    // configured default instead.
    const fallback =
      (override
        ? resolveOption(key, meta.defaults)
        : resolveOption(key, live, meta.defaults)) ||
      (key === "effort" && chosenModel?.defaultReasoningEffort) ||
      "";
    const name = (v: string) =>
      key === "model"
        ? modelName(meta.models, v, tr)
        : optionName(key, v, items, tr);
    return (
      <OptionPill
        label={label}
        icon={ICONS[key]}
        override={override}
        shown={name(override || fallback)}
        fallback={name(fallback)}
        items={items}
        loading={loading}
        disabled={saving || session.readOnly || session.archived}
        onChange={(value) =>
          void save({
            ...(key === "model" ? { effort: "", speed: "" } : {}),
            [key]: value,
          })
        }
      />
    );
  };
  return {
    meta,
    data,
    // This session's, not the previous one's while it loads.
    suggestion: dataFor === session.id ? data?.suggestion : undefined,
    options,
    loading,
    error,
    setError,
    saving,
    save,
    chosenModel,
    effort,
    quota,
    summaries,
    select,
    resetTime: (value: unknown, now?: number) =>
      resetTime(value, now, tr),
  };
}

// One setting as a compact pill: an icon names the setting and the text shows
// the value in effect. CLI defaults are muted; the user's overrides are not.
// The native select covers the pill, so its first entry can read
// "Default (low)" while the pill itself shows just "low".
function OptionPill({
  label,
  ariaLabel,
  icon: Icon,
  override,
  shown,
  fallback,
  items,
  loading,
  disabled,
  onChange,
}: {
  label: string;
  ariaLabel?: string;
  icon?: LucideIcon;
  override: string;
  shown: string;
  fallback: string;
  items: OptionItem[];
  // The agent's choices are not known yet: nothing to show or pick.
  loading?: boolean;
  disabled?: boolean;
  onChange: (value: string) => void;
}) {
  const { t: tr } = useI18n();
  if (loading)
    return (
      <label
        className="agent-option is-loading"
        title={tr("app.option.loadingTitle", { label })}
      >
        {Icon && <Icon size={13} className="agent-option-icon" aria-hidden />}
        <Loader2 size={11} className="agent-option-spin" aria-hidden />
        <span className="agent-value">{tr("app.option.loading")}</span>
        <select aria-label={ariaLabel ?? label} value="" disabled>
          <option value="">{tr("app.option.loading")}</option>
        </select>
      </label>
    );
  // A saved value can be absent from a temporarily partial catalog (DSH
  // session/new sometimes omits a busy provider). Keep the selected value in
  // its own dropdown rather than rendering a blank/native mismatch.
  const choices =
    override && !items.some((i) => i.value === override)
      ? [...items, { value: override, label: shown }]
      : items;
  return (
    <label
      className={"agent-option " + (override ? "is-set" : "is-default")}
      title={
        override
          ? tr("app.option.title", {
              label,
              value: shown || tr("app.option.unknown"),
            })
          : tr("app.option.titleDefault", {
              label,
              value: shown || tr("app.option.unknown"),
            })
      }
    >
      {Icon && <Icon size={13} className="agent-option-icon" aria-hidden />}
      <span className="agent-value" aria-hidden>
        {shown || "—"}
      </span>
      <ChevronDown size={10} className="agent-option-caret" aria-hidden />
      <select
        aria-label={ariaLabel ?? label}
        value={override}
        disabled={disabled}
        onChange={(e) => onChange(e.target.value)}
      >
        <option value="">
          {fallback && !/^default$/i.test(fallback)
            ? tr("app.option.defaultValue", { value: fallback })
            : tr("app.option.default")}
        </option>
        {choices.map((i) => (
          <option key={i.value} value={i.value} disabled={i.disabled}>
            {i.label}
          </option>
        ))}
      </select>
    </label>
  );
}

export type AgentControlsState = ReturnType<typeof useAgentControls>;
type Part = {
  ctl: AgentControlsState;
  session: {
    id: string;
    agent: string;
    cwd: string;
    readOnly?: boolean;
    status: string;
  };
};

// Model / effort / speed / mode / permission pills for the composer footer.
export function AgentSelectors({ ctl, session }: Part) {
  const { t: tr } = useI18n();
  const { meta, data, chosenModel, effort, select, loading } = ctl;
  return (
    <div className="agent-selectors">
      {select(
        tr("app.agent.model"),
        "model",
        (meta.models ?? []).map((m) => ({
          value: m.value ?? m.model ?? m.id ?? "",
          label: m.displayName,
        })),
      )}
      {(loading || effort.length > 0) &&
        select(
          tr("app.agent.effort"),
          "effort",
          effort.map((v) => ({ value: v, label: v })),
        )}
      {(chosenModel?.supportsFastMode || chosenModel?.serviceTiers?.length) &&
        select(
          tr("app.agent.speed"),
          "speed",
          session.agent === "claude"
            ? [
                { value: "standard", label: tr("app.agent.standard") },
                { value: "fast", label: tr("app.agent.fast") },
              ]
            : (
                [
                  { id: "default", name: tr("app.agent.standard") },
                  ...(chosenModel?.serviceTiers ?? []),
                ] as NonNullable<Model["serviceTiers"]>
              ).map((t) => ({
                value: t.id ?? t.serviceTier ?? "default",
                label:
                  t.displayName ??
                  t.name ??
                  t.id ??
                  t.serviceTier ??
                  tr("app.agent.standard"),
              })),
        )}
      {select(
        tr("app.agent.mode"),
        "mode",
        (meta.modes ?? []).map((v) => ({
          value: v.mode,
          label: optionName("mode", v.mode, [{ value: v.mode, label: v.name }], tr),
        })),
      )}
      {select(
        tr("app.agent.permissions"),
        "permissions",
        (meta.permissions ?? []).map((v) => ({
          value: v.id,
          label: optionName("permissions", v.id, [
            { value: v.id, label: v.displayName ?? v.name ?? v.id },
          ], tr),
          disabled: v.allowed === false,
        })),
      )}
      {data?.pending && (
        <span className="subtle">{tr("app.agent.pending")}</span>
      )}
    </div>
  );
}

// One-line usage summary under the composer; opens the full usage panel.
export function UsageDetails({ ctl, session, hint }: Part & { hint?: string }) {
  const { t: tr } = useI18n();
  const [open, setOpen] = useState(false);
  const { meta, data, options, summaries, setError, error } = ctl;
  const unavailable = tr("app.usage.countUnavailable");
  return (
    <>
      <details
        className="usage-details"
        onToggle={(e) => setOpen(e.currentTarget.open)}
      >
        <summary>
          {hint && <span className="usage-hint">{hint}</span>}
          {session.status === "running" && data?.speed
            ? tr("app.usage.liveSpeed", { speed: data.speed.toFixed(1) })
            : !["running", "waiting"].includes(session.status) && data?.average
              ? tr("app.usage.avgSpeed", {
                  speed: data.average.toFixed(1),
                })
              : ""}
          {data?.reading ? (
            tr("app.usage.reading")
          ) : (
            <>
              {tr("app.usage.tokensContext", {
                tokens: count(tokens(data?.total), unavailable),
                context: data?.context?.window
                  ? `${Math.round(((data.context.used ?? 0) / data.context.window) * 100)}%`
                  : tr("app.usage.unavailable"),
              })}
            </>
          )}
          {summaries.map((q) => (
            <span key={q.label} title={q.reset}>
              {tr("app.usage.quotaLeft", {
                label: q.label,
                left: q.left.toFixed(0),
              })}
            </span>
          ))}
        </summary>
        <div className="usage-body">
          <p>
            {tr("app.usage.currentModel", {
              model: data?.effective.model || tr("app.usage.cliDefault"),
            })}
          </p>
          <p title={data?.scope}>
            {tr("app.usage.sessionTokens", {
              total: count(tokens(data?.total), unavailable),
              turn: count(tokens(data?.last), unavailable),
            })}
          </p>
          {data?.total && (
            <dl>
              {Object.entries(data.total)
                .filter(([k]) => /token/i.test(k))
                .map(([k, v]) => (
                  <div key={k}>
                    <dt>{k.replace(/_/g, " ").replace(/([A-Z])/g, " $1")}</dt>
                    <dd>{count(v, unavailable)}</dd>
                  </div>
                ))}
            </dl>
          )}
          <p>
            {tr("app.usage.context", {
              estimated: data?.context?.estimated ? "~" : "",
              used: count(data?.context?.used, unavailable),
              window: count(data?.context?.window, unavailable),
            })}
          </p>
          {data?.context?.autoCompactThreshold != null && (
            <p>
              {tr("app.usage.autoCompact", {
                value: count(data.context.autoCompactThreshold, unavailable),
              })}
            </p>
          )}
          {data?.context?.categories && (
            <dl>
              {data.context.categories.map((c, i) => (
                <div key={i}>
                  <dt>{c.name}</dt>
                  <dd>{count(c.tokens, unavailable)}</dd>
                </div>
              ))}
            </dl>
          )}
          <p className="subtle">
            {tr("app.usage.speedNote")} {data?.scope}
          </p>
          <AgentUsage
            key={session.agent}
            agent={session.agent as AgentId}
            active={open}
          />
          <Button
            type="button"
            variant="outline"
            size="sm"
            onClick={() =>
              void request(`agents/${session.agent}/defaults`, "PUT", options)
                .then(() =>
                  setError(tr("app.usage.savedDefault")),
                )
                .catch((e) => setError(String(e)))
            }
          >
            {tr("app.usage.useAsDefault")}
          </Button>
        </div>
      </details>
      {(error || meta.error) && (
        <span role="status" className="usage-error">
          {error || meta.error}
        </span>
      )}
    </>
  );
}

// Context window occupancy as a small ring.
export function ContextRing({ ctl }: { ctl: AgentControlsState }) {
  const { t: tr } = useI18n();
  const c = ctl.data?.context;
  if (!c?.window) return null;
  const used = Math.min(1, (c.used ?? 0) / c.window);
  const r = 7;
  const len = 2 * Math.PI * r;
  const unavailable = tr("app.usage.countUnavailable");
  return (
    <span
      className={"context-ring" + (used > 0.8 ? " high" : "")}
      title={tr("app.context.title", {
        percent: Math.round(used * 100),
        used: count(c.used, unavailable),
        window: count(c.window, unavailable),
      })}
      aria-label={tr("app.context.aria", {
        percent: Math.round(used * 100),
      })}
      role="img"
    >
      <svg width="18" height="18" viewBox="0 0 18 18">
        <circle cx="9" cy="9" r={r} className="ring-track" />
        <circle
          cx="9"
          cy="9"
          r={r}
          className="ring-value"
          strokeDasharray={`${used * len} ${len}`}
          transform="rotate(-90 9 9)"
        />
      </svg>
      <span className="ring-label">{Math.round(used * 100)}%</span>
    </span>
  );
}
export function NewSessionOptions({
  agent,
  cwd,
  value,
  onChange,
  defaultsFrom = `agents/${agent}/defaults`,
  onDefaults,
  labelPrefix,
  fallbacks,
}: {
  agent: string;
  cwd: string;
  value: Options;
  onChange: (o: Options) => void;
  // Where the choices start (an assistant's own: assistants/<dir>/options);
  // null keeps value as it is, as in an assistant's settings.
  defaultsFrom?: string | null;
  // The settings value started from, once loaded.
  onDefaults?: (o: Options) => void;
  labelPrefix?: string;
  // What an unset choice falls back to before the CLI's own default (an
  // assistant's settings: Settings → Agents).
  fallbacks?: Options;
}) {
  const { t: tr } = useI18n();
  const prefix = labelPrefix ?? tr("app.newSession");
  // Capabilities and saved defaults count only for the agent and directory
  // they were loaded for; until then the pills show "Loading…", not the
  // previous agent's models. Ones known from elsewhere on the page count at
  // once (the agent's models are the same in another directory).
  const place = cwd || "/tmp";
  const key = agent + "\n" + place;
  const [loaded, setLoaded] = useState<{ key: string; meta: Meta }>({
    key: "",
    meta: {},
  });
  const [defaultsFor, setDefaultsFor] = useState("");
  const known = cachedCapabilities<Meta>(agent, place);
  const meta: Meta = loaded.key === key ? loaded.meta : (known ?? {});
  const loading = (loaded.key !== key && !known) || defaultsFor !== agent;
  // The directory is typed: wait for a pause before reading for it; a new
  // agent or the first read goes at once.
  const typed = useRef("");
  const [refreshed, setRefreshed] = useState(0);
  useEffect(() => {
    const onChange = (e: Event) => {
      if ((e as CustomEvent).detail?.agent === agent)
        setRefreshed((n) => n + 1);
    };
    window.addEventListener("workbench:capabilities", onChange);
    return () => window.removeEventListener("workbench:capabilities", onChange);
  }, [agent]);
  useEffect(() => {
    let cancelled = false;
    const wait =
      typed.current.startsWith(agent + "\n") && typed.current !== key ? 600 : 0;
    typed.current = key;
    const timer = setTimeout(() => {
      void request<Meta>(capabilitiesPath(agent, place))
        .then((v) => {
          keepCapabilities(agent, place, v);
          if (!cancelled) setLoaded({ key, meta: v });
        })
        .catch(() => {
          if (!cancelled) setLoaded({ key, meta: known ?? {} });
        });
    }, wait);
    return () => {
      cancelled = true;
      clearTimeout(timer);
    };
    // known follows key; reading again for it would loop.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [agent, place, key, refreshed]);
  useEffect(() => {
    let cancelled = false;
    if (defaultsFrom === null) {
      setDefaultsFor(agent);
      return;
    }
    void request<Options>(defaultsFrom)
      .then((v) => {
        if (!cancelled) {
          onChange(v);
          onDefaults?.(v);
          setDefaultsFor(agent);
        }
      })
      .catch(() => {
        if (!cancelled) setDefaultsFor(agent);
      });
    return () => {
      cancelled = true;
    };
  }, [agent, defaultsFrom]);
  const model =
    findModel(
      meta.models,
      resolveOption("model", value, fallbacks, meta.defaults),
    ) ?? findModel(meta.models, "");
  const efforts =
    model?.supportedEffortLevels ??
    model?.supportedReasoningEfforts?.map((e) => e.reasoningEffort) ??
    [];
  return (
    <div className="agent-selectors">
      {(
        [
          [
            "app.agent.model",
            "model",
            meta.models?.map((m) => ({
              value: m.value ?? m.model ?? m.id ?? "",
              label: m.displayName,
            })) ?? [],
          ],
          [
            "app.agent.effort",
            "effort",
            efforts.map((v) => ({ value: v, label: v })),
          ],
          [
            "app.agent.mode",
            "mode",
            meta.modes?.map((m) => ({
              value: m.mode,
              label: optionName("mode", m.mode, [{ value: m.mode, label: m.name }], tr),
            })) ?? [],
          ],
          [
            "app.agent.permissions",
            "permissions",
            meta.permissions
              ?.filter((p) => p.allowed !== false)
              .map((p) => ({
                value: p.id,
                label: optionName("permissions", p.id, [
                  { value: p.id, label: p.displayName ?? p.name ?? p.id },
                ], tr),
              })) ?? [],
          ],
        ] as [string, keyof Options, OptionItem[]][]
      )
        .filter(
          ([, key, items]) => key !== "effort" || loading || items.length > 0,
        )
        .map(([labelKey, key, items]) => {
          const label = tr(labelKey);
          const override = value[key] ?? "";
          const fallback =
            resolveOption(key, fallbacks, meta.defaults) ||
            (key === "effort" && model?.defaultReasoningEffort) ||
            "";
          const name = (v: string) =>
            key === "model"
              ? modelName(meta.models, v, tr)
              : optionName(key, v, items, tr);
          return (
            <OptionPill
              key={key}
              label={label}
              ariaLabel={tr("app.option.aria", { prefix, label })}
              icon={ICONS[key]}
              override={override}
              shown={name(override || fallback)}
              fallback={name(fallback)}
              items={items}
              loading={loading}
              onChange={(v) => {
                onChange({
                  ...value,
                  ...(key === "model" ? { effort: "", speed: "" } : {}),
                  [key]: v,
                });
                // Picking a model also writes it into the CLI's own config
                // (multi-tool plan §5.2), so the tool keeps it as its default.
                if (key === "model" && v) {
                  void request(`agents/${agent}/model`, "POST", {
                    model: v,
                  }).catch(() => {});
                }
              }}
            />
          );
        })}
    </div>
  );
}
