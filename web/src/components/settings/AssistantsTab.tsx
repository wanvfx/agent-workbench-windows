import { useState } from "react";
import {
  ChevronDown,
  ChevronRight,
  Loader2,
  PackagePlus,
  Pencil,
  Plus,
} from "lucide-react";
import { api } from "../../lib/api";
import { ChangeList } from "../../assistants/lazy";
import {
  assistantsChanged,
  browseCatalog,
  folderFor,
  LANGUAGES,
  browserLanguage,
  MAIN_NAME,
  openAssistantSettings,
  openSessionLater,
  reloadAssistants,
  setUpAssistants,
  useChanges,
  type Assistant,
  type Assistants,
  type Language,
  type SyncState,
} from "../../lib/assistants";
import { shortTime } from "../../routines/when";
import { CatalogSection } from "../../assistants/CatalogSection";
import { Button } from "../ui/button";
import { AGENT_IDS, type AgentId } from "../../lib/agents";
import { Input } from "../ui/input";
import { SettingsDisclosure } from "./SettingsDisclosure";
import { useI18n } from "../../i18n";

type Agent = AgentId;
const SHORT_NAME: Record<AgentId, string> = {
  claude: "Claude",
  codex: "Codex",
  agy: "Antigravity",
};

function AgentChoice({
  value,
  onChange,
}: {
  value: Agent;
  onChange: (a: Agent) => void;
}) {
  const { t: tr } = useI18n();
  return (
    <div
      className="agent-switch"
      role="radiogroup"
      aria-label={tr("assistantsTab.agent")}
    >
      {AGENT_IDS.map((a) => (
        <button
          type="button"
          role="radio"
          aria-checked={value === a}
          key={a}
          className={value === a ? "on" : ""}
          onClick={() => onChange(a)}
        >
          {SHORT_NAME[a]}
        </button>
      ))}
    </div>
  );
}

