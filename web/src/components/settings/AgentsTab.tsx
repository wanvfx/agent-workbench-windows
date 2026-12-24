import { useEffect, useRef, useState } from "react";
import { ArrowUpRight, Check, Copy, FolderOpen } from "lucide-react";
import { api } from "../../lib/api";
import {
  LOGIN_METHODS,
  automaticHome,
  AGENT_IDS,
  agentIds,
  agentsChanged,
  keepAgentsView,
  agentName,
  loginActive,
  loginText,
  sameSetup,
  setupOf,
  signInText,
  type AgentId,
  type AgentSetup,
  type AgentView,
  type AgentsSetup,
  type AgentsView,
  type LoginState,
} from "../../lib/agents";
import { copyField } from "../../lib/copy";
import { DirBrowser } from "../../newsession/DirBrowser";
import { Button } from "../ui/button";
import { Input } from "../ui/input";
import { CopyValue } from "./AboutTab";
import { OptionsRefresh } from "./OptionsRefresh";
import { useI18n } from "../../i18n";

type Custom = Record<AgentId, { path: boolean; home: boolean }>;

const customOf = (s: AgentsSetup): Custom =>
  Object.fromEntries(
    (Object.keys(s) as AgentId[]).map((id) => [id, { path: !!s[id]?.path, home: !!s[id]?.home }]),
  ) as Custom;

// What a draft saves: a field left on Automatic saves nothing.
function effective(draft: AgentsSetup, custom: Custom): AgentsSetup {
  return Object.fromEntries(
    (Object.keys(draft) as AgentId[]).map((id) => [
      id,
      {
        path: custom[id].path ? (draft[id]?.path ?? "").trim() : "",
        home: custom[id].home ? (draft[id]?.home ?? "").trim() : "",
      },
    ]),
  ) as AgentsSetup;
}

