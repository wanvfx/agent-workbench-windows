import { agentName } from "../../lib/agents";
import { useEffect, useState } from "react";
import { ArrowUpRight, Check, Copy, RefreshCw } from "lucide-react";
import { api } from "../../lib/api";
import {
  ENGINES,
  bytes,
  diagnostics,
  engineText,
  newer,
  uptime,
  type About,
  type AboutAgent,
} from "../../lib/about";
import { copyField } from "../../lib/copy";
import {
  busySessions,
  lastUpdate,
  restartEffect,
  updateUnderWay,
} from "../../lib/update";
import { usePreferences } from "../../composer/suggestion";
import { ContinueToggle } from "../ContinueToggle";
import { Button } from "../ui/button";
import { useI18n, type StringKey } from "../../i18n";
import { UnitPlate } from "../../slassgear-vi";
import { OTHER_UNITS, SeriesMark } from "../Logo";

// Restrained industrial nameplate card for SG-00 Magi Dock (About tab).
export function UnitNameplate({
  version,
  license = "MIT",
}: {
  version: string;
  license?: string;
}) {
  return (
    <div className="about-nameplate">
      <div className="about-nameplate-main">
        <UnitPlate lang="en" />
        <div className="about-nameplate-info">
          <div className="about-nameplate-title">
            <strong>SG-00 Magi Dock</strong>
            <span className="about-nameplate-ver">{version}</span>
          </div>
          <p className="subtle">
            Local-first command dock for Claude Code, Codex, Antigravity and
            DeepSeek Harness. Drives your official CLIs directly and keeps
            logins and session records on this machine.
          </p>
          <p className="about-nameplate-meta">{license} · Offline-First</p>
        </div>
      </div>
      <div className="about-nameplate-foot">
        <span>
          SlassGear Toolkit · Made by winkidney ·{" "}
          <a href="https://slassgear.com" target="_blank" rel="noreferrer">
            slassgear.com <ArrowUpRight size={11} aria-hidden />
          </a>
        </span>
        <span className="about-nameplate-series">
          {OTHER_UNITS.map((u) => (
            <a
              key={u.id}
              href={`https://slassgear.com/#sg-${u.id}`}
              target="_blank"
              rel="noreferrer"
            >
              <SeriesMark id={u.id} /> SG-{u.id} {u.name}
            </a>
          ))}
        </span>
      </div>
    </div>
  );
}

const HOME_SOURCES: Record<string, StringKey> = {
  setting: "about.homeSourceSetting",
  environment: "about.homeSourceEnvironment",
};

const FEATURES: Record<string, StringKey> = {
  "--prompt-suggestions": "about.featurePromptSuggestions",
  "--include-hook-events": "about.featureHookEvents",
};

export function CopyValue({ id, value }: { id: string; value: string }) {
  const { t: tr } = useI18n();
  const [done, setDone] = useState(false);
  return (
    <span className="about-copy">
      <input id={id} readOnly value={value} aria-label={id} />
      <button
        type="button"
        className="about-copy-button"
        aria-label={tr("about.copy")}
        title={done ? tr("about.copied") : tr("about.copy")}
        onClick={() =>
          copyField(id, value, () => {
            setDone(true);
            setTimeout(() => setDone(false), 1200);
          })
        }
      >
        {done ? <Check size={13} /> : <Copy size={13} />}
      </button>
    </span>
  );
}

