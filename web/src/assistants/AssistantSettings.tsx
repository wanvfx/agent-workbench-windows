import { useEffect, useState } from "react";
import { FileText, Loader2, X } from "lucide-react";
import { Dialog, DialogContent, DialogTitle } from "../components/ui/dialog";
import { Button } from "../components/ui/button";
import { Input } from "../components/ui/input";
import { Textarea } from "../components/ui/textarea";
import { agentName } from "../lib/about";
import { api } from "../lib/api";
import { agentIds, pickable, type AgentsView } from "../lib/agents";
import { NewSessionOptions } from "../AgentControls";
import { OPTION_KEYS, type Options } from "../agentOptions";
import {
  assistantsChanged,
  catalogName,
  routinesOf,
  type Assistant,
} from "../lib/assistants";
import type { Routine } from "../routines/when";
import { RoutineLine } from "../routines/RoutineLine";
import { openRoutine } from "../routines/open";
import { IconPicker } from "./IconPicker";
import { CatalogUpdatePanel } from "./CatalogUpdatePanel";
import { DEFAULT_ICON } from "../components/AssistantIcon";
import { useI18n } from "../i18n";

type Agent = string;

// A table as assistant.toml keeps it: only the keys that are set.
const table = (o?: Options) => {
  const out: Options = {};
  for (const k of OPTION_KEYS) if (o?.[k]) out[k] = o[k];
  return out;
};
const sameTable = (a?: Options, b?: Options) =>
  OPTION_KEYS.every((k) => (a?.[k] ?? "") === (b?.[k] ?? ""));

const lines = (s: string) =>
  s
    .split("\n")
    .map((l) => l.trim())
    .filter(Boolean);