// Assistants: one folder each in a repository of their own (docs/architecture.md#assistants).
// Their procedures and routines are files there; this tab sets the
// repository up, adds assistants and opens them.
export function AssistantsTab({
  value,
  onOpen,
}: {
  value: Assistants;
  onOpen: (dir: string) => void;
}) {
  const { t: tr } = useI18n();
  const [agent, setAgent] = useState<Agent>(value.defaultAgent || "claude");
  const [name, setName] = useState("");
  const [folder, setFolder] = useState("");
  const [sessions, setSessions] = useState<Assistant["sessions"]>("per-task");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [adding, setAdding] = useState(false);
  const changes = useChanges(!!value.root);
  const run = async (f: () => Promise<unknown>) => {
    setBusy(true);
    setError("");
    try {
      await f();
      assistantsChanged();
      return true;
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
      return false;
    } finally {
      setBusy(false);
    }
  };
  if (!value.root)
    return (
      <section className="settings-section">
        <h3>{tr("settings.tab.assistants")}</h3>
        <p className="subtle">
          {tr("assistantsTab.setupIntro", { name: MAIN_NAME })}
        </p>
        <div>
          <Button onClick={setUpAssistants}>{tr("assistantsTab.setUp")}</Button>
        </div>
      </section>
    );
  return (
    <>
      <section className="settings-section">
        <h3>{tr("settings.tab.assistants")}</h3>
        {!adding && (
          <div className="assistants-actions">
            <Button variant="outline" size="sm" onClick={() => setAdding(true)}>
              <Plus size={14} />
              {tr("assistantsTab.newAssistant")}
            </Button>
            <Button variant="outline" size="sm" onClick={browseCatalog}>
              <PackagePlus size={14} />
              {tr("assistantsTab.addFromCatalog")}
            </Button>
          </div>
        )}
        {adding && (
          <form
            className="assistant-form"
            onSubmit={(e) => {
              e.preventDefault();
              let session = "";
              void run(async () => {
                const out = await api<{ session?: string }>(
                  "assistants",
                  "POST",
                  { name, dir: folder || folderFor(name), agent, sessions },
                );
                session = out.session ?? "";
              }).then((ok) => {
                if (!ok) return;
                setAdding(false);
                setName("");
                setFolder("");
                // Its first conversation asks what it is for.
                if (session) openSessionLater(session);
              });
            }}
          >
            <label className="routine-field">
              <span className="routine-label">{tr("assistantsTab.name")}</span>
              <Input
                value={name}
                autoFocus
                placeholder={tr("assistantsTab.namePlaceholder")}
                onChange={(e) => setName(e.target.value)}
              />
            </label>
            <label className="routine-field">
              <span className="routine-label">
                {tr("assistantsTab.folder")}
              </span>
              <Input
                className="routine-mono"
                value={folder}
                placeholder={folderFor(name) || "weekly-report"}
                onChange={(e) => setFolder(e.target.value)}
              />
            </label>
            <div className="routine-row">
              <span className="routine-label">
                {tr("assistantsTab.defaultAgent")}
              </span>
              <AgentChoice value={agent} onChange={setAgent} />
            </div>
            <div className="routine-row">
              <span className="routine-label">
                {tr("assistantsTab.topics")}
              </span>
              <div
                className="agent-switch"
                role="radiogroup"
                aria-label={tr("assistantsTab.topics")}
              >
                {(
                  [
                    ["per-task", tr("assistantsTab.sessionPerRequest")],
                    ["continuous", tr("assistantsTab.continuous")],
                  ] as [Assistant["sessions"], string][]
                ).map(([v, label]) => (
                  <button
                    type="button"
                    role="radio"
                    aria-checked={sessions === v}
                    key={v}
                    className={sessions === v ? "on" : ""}
                    onClick={() => setSessions(v)}
                  >
                    {label}
                  </button>
                ))}
              </div>
            </div>
            {error && (
              <p className="error-text" role="alert">
                {error}
              </p>
            )}
            <div className="confirm-actions">
              <Button
                type="button"
                variant="ghost"
                onClick={() => {
                  setAdding(false);
                  setError("");
                }}
              >
                {tr("common.cancel")}
              </Button>
              <Button type="submit" disabled={busy || !name.trim()}>
                {busy && <Loader2 size={14} className="spin" />}
                {tr("assistantsTab.create")}
              </Button>
            </div>
          </form>
        )}
        <ul className="routine-list">
          {value.assistants.map((a) => (
            <AssistantItem key={a.dir} assistant={a} onOpen={onOpen} />
          ))}
        </ul>
        <SettingsDisclosure
          id="assistant-files"
          small
          title={tr("assistantsTab.aboutFiles")}
        >
          <p className="subtle">
            {tr("assistantsTab.filesP1")}
            <code>{value.root}</code>
            {tr("assistantsTab.filesP2")}
            <code>AGENTS.md</code>
            {tr("assistantsTab.filesP3")}
            <code>assistant.toml</code>
            {tr("assistantsTab.filesP4")}
            <code>settings.toml</code>
            {tr("assistantsTab.filesP5")}
            <code>AGENTS.local.md</code>
            {tr("assistantsTab.filesP6")}
          </p>
          <div>
            <Button
              variant="ghost"
              size="sm"
              title={tr("assistantsTab.reloadTitle")}
              onClick={() => void reloadAssistants()}
            >
              {tr("assistantsTab.reload")}
            </Button>
          </div>
        </SettingsDisclosure>
      </section>
      <CatalogSection />
      {!!value.mossUpdates?.length && (
        <section className="settings-section" role="status">
          <h3>{tr("assistantsTab.newerMoss")}</h3>
          <p className="subtle">
            {tr("assistantsTab.newerMossBody", {
              name: MAIN_NAME,
              files: value.mossUpdates.map((f) => f).join(", "),
            })}
          </p>
          <div className="confirm-actions">
            <Button
              variant="ghost"
              size="sm"
              onClick={() =>
                void api("assistants/moss", "POST", { take: false }).then(
                  assistantsChanged,
                )
              }
            >
              {tr("assistantsTab.keepMine")}
            </Button>
            <Button
              size="sm"
              onClick={() =>
                void api("assistants/moss", "POST", { take: true }).then(
                  assistantsChanged,
                )
              }
            >
              {tr("assistantsTab.useNewVersion")}
            </Button>
          </div>
        </section>
      )}
      <LanguageSection value={value.language ?? browserLanguage()} />
      <BackupSection root={value.root} sync={value.sync} />
      {changes.length > 0 && (
        <SettingsDisclosure
          id="assistant-changes"
          title={tr("assistantsTab.recentChanges")}
          note={String(changes.length)}
        >
          <ChangeList list={changes} inside />
        </SettingsDisclosure>
      )}
    </>
  );
}