// Exported for tests.
export function AgentRow({ agent }: { agent: AboutAgent }) {
  const { t: tr } = useI18n();
  const name = agentName(agent.name);
  const homeSource = HOME_SOURCES[agent.homeSource ?? ""];
  return (
    <div className="about-agent">
      <div className="about-agent-head">
        <strong>{name}</strong>
        {agent.path ? (
          <span>
            {agent.version || agent.error || tr("about.versionUnknown")}
          </span>
        ) : (
          <span className="warn">{agent.error || tr("about.notFound")}</span>
        )}
      </div>
      {agent.path && (
        <CopyValue id={`about-path-${agent.name}`} value={agent.path} />
      )}
      {(agent.source === "setting" || agent.home) && (
        <p className="subtle about-agent-home">
          {agent.source === "setting" && `${tr("about.programChosen")} `}
          {agent.home &&
            `${tr("about.homeLabel", { path: agent.home })}${homeSource ? tr(homeSource) : ""}`}
        </p>
      )}
      {(agent.features?.length || agent.missing?.length) && (
        <ul
          className="about-features"
          aria-label={tr("about.featuresAria", { name })}
        >
          {agent.features?.map((f) => (
            <li key={f}>
              <Check size={12} aria-hidden /> {tr(FEATURES[f] ?? f)}
            </li>
          ))}
          {agent.missing?.map((f) => (
            <li key={f} className="warn">
              {tr("about.needsNewer", {
                feature: tr(FEATURES[f] ?? f),
                name,
              })}
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

type Update = { current: string; latest: string; url?: string };
type Busy = { id: string; title?: string; nativeId?: string };

// About: this workbench, the agents it runs, its data; read when the tab
// is shown, and gone with the dialog.
export function AboutTab({ active }: { active: boolean }) {
  const { t: tr } = useI18n();
  const [about, setAbout] = useState<About | null>(null);
  const [error, setError] = useState("");
  const [update, setUpdate] = useState<Update | null>(null);
  const [checking, setChecking] = useState(false);
  const [updateError, setUpdateError] = useState("");
  const [copied, setCopied] = useState(false);
  // Install and restart: the release being installed, and the
  // sessions to confirm a restart over.
  const [installing, setInstalling] = useState("");
  const [confirm, setConfirm] = useState<Busy[] | null>(null);
  const { prefs } = usePreferences();
  const lastState = about?.update?.last?.state;
  // While an update runs, About is read again until the workbench it
  // restarts says how it went; requests fail meanwhile.
  useEffect(() => {
    if (!active || (!installing && !updateUnderWay(about?.update?.last)))
      return;
    const t = window.setInterval(() => {
      api<About>("about")
        .then((v) => {
          setAbout(v);
          if (!updateUnderWay(v.update?.last)) setInstalling("");
        })
        .catch(() => {});
    }, 3000);
    return () => window.clearInterval(t);
  }, [active, installing, lastState]);
  useEffect(() => {
    if (!active || about) return;
    let live = true;
    api<About>("about")
      .then((v) => live && setAbout(v))
      .catch(
        (e) => live && setError(e instanceof Error ? e.message : String(e)),
      );
    return () => {
      live = false;
    };
  }, [active, about]);
  if (error)
    return (
      <p role="alert" className="error-text">
        {error}
      </p>
    );
  if (!about) return <p className="subtle">{tr("about.loading")}</p>;
  const w = about.workbench;
  // A release build prints its version without the tag's v (0.7.24);
  // a build of the repository says how far past a tag it is.
  const release = /^v?\d+\.\d+\.\d+$/.test(w.version);
  const check = async () => {
    setChecking(true);
    setUpdateError("");
    try {
      setUpdate(await api<Update>("updates"));
    } catch (e) {
      setUpdateError(e instanceof Error ? e.message : String(e));
    } finally {
      setChecking(false);
    }
  };
  const install = async (to: string) => {
    setConfirm(null);
    setUpdateError("");
    try {
      await api("update", "POST", { to });
      setInstalling(to);
    } catch (e) {
      setUpdateError(e instanceof Error ? e.message : String(e));
    }
  };
  // Sessions that work or wait for the user are named first.
  const begin = async (to: string) => {
    setUpdateError("");
    const busy = busySessions(
      await api<(Busy & { status: string; attention?: string })[]>(
        "sessions",
      ).catch(() => []),
    );
    if (busy.length) setConfirm(busy);
    else await install(to);
  };
  const last = lastUpdate(about.update?.last, w.version, tr);
  const report = diagnostics(about, undefined, tr);
  const sessions = about.data.sessions ?? {};
  return (
    <>
      <section className="settings-section">
        <h3>Agent Workbench</h3>
        <dl className="about-list">
          <dt>{tr("about.version")}</dt>
          <dd>
            {w.version}
            {release && w.repo && (
              <a
                className="about-link"
                // The client's releases are tagged client-<version>-<date>-<sha>,
                // not v<version>, so a link to a bare tag 404s. The list is the
                // one address that always exists.
                href={`${w.repo}/releases`}
                target="_blank"
                rel="noreferrer"
              >
                {tr("about.releaseNotes")}{" "}
                <ArrowUpRight size={12} aria-hidden />
              </a>
            )}
          </dd>
          {w.build && (
            <>
              <dt>{tr("about.webBuild")}</dt>
              <dd>
                <code>{w.build}</code>
              </dd>
            </>
          )}
          {w.started && (
            <>
              <dt>{tr("about.runningFor")}</dt>
              <dd title={new Date(w.started).toLocaleString()}>
                {uptime(w.started, undefined, tr)}
              </dd>
            </>
          )}
          {w.engines && (
            <>
              <dt>{tr("about.engines")}</dt>
              <dd>{engineText(w.engines, tr)}</dd>
            </>
          )}
          <dt>{tr("about.platform")}</dt>
          <dd>
            {w.platform} · {w.go}
          </dd>
          {w.instance && w.instance !== "agent-workbench" && (
            <>
              <dt>{tr("about.instance")}</dt>
              <dd>
                <code>{w.instance}</code>
              </dd>
            </>
          )}
          {w.listen && (
            <>
              <dt>{tr("about.address")}</dt>
              <dd>
                <code>{w.listen}</code>
              </dd>
            </>
          )}
          {w.dataDir && (
            <>
              <dt>{tr("about.dataDirectory")}</dt>
              <dd>
                <CopyValue id="about-data-dir" value={w.dataDir} />
              </dd>
            </>
          )}
          {w.autostart && (
            <>
              <dt>{tr("about.startAtLogin")}</dt>
              <dd>{w.autostart}</dd>
            </>
          )}
        </dl>
        <div className="about-update">
          <Button
            type="button"
            variant="outline"
            size="sm"
            disabled={checking}
            onClick={() => void check()}
          >
            <RefreshCw size={14} className={checking ? "spin" : undefined} />
            {tr("about.checkUpdates")}
          </Button>
          {update &&
            (newer(w.version, update.latest) ? (
              <>
                <a href={update.url} target="_blank" rel="noreferrer">
                  {tr("about.updateAvailable", { version: update.latest })}{" "}
                  <ArrowUpRight size={12} aria-hidden />
                </a>
                {about.update?.can ? (
                  <Button
                    type="button"
                    size="sm"
                    disabled={!!installing || !!confirm}
                    onClick={() => void begin(update.latest)}
                  >
                    {tr("about.installAndRestart")}
                  </Button>
                ) : (
                  about.update?.blocked && (
                    <span className="subtle">
                      {tr("about.notFromHere", {
                        reason: about.update.blocked,
                      })}
                    </span>
                  )
                )}
              </>
            ) : release ? (
              <span className="subtle">{tr("about.latestRelease")}</span>
            ) : (
              <span className="subtle">
                {tr("about.devBuild", { version: update.latest })}
              </span>
            ))}
          {updateError && <span className="warn">{updateError}</span>}
        </div>
        {confirm && update && (
          <div
            role="alertdialog"
            aria-label={tr("about.installConfirm", { version: update.latest })}
            className="about-update-confirm"
          >
            <p>
              {tr(
                confirm.length === 1
                  ? "about.installConfirmBusyOne"
                  : "about.installConfirmBusyMany",
                { version: update.latest, count: confirm.length },
              )}
            </p>
            <ul>
              {confirm.slice(0, 5).map((s) => (
                <li key={s.id}>{s.title || s.nativeId || s.id}</li>
              ))}
              {confirm.length > 5 && (
                <li>{tr("about.more", { count: confirm.length - 5 })}</li>
              )}
            </ul>
            <p className="subtle">
              {restartEffect(!!prefs?.continueAfterUpdate)}
            </p>
            <div className="confirm-actions">
              <Button
                type="button"
                variant="ghost"
                size="sm"
                onClick={() => setConfirm(null)}
              >
                {tr("common.cancel")}
              </Button>
              <Button
                type="button"
                size="sm"
                onClick={() => void install(update.latest)}
              >
                {tr("about.restartNow")}
              </Button>
            </div>
          </div>
        )}
        {installing && !updateUnderWay(about.update?.last) ? (
          <p className="about-update-status" role="status">
            {tr("about.installing", { version: installing })}
          </p>
        ) : (
          last && (
            <p
              className={
                "about-update-status" + (last.warn ? " about-update-warn" : "")
              }
              role="status"
            >
              {last.text}
            </p>
          )
        )}
        <ContinueToggle />
      </section>
      <section className="settings-section">
        <h3>{tr("settings.tab.agents")}</h3>
        {about.agents.map((a) => (
          <AgentRow key={a.name} agent={a} />
        ))}
      </section>
      <section className="settings-section">
        <h3>{tr("about.data")}</h3>
        <dl className="about-list">
          <dt>{tr("about.localData")}</dt>
          <dd>{bytes(about.data.storageBytes)}</dd>
          <dt>{tr("about.liveEventsKept")}</dt>
          <dd>{tr("about.days", { count: about.data.retentionDays ?? 7 })}</dd>
          <dt>{tr("about.sessions")}</dt>
          <dd>
            Claude {sessions.claude ?? 0} · Codex {sessions.codex ?? 0} ·
              Antigravity {sessions.agy ?? 0} · DSH {sessions.dsh ?? 0}
              {sessions.subagents
                ? ` · ${tr("about.subagents", { count: sessions.subagents })}`
                : ""}
          </dd>
        </dl>
        <p className="subtle">{tr("about.dataNote")}</p>
      </section>
      <section className="settings-section">
        <h3>{tr("about.diagnostics")}</h3>
        <textarea
          id="about-diagnostics"
          className="about-diagnostics"
          readOnly
          rows={6}
          value={report}
          aria-label={tr("about.diagnostics")}
        />
        <div className="about-update">
          <Button
            type="button"
            variant="outline"
            size="sm"
            onClick={() =>
              copyField("about-diagnostics", report, () => {
                setCopied(true);
                setTimeout(() => setCopied(false), 1200);
              })
            }
          >
            {copied ? <Check size={14} /> : <Copy size={14} />}
            {tr("about.copyDiagnostics")}
          </Button>
          {w.repo && (
            <a href={w.repo} target="_blank" rel="noreferrer">
              GitHub <ArrowUpRight size={12} aria-hidden />
            </a>
          )}
          {w.license && (
            <span className="subtle">
              {tr("about.license", { license: w.license })}
            </span>
          )}
        </div>
      </section>
    </>
  );
}