// One assistant's settings (docs/architecture.md#files-and-settings): its home card, agent, topics, on/off,
// routines and files. Saving changes only those lines of its assistant.toml.
export function AssistantSettings({
  assistant: a,
  installed,
  onClose,
  onOpenFile,
}: {
  assistant: Assistant;
  installed?: { claude?: boolean; codex?: boolean; agy?: boolean };
  onClose: () => void;
  onOpenFile?: (path: string) => void;
}) {
  const { t: tr } = useI18n();
  const [name, setName] = useState(a.name);
  const [description, setDescription] = useState(a.description ?? "");
  const [capabilities, setCapabilities] = useState(
    (a.capabilities ?? []).join("\n"),
  );
  const [examples, setExamples] = useState((a.examples ?? []).join("\n"));
  const [requires, setRequires] = useState((a.requires ?? []).join("\n"));
  const [agent, setAgent] = useState<Agent>(
    a.agent === "codex" ? "codex" : a.agent === "agy" ? "agy" : "claude",
  );
  // The tools this assistant can be set to: the ones a conversation can start
  // with now (the picker's own rule), plus its current choice so the list
  // always has a matching entry.
  const [agentChoices, setAgentChoices] = useState<Agent[]>([
    "claude",
    "codex",
    "agy",
  ]);
  useEffect(() => {
    let live = true;
    void api<AgentsView>("agents/setup")
      .then((v) => {
        if (!live) return;
        const ids = agentIds(v).filter((id) => pickable(v[id]));
        const cur = a.agent;
        setAgentChoices(
          cur && !ids.includes(cur) ? [...ids, cur] : ids.length ? ids : ["claude"],
        );
      })
      .catch(() => {});
    return () => {
      live = false;
    };
  }, [a.agent]);
  const [sessions, setSessions] = useState<Assistant["sessions"]>(
    a.sessions || "per-task",
  );
  const [enabled, setEnabled] = useState(a.enabled !== false);
  // Its icon (docs/architecture.md#files-and-settings): a drawing's name, or "file" for its uploaded image.
  const [icon, setIcon] = useState(a.icon || DEFAULT_ICON);
  // Its own session settings, per agent (docs/architecture.md#files-and-settings), and what an unset one
  // falls back to (Settings → Agents). Every tool the assistant names is
  // carried, so a tool outside the old three keeps its saved settings.
  const [options, setOptions] = useState<Partial<Record<Agent, Options>>>(() => {
    const start: Partial<Record<Agent, Options>> = {
      claude: table(a.options?.claude),
      codex: table(a.options?.codex),
      agy: table(a.options?.agy),
    };
    for (const [id, t] of Object.entries(a.options ?? {})) {
      start[id] = table(t);
    }
    return start;
  });
  const [fallbacks, setFallbacks] = useState<Options>({});
  useEffect(() => {
    let live = true;
    setFallbacks({});
    api<Options>(`agents/${agent}/defaults`)
      .then((v) => live && setFallbacks(v))
      .catch(() => {});
    return () => {
      live = false;
    };
  }, [agent]);
  const [routines, setRoutines] = useState<Routine[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const loadRoutines = () =>
    api<Routine[]>("routines")
      .then((list) => setRoutines(routinesOf(list, a.dir)))
      .catch(() => setRoutines([]));
  useEffect(() => {
    void loadRoutines();
  }, [a.dir]);
  const save = async () => {
    const patch: Record<string, unknown> = {};
    if (name.trim() !== a.name) patch.name = name.trim();
    if (description.trim() !== (a.description ?? ""))
      patch.description = description.trim();
    if (lines(capabilities).join("\n") !== (a.capabilities ?? []).join("\n"))
      patch.capabilities = lines(capabilities);
    if (lines(examples).join("\n") !== (a.examples ?? []).join("\n"))
      patch.examples = lines(examples);
    if (lines(requires).join("\n") !== (a.requires ?? []).join("\n"))
      patch.requires = lines(requires);
    if (agent !== a.agent) patch.agent = agent;
    if (sessions !== a.sessions) patch.sessions = sessions;
    if (enabled !== (a.enabled !== false)) patch.enabled = enabled;
    // An upload took effect already; a drawing is saved here. Going back
    // to the uploaded image names its file again.
    if (icon !== (a.icon || DEFAULT_ICON))
      patch.icon = icon === "file" ? "icon.png" : icon;
    const changedOptions: Partial<Record<Agent, Options>> = {};
    // Every tool this dialog showed a table for, not a fixed three: a tool the
    // assistant already names keeps its settings editable.
    const tables = new Set<Agent>([
      ...Object.keys(options),
      ...Object.keys(a.options ?? {}),
    ]);
    for (const v of tables)
      if (!sameTable(options[v], a.options?.[v]))
        changedOptions[v] = table(options[v]);
    if (Object.keys(changedOptions).length) patch.options = changedOptions;
    if (!Object.keys(patch).length) return onClose();
    setBusy(true);
    setError("");
    try {
      await api(`assistants/${a.dir}`, "PATCH", patch);
      assistantsChanged();
      onClose();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };
  const main = a.dir === "main";
  return (
    <Dialog open onOpenChange={(open) => !open && !busy && onClose()}>
      <DialogContent className="modal modal-content setup-dialog assistant-settings">
        <DialogTitle asChild>
          <h2>{tr("assistantSettings.title", { name: a.name })}</h2>
        </DialogTitle>
        <button
          className="modal-close"
          aria-label={tr("common.close")}
          disabled={busy}
          onClick={onClose}
        >
          <X size={18} />
        </button>
        <form
          className="assistant-form"
          onSubmit={(e) => {
            e.preventDefault();
            void save();
          }}
        >
          {a.catalog && (
            <p className="subtle assistant-origin">
              {tr("assistantSettings.fromCatalog")}
              <code>{catalogName(a.catalog.url)}</code>
              {tr("assistantSettings.atCommit")}
              <code>{a.catalog.commit.slice(0, 7)}</code>
              {tr("assistantSettings.yourSettingsIn")}
              <code>settings.toml</code>
              {tr("assistantSettings.period")}
              {!!a.catalog.changed?.length &&
                ` ${tr("assistantSettings.changedFiles", { files: a.catalog.changed.join(", ") })}`}
              {!!a.catalog.missing?.length &&
                ` ${tr("assistantSettings.missingFiles", { files: a.catalog.missing.join(", ") })}`}
            </p>
          )}
          <CatalogUpdatePanel assistant={a} onUpdated={onClose} />
          <IconPicker
            assistant={a}
            agent={agent}
            icon={icon}
            onPick={setIcon}
          />
          <label className="routine-field">
            <span className="routine-label">
              {tr("assistantSettings.name")}
            </span>
            <Input
              value={name}
              maxLength={60}
              onChange={(e) => setName(e.target.value)}
            />
          </label>
          <label className="routine-field">
            <span className="routine-label">
              {tr("assistantSettings.description")}
            </span>
            <Input
              value={description}
              maxLength={200}
              onChange={(e) => setDescription(e.target.value)}
            />
          </label>
          <label className="routine-field">
            <span className="routine-label">
              {tr("assistantSettings.capabilities")}
            </span>
            <Textarea
              rows={4}
              value={capabilities}
              onChange={(e) => setCapabilities(e.target.value)}
            />
          </label>
          <label className="routine-field">
            <span className="routine-label">
              {tr("assistantSettings.examples")}
            </span>
            <Textarea
              rows={3}
              value={examples}
              onChange={(e) => setExamples(e.target.value)}
            />
          </label>
          <label className="routine-field">
            <span className="routine-label">
              {tr("assistantSettings.requires")}
            </span>
            <Textarea
              rows={2}
              value={requires}
              onChange={(e) => setRequires(e.target.value)}
            />
          </label>
          <div className="routine-row">
            <span className="routine-label">
              {tr("assistantSettings.defaultAgent")}
            </span>
            <div className="agent-switch">
              <select
                className="agent-select"
                aria-label={tr("assistantSettings.defaultAgent")}
                value={agent}
                onChange={(e) => setAgent(e.target.value)}
              >
                {agentChoices.map((v) => (
                  <option key={v} value={v}>
                    {agentName(v)}
                  </option>
                ))}
              </select>
            </div>
          </div>
          <div className="assistant-settings-block">
            <span className="routine-label">
              {tr("assistantSettings.sessionsStartWith", {
                agent: agentName(agent),
              })}
            </span>
            <NewSessionOptions
              agent={agent}
              cwd={a.path}
              value={options[agent] ?? {}}
              onChange={(o) => setOptions((x) => ({ ...x, [agent]: o }))}
              defaultsFrom={null}
              fallbacks={fallbacks}
              labelPrefix={tr("assistantSettings.defaultPrefix")}
            />
            <span className="subtle assistant-settings-hint">
              {tr("assistantSettings.defaultHint")}
            </span>
          </div>
          <div className="routine-row">
            <span className="routine-label">
              {tr("assistantSettings.topics")}
            </span>
            <div
              className="agent-switch"
              role="radiogroup"
              aria-label={tr("assistantSettings.topics")}
            >
              {(
                [
                  ["per-task", "assistantSettings.perRequest"],
                  ["continuous", "assistantSettings.continuous"],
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
                  {tr(label)}
                </button>
              ))}
            </div>
          </div>
          {!main && (
            <label className="routine-row">
              <input
                type="checkbox"
                checked={enabled}
                onChange={(e) => setEnabled(e.target.checked)}
              />
              <span>
                {tr("assistantSettings.turnedOn")}
              </span>
            </label>
          )}
          {routines.length > 0 && (
            <div className="assistant-settings-block">
              <span className="routine-label">{tr("routines.title")}</span>
              <ul className="routine-lines">
                {routines.map((r) => (
                  <li key={r.id}>
                    <RoutineLine
                      routine={r}
                      onChanged={() => void loadRoutines()}
                      onOpenRuns={() => {
                        onClose();
                        openRoutine(r.id);
                      }}
                    />
                  </li>
                ))}
              </ul>
            </div>
          )}
          {onOpenFile && (
            <div className="assistant-settings-block">
              <span className="routine-label">
                {tr("assistantSettings.files")}
              </span>
              <div className="assistant-home-foot">
                {["AGENTS.md", "assistant.toml", "config.toml"].map((f) => (
                  <Button
                    key={f}
                    type="button"
                    variant="ghost"
                    size="sm"
                    onClick={() => {
                      onClose();
                      onOpenFile(a.path + "/" + f);
                    }}
                  >
                    <FileText size={14} />
                    {f}
                  </Button>
                ))}
              </div>
            </div>
          )}
          {error && (
            <p className="error-text" role="alert">
              {error}
            </p>
          )}
          <div className="confirm-actions">
            <Button
              type="button"
              variant="ghost"
              disabled={busy}
              onClick={onClose}
            >
              {tr("common.cancel")}
            </Button>
            <Button type="submit" disabled={busy || !name.trim()}>
              {busy && <Loader2 size={14} className="spin" />}
              {tr("assistantSettings.save")}
            </Button>
          </div>
        </form>
      </DialogContent>
    </Dialog>
  );
}