// Agents: which program runs each agent and where it keeps its data, and
// signing it in from here (useful away from this computer's terminal).
export function AgentsTab({
  open,
  onDirty,
  onBusy,
}: {
  open: boolean;
  onDirty: (dirty: boolean) => void;
  onBusy: (busy: boolean) => void;
}) {
  const { t: tr } = useI18n();
  const [view, setView] = useState<AgentsView | null>(null);
  const [draft, setDraft] = useState<AgentsSetup | null>(null);
  const [custom, setCustom] = useState<Custom | null>(null);
  const [checks, setChecks] = useState<Partial<Record<AgentId, AgentView>>>({});
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [status, setStatus] = useState("");

  const load = async () => {
    const v = await api<AgentsView>("agents/setup");
    keepAgentsView(v);
    setView(v);
    const s = setupOf(v);
    setDraft(s);
    setCustom(customOf(s));
    setChecks({});
    return v;
  };
  useEffect(() => {
    if (!open) return;
    setError("");
    setStatus("");
    load().catch((e) => setError(e instanceof Error ? e.message : String(e)));
  }, [open]);

  const next = draft && custom ? effective(draft, custom) : null;
  const dirty = !!(view && next && !sameSetup(next, setupOf(view)));
  useEffect(() => onDirty(dirty), [dirty]);
  useEffect(() => () => onDirty(false), []);
  useEffect(() => onBusy(busy), [busy]);

  // Check what is typed, without saving, once typing pauses.
  const nextKey = next ? JSON.stringify(next) : "";
  useEffect(() => {
    if (!next || !view) return;
    const timers = agentIds(view).map((id) => {
      const saved = setupOf(view)[id];
      if (
        (next[id].path ?? "") === (saved.path ?? "") &&
        (next[id].home ?? "") === (saved.home ?? "")
      ) {
        setChecks((c) => ({ ...c, [id]: undefined }));
        return 0;
      }
      return window.setTimeout(() => {
        api<AgentView>(`agents/${id}/check`, "POST", next[id])
          .then((v) => setChecks((c) => ({ ...c, [id]: v })))
          .catch(() => {});
      }, 500);
    });
    return () => timers.forEach((t) => t && clearTimeout(t));
  }, [nextKey]);

  const save = async () => {
    if (!next) return;
    setBusy(true);
    setError("");
    setStatus("");
    try {
      const v = await api<AgentsView>("agents/setup", "PUT", next);
      keepAgentsView(v);
      agentsChanged();
      setView(v);
      const s = setupOf(v);
      setDraft(s);
      setCustom(customOf(s));
      setChecks({});
      setStatus(tr("agentsTab.saved"));
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };

  // Show or hide a tool in the picker: saved at once, independent of the
  // path/home form (which keeps its own Save button).
  const setVisible = async (id: AgentId, visible: boolean) => {
    setError("");
    try {
      const v = await api<AgentsView>(`agents/${id}/visible`, "POST", {
        visible,
      });
      keepAgentsView(v);
      agentsChanged();
      setView(v);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  };

  if (!view || !draft || !custom)
    return error ? (
      <p role="alert" className="error-text">
        {error}
      </p>
    ) : (
      <p className="subtle">{tr("agentsTab.loading")}</p>
    );

  return (
    <>
      <OptionsRefresh open={open} />
      <form
        onSubmit={(e) => {
          e.preventDefault();
          void save();
        }}
      >
        <p className="subtle agents-intro">{tr("agentsTab.intro")}</p>
        {agentIds(view).map((id) => (
          <AgentBlock
            key={id}
            id={id}
            view={view[id]}
            check={checks[id]}
            draft={draft[id]}
            custom={custom[id]}
            dirty={
              !sameSetup({ ...setupOf(view), [id]: next![id] }, setupOf(view))
            }
            disabled={busy}
            onDraft={(d) =>
              setDraft({ ...draft, [id]: { ...draft[id], ...d } })
            }
            onCustom={(c) =>
              setCustom({ ...custom, [id]: { ...custom[id], ...c } })
            }
            onSignedIn={() => void load()}
            onVisible={(visible) => void setVisible(id, visible)}
          />
        ))}
        {error && (
          <p role="alert" className="error-text">
            {error}
          </p>
        )}
        {status && (
          <p role="status" className="subtle">
            {status}
          </p>
        )}
        <Button type="submit" className="agents-save" disabled={busy || !dirty}>
          {busy ? tr("agentsTab.saving") : tr("agentsTab.save")}
        </Button>
      </form>
    </>
  );
}

function AgentBlock({
  id,
  view,
  check,
  draft,
  custom,
  dirty,
  disabled,
  onDraft,
  onCustom,
  onSignedIn,
  onVisible,
}: {
  id: AgentId;
  view: AgentView;
  check?: AgentView;
  draft: AgentSetup;
  custom: { path: boolean; home: boolean };
  dirty: boolean;
  disabled: boolean;
  onDraft: (d: AgentSetup) => void;
  onCustom: (c: Partial<{ path: boolean; home: boolean }>) => void;
  onSignedIn: () => void;
  onVisible: (visible: boolean) => void;
}) {
  const { t: tr } = useI18n();
  const name = agentName(id);
  const [browsing, setBrowsing] = useState(false);
  // What is shown is the draft's check while editing, else the saved view.
  const shown = check ?? view;
  const auto = view.program.source === "path" ? view : undefined;
  // Not found on this computer and nothing chosen in Settings: the tool
  // cannot be shown in the picker, and its switch stays off. A tool that is
  // installed but unconfigured (no key, no sign-in) cannot chat yet either.
  const installed = view.installed !== false;
  const ready = view.ready !== false;
  const canShow = installed && ready;
  const visible = canShow && view.enabled !== false;
  const stateLabel = !installed
    ? tr("agentsTab.notInstalled")
    : !ready
      ? tr("agentsTab.notReady")
      : "";
  return (
    <section className="settings-section agent-setup" aria-label={name}>
      <div className="agent-setup-head">
        <h3>
          {name}
          {stateLabel && <span className="agent-missing">{stateLabel}</span>}
        </h3>
        <button
          type="button"
          role="switch"
          aria-checked={visible}
          aria-label={
            canShow
              ? tr("agentsTab.showInPicker", { name })
              : installed
                ? tr("agentsTab.switchNeedsReady", { name })
                : tr("agentsTab.switchNeedsInstall", { name })
          }
          title={
            canShow
              ? tr("agentsTab.showInPicker", { name })
              : installed
                ? tr("agentsTab.switchNeedsReady", { name })
                : tr("agentsTab.switchNeedsInstall", { name })
          }
          className={"agent-visible-toggle" + (visible ? " on" : "")}
          disabled={!canShow}
          onClick={() => {
            if (!canShow) return;
            onVisible(!visible);
          }}
        >
          <span className="agent-visible-label">
            {tr("agentsTab.showInPickerShort")}
          </span>
          <span className="agent-visible-track">
            <span className="agent-visible-thumb" />
          </span>
        </button>
      </div>
      <fieldset className="access-setting" disabled={disabled}>
        <legend>{tr("agentsTab.program")}</legend>
        <label className="access-option">
          <input
            type="radio"
            name={`${id}-program`}
            checked={!custom.path}
            onChange={() => onCustom({ path: false })}
          />
          <span>
            <strong>{tr("agentsTab.automatic")}</strong>
            <small>
              {auto?.program.path
                ? `${auto.program.path} · ${auto.program.version || tr("agentsTab.versionUnknown")}`
                : view.program.source === "path"
                  ? view.program.error || tr("agentsTab.notFoundOnPath")
                  : tr("agentsTab.onPath", { id })}
            </small>
          </span>
        </label>
        <label className="access-option">
          <input
            type="radio"
            name={`${id}-program`}
            checked={custom.path}
            onChange={() => onCustom({ path: true })}
          />
          <span>
            <strong>{tr("agentsTab.chooseProgram")}</strong>
            <small>{tr("agentsTab.chooseProgramHint")}</small>
          </span>
        </label>
        {custom.path && (
          <div className="access-secret">
            <Input
              aria-label={tr("agentsTab.programAria", { name })}
              list={`${id}-candidates`}
              spellCheck={false}
              autoCapitalize="off"
              placeholder={view.program.candidates[0] ?? `/usr/local/bin/${id}`}
              value={draft.path ?? ""}
              onChange={(e) => onDraft({ path: e.target.value })}
            />
            <datalist id={`${id}-candidates`}>
              {view.program.candidates.map((c) => (
                <option key={c} value={c} />
              ))}
            </datalist>
            {draft.path && (
              <p
                className={shown.program.error ? "warn" : "subtle"}
                role="status"
              >
                {shown.program.error ||
                  (shown.program.version ? `✓ ${shown.program.version}` : "")}
              </p>
            )}
          </div>
        )}
      </fieldset>
      <fieldset className="access-setting" disabled={disabled}>
        <legend>{tr("agentsTab.homeFolder")}</legend>
        {view.home.readOnly ? (
          <p className="subtle">
            {tr("agentsTab.homeReadOnly", {
              path: view.home.default,
              name,
            })}
          </p>
        ) : (
          <>
            <label className="access-option">
              <input
                type="radio"
                name={`${id}-home`}
                checked={!custom.home}
                onChange={() => onCustom({ home: false })}
              />
              <span>
                <strong>{tr("agentsTab.automatic")}</strong>
                <small>{automaticHome(view.home, tr)}</small>
              </span>
            </label>
            <label className="access-option">
              <input
                type="radio"
                name={`${id}-home`}
                checked={custom.home}
                onChange={() => onCustom({ home: true })}
              />
              <span>
                <strong>{tr("agentsTab.chooseFolder")}</strong>
                <small>{tr("agentsTab.chooseFolderHint")}</small>
              </span>
            </label>
            {custom.home && (
              <div className="access-secret">
                <div className="secret-row">
                  <Input
                    aria-label={tr("agentsTab.homeAria", { name })}
                    spellCheck={false}
                    autoCapitalize="off"
                    placeholder={`~/.${id}-work`}
                    value={draft.home ?? ""}
                    onChange={(e) => onDraft({ home: e.target.value })}
                  />
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    onClick={() => setBrowsing(!browsing)}
                  >
                    <FolderOpen size={14} /> {tr("agentsTab.browse")}
                  </Button>
                </div>
                {browsing && (
                  <div className="agent-browser">
                    <DirBrowser
                      start={draft.home || "~"}
                      hidden
                      onPick={(p) => {
                        onDraft({ home: p });
                        setBrowsing(false);
                      }}
                      onCancel={() => setBrowsing(false)}
                    />
                  </div>
                )}
                {draft.home && shown.home.error && (
                  <p className="warn" role="status">
                    {shown.home.error}
                    {shown.home.error.includes("create it") &&
                      ` (mkdir -p ${draft.home.trim()})`}
                  </p>
                )}
              </div>
            )}
            {view.busy > 0 && (
              <p className="subtle">
                {view.busy === 1
                  ? tr("agentsTab.busyOne")
                  : tr("agentsTab.busyMany", { count: view.busy })}
              </p>
            )}
          </>
        )}
      </fieldset>
      {id === "dsh" ? (
        <p className="subtle">
          Sign in to DeepSeek, or add an API key, in dsh itself: run{" "}
          <code>dsh</code> in a terminal.
        </p>
      ) : (
        <SignInRow
          id={id}
          view={view}
          shown={shown}
          dirty={dirty}
          onSignedIn={onSignedIn}
        />
      )}
    </section>
  );
}

function SignInRow({
  id,
  view,
  shown,
  dirty,
  onSignedIn,
}: {
  id: AgentId;
  view: AgentView;
  shown: AgentView;
  dirty: boolean;
  onSignedIn: () => void;
}) {
  const { t: tr } = useI18n();
  const [login, setLogin] = useState<LoginState | undefined>(view.login);
  const [method, setMethod] = useState("claudeai");
  const [code, setCode] = useState("");
  const [error, setError] = useState("");
  const [copied, setCopied] = useState(false);
  const signedInAt = useRef("");
  useEffect(() => setLogin(view.login), [view.login]);
  // While a sign-in waits for the user, follow it.
  useEffect(() => {
    if (!loginActive(login)) return;
    const t = window.setInterval(() => {
      api<LoginState>(`agents/${id}/login`)
        .then((l) => {
          setLogin(l.state === "none" ? undefined : l);
          if (l.state === "done" && signedInAt.current !== l.started) {
            signedInAt.current = l.started ?? "";
            onSignedIn();
          }
        })
        .catch(() => {});
    }, 1500);
    return () => clearInterval(t);
  }, [login?.state, id]);
  const run = async (fn: () => Promise<LoginState | void>) => {
    setError("");
    try {
      const l = await fn();
      if (l) setLogin(l);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  };
  const start = () =>
    run(() =>
      api<LoginState>(`agents/${id}/login`, "POST", {
        method: id === "claude" ? method : "",
      }),
    );
  const cancel = () =>
    run(async () => {
      await api(`agents/${id}/login`, "DELETE");
      setLogin(undefined);
    });
  const status = signInText(shown.home.signIn, tr);
  const active = loginActive(login);
  return (
    <div className="agent-signin">
      <div className="agent-signin-head">
        <span className={shown.home.signIn?.signedIn ? "ok" : "subtle"}>
          {status ||
            (shown.home.exists
              ? ""
              : shown.home.source === "setting"
                ? tr("agentsTab.folderMissing")
                : tr("agentsTab.notSignedIn"))}
        </span>
        {!active && (
          <span className="agent-signin-start">
            {id === "claude" && (
              <select
                aria-label={tr("agentsTab.signInWith")}
                value={method}
                disabled={dirty}
                onChange={(e) => setMethod(e.target.value)}
              >
                {LOGIN_METHODS.map((m) => (
                  <option key={m.id} value={m.id}>
                    {tr(m.labelKey)}
                  </option>
                ))}
              </select>
            )}
            <Button
              type="button"
              variant="outline"
              size="sm"
              disabled={
                dirty || (view.home.source === "setting" && !view.home.exists)
              }
              title={dirty ? tr("agentsTab.saveFirst") : ""}
              onClick={() => void start()}
            >
              {shown.home.signIn?.signedIn
                ? tr("agentsTab.signInAgain")
                : tr("agentsTab.signIn")}
            </Button>
          </span>
        )}
      </div>
      {login && login.state !== "none" && (
        <div
          className="agent-login"
          role="group"
          aria-label={tr("agentsTab.signInAria")}
        >
          <p
            className={
              login.state === "failed" || login.state === "expired"
                ? "warn"
                : "subtle"
            }
          >
            {loginText(login, tr)}
          </p>
          {active && login.url && (
            <a href={login.url} target="_blank" rel="noreferrer">
              {login.needsCode ? tr("agentsTab.openSignInPage") : login.url}{" "}
              <ArrowUpRight size={12} aria-hidden />
            </a>
          )}
          {active && login.code && (
            <span className="agent-login-code">
              <input
                id={`${id}-login-code`}
                readOnly
                value={login.code}
                aria-label={tr("agentsTab.signInCode")}
              />
              <button
                type="button"
                className="about-copy-button"
                aria-label={tr("agentsTab.copyCode")}
                onClick={() =>
                  copyField(`${id}-login-code`, login.code!, () => {
                    setCopied(true);
                    setTimeout(() => setCopied(false), 1200);
                  })
                }
              >
                {copied ? <Check size={13} /> : <Copy size={13} />}
              </button>
            </span>
          )}
          {active && login.needsCode && (
            <div className="secret-row">
              <Input
                aria-label={tr("agentsTab.codeFromPage")}
                autoComplete="off"
                spellCheck={false}
                value={code}
                onChange={(e) => setCode(e.target.value)}
              />
              <Button
                type="button"
                size="sm"
                disabled={!code.trim()}
                onClick={() =>
                  void run(async () => {
                    const l = await api<LoginState>(
                      `agents/${id}/login/code`,
                      "POST",
                      { code },
                    );
                    setCode("");
                    return l;
                  })
                }
              >
                {tr("agentsTab.submitCode")}
              </Button>
            </div>
          )}
          {active && (
            <Button
              type="button"
              variant="ghost"
              size="sm"
              onClick={() => void cancel()}
            >
              {tr("agentsTab.cancelSignIn")}
            </Button>
          )}
        </div>
      )}
      {error && <p className="warn">{error}</p>}
      <div className="agent-terminal">
        <small className="subtle">{tr("agentsTab.orInTerminal")}</small>
        <CopyValue id={`${id}-login-command`} value={view.home.loginCommand} />
      </div>
    </div>
  );
}