// One assistant: open it, rename it, switch its agent (PATCH
// /api/assistants/{dir}). What is used most shows; the rest unfolds.
function AssistantItem({
  assistant: a,
  onOpen,
}: {
  assistant: Assistant;
  onOpen: (dir: string) => void;
}) {
  const { t: tr } = useI18n();
  const [naming, setNaming] = useState<string | null>(null);
  const [more, setMore] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const update = async (change: {
    name?: string;
    agent?: Agent;
    enabled?: boolean;
  }) => {
    setBusy(true);
    setError("");
    try {
      await api(`assistants/${a.dir}`, "PATCH", change);
      assistantsChanged();
      setNaming(null);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };
  const agentOK =
    !a.error &&
    (a.agent === "claude" || a.agent === "codex" || a.agent === "agy");
  return (
    <li className="routine-item">
      <div className="routine-head">
        {naming === null ? (
          <button
            type="button"
            className="routine-toggle"
            aria-expanded={more}
            aria-controls={`assistant-more-${a.dir}`}
            onClick={() => setMore(!more)}
          >
            {more ? <ChevronDown size={14} /> : <ChevronRight size={14} />}
            <span className="routine-name">
              {a.name}
              {a.dir === "main" && (
                <span className="subtle">
                  {" "}
                  · {tr("assistantsTab.personalAssistant")}
                </span>
              )}
            </span>
            {agentOK && (
              <span className="assistant-agent-mark">
                {SHORT_NAME[a.agent as AgentId]}
              </span>
            )}
          </button>
        ) : (
          <form
            className="assistant-rename"
            onSubmit={(e) => {
              e.preventDefault();
              void update({ name: naming });
            }}
          >
            <Input
              value={naming}
              autoFocus
              maxLength={60}
              aria-label={tr("assistantsTab.name")}
              onChange={(e) => setNaming(e.target.value)}
              onKeyDown={(e) => e.key === "Escape" && setNaming(null)}
            />
            <Button type="submit" size="sm" disabled={busy || !naming.trim()}>
              {tr("assistantsTab.save")}
            </Button>
          </form>
        )}
        <span className="change-actions">
          {a.dir !== "main" && !a.error && (
            <button
              type="button"
              role="switch"
              aria-checked={a.enabled !== false}
              aria-label={tr("assistantsTab.toggleAria", { name: a.name })}
              className="routine-switch"
              disabled={busy}
              onClick={() => void update({ enabled: a.enabled === false })}
            >
              {a.enabled === false
                ? tr("assistantsTab.off")
                : tr("assistantsTab.on")}
            </button>
          )}
          {!a.error && (
            <Button
              variant="ghost"
              size="sm"
              onClick={() => openAssistantSettings(a.dir)}
            >
              {tr("assistantsTab.settings")}
            </Button>
          )}
          <Button
            variant="ghost"
            size="sm"
            disabled={!!a.error}
            onClick={() => onOpen(a.dir)}
          >
            {tr("assistantsTab.open")}
          </Button>
        </span>
      </div>
      {more && (
        <div className="assistant-more" id={`assistant-more-${a.dir}`}>
          {agentOK && (
            <AgentChoice
              value={a.agent as Agent}
              onChange={(agent) => !busy && void update({ agent })}
            />
          )}
          <span className="routine-meta">
            <code>{a.dir}/</code>
            {a.sessions &&
              ` · ${
                a.sessions === "continuous"
                  ? tr("assistantsTab.metaContinuous")
                  : tr("assistantsTab.metaPerRequest")
              }`}
            {a.memory === "wiki" && ` · ${tr("assistantsTab.keepsWiki")}`}
            {a.routines > 0 &&
              ` · ${
                a.routines === 1
                  ? tr("assistantsTab.routineOne")
                  : tr("assistantsTab.routineMany", { count: a.routines })
              }`}
          </span>
          {naming === null && !a.error && (
            <Button
              variant="ghost"
              size="sm"
              aria-label={tr("assistantsTab.renameAria", { name: a.name })}
              onClick={() => setNaming(a.name)}
            >
              <Pencil size={14} />
              {tr("assistantsTab.rename")}
            </Button>
          )}
          {a.dir === "main" && !a.error && (
            <Button
              variant="ghost"
              size="sm"
              disabled={busy}
              title={tr("assistantsTab.welcomeTitle")}
              onClick={() => {
                setBusy(true);
                setError("");
                api<{ session: string }>("assistants/main/welcome", "POST")
                  .then((out) => openSessionLater(out.session))
                  .catch((e) =>
                    setError(e instanceof Error ? e.message : String(e)),
                  )
                  .finally(() => setBusy(false));
              }}
            >
              {tr("assistantsTab.welcome")}
            </Button>
          )}
        </div>
      )}
      {error && <p className="routine-meta error-text">{error}</p>}
      {a.error && (
        <p className="routine-meta error-text">assistant.toml: {a.error}</p>
      )}
    </li>
  );
}

// The language assistants write to the user in (PATCH settings).
function LanguageSection({ value }: { value: Language }) {
  const { t: tr } = useI18n();
  const [error, setError] = useState("");
  return (
    <section className="settings-section language-row">
      <h3>{tr("assistantsTab.language")}</h3>
      <div
        className="agent-switch"
        role="radiogroup"
        aria-label={tr("assistantsTab.language")}
        aria-describedby="language-note"
      >
        {LANGUAGES.map(([v, label]) => (
          <button
            type="button"
            role="radio"
            aria-checked={value === v}
            key={v}
            className={value === v ? "on" : ""}
            onClick={() =>
              api("assistants/settings", "PATCH", { language: v })
                .then(() => {
                  setError("");
                  assistantsChanged();
                })
                .catch((e) =>
                  setError(e instanceof Error ? e.message : String(e)),
                )
            }
          >
            {label}
          </button>
        ))}
      </div>
      <span id="language-note" className="subtle">
        {tr("assistantsTab.languageNote")}
      </span>
      {error && <p className="error-text">{error}</p>}
    </section>
  );
}

// Where the repository of assistants is backed up: its remote, what is not
// pushed yet; a private GitHub repository made with gh when there is none.
function BackupSection({ root, sync }: { root: string; sync?: SyncState }) {
  const { t: tr } = useI18n();
  const [name, setName] = useState(() => root.split("/").pop() || "assistants");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const act = (path: string, body?: unknown) => {
    setBusy(true);
    setError("");
    api(path, "POST", body)
      .then(assistantsChanged)
      .catch((e) => setError(e instanceof Error ? e.message : String(e)))
      .finally(() => setBusy(false));
  };
  const note = !sync
    ? undefined
    : !sync.remote
      ? tr("assistantsTab.notBackedUp")
      : sync.error
        ? tr("assistantsTab.pushFailed")
        : sync.ahead > 0
          ? tr("assistantsTab.aheadCount", { count: sync.ahead })
          : sync.ahead === 0
            ? tr("assistantsTab.upToDate")
            : tr("assistantsTab.notPushedYet");
  return (
    <SettingsDisclosure
      id="assistant-backup"
      title={tr("assistantsTab.backup")}
      note={note}
      // What needs the user shows by itself.
      force={!!sync?.remote && (!!sync.error || sync.ahead !== 0)}
    >
      {sync?.remote ? (
        <>
          <p className="subtle">
            {tr("assistantsTab.backupPushedPrefix")}
            <code>{sync.remote}</code>
            {tr("assistantsTab.backupPushedSuffix")}
            {sync.ahead > 0
              ? sync.ahead === 1
                ? tr("assistantsTab.commitsNotPushedOne")
                : tr("assistantsTab.commitsNotPushedMany", {
                    count: sync.ahead,
                  })
              : sync.ahead === 0
                ? tr("assistantsTab.upToDateSentence")
                : tr("assistantsTab.notPushedYetSentence")}
            {sync.pushed &&
              tr("assistantsTab.lastPush", {
                time: shortTime(sync.pushed, undefined, tr),
              })}
          </p>
          {sync.error && <p className="error-text">{sync.error}</p>}
          <div>
            <Button
              variant="outline"
              size="sm"
              disabled={busy}
              onClick={() => act("assistants/sync")}
            >
              {busy && <Loader2 size={14} className="spin" />}
              {tr("assistantsTab.pushNow")}
            </Button>
          </div>
        </>
      ) : (
        <>
          <p className="subtle">{tr("assistantsTab.backupIntro")}</p>
          <form
            className="assistant-rename"
            onSubmit={(e) => {
              e.preventDefault();
              act("assistants/github", { name });
            }}
          >
            <Input
              value={name}
              aria-label={tr("assistantsTab.repoName")}
              onChange={(e) => setName(e.target.value)}
            />
            <Button type="submit" size="sm" disabled={busy || !name.trim()}>
              {busy && <Loader2 size={14} className="spin" />}
              {tr("assistantsTab.createPrivateRepo")}
            </Button>
          </form>
        </>
      )}
      {error && <p className="error-text">{error}</p>}
    </SettingsDisclosure>
  );
}
