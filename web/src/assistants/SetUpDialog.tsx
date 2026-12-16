import { useState, useEffect } from "react";
import { Loader2, X } from "lucide-react";
import { Dialog, DialogContent, DialogTitle } from "../components/ui/dialog";
import { Button } from "../components/ui/button";
import { Input } from "../components/ui/input";
import { api } from "../lib/api";
import { agentName } from "../lib/about";
import { agentIds, pickable, type AgentsView } from "../lib/agents";
import {
  assistantsChanged,
  LANGUAGES,
  browserLanguage,
  MAIN_NAME,
  type Language,
} from "../lib/assistants";
import { useI18n } from "../i18n";

type Agent = string;

// Assistants used before they are set up (docs/architecture.md#assistants): what setting up makes,
// the personal assistant's name and agent, and the folder for those who
// look. Confirming sets everything up and opens it.
export function SetUpDialog({
  defaultAgent,
  onClose,
  onDone,
}: {
  defaultAgent: Agent | "";
  onClose: () => void;
  // The session the welcome went to, if it started.
  onDone: (session?: string) => void;
}) {
  const { t: tr } = useI18n();
  const [name, setName] = useState(MAIN_NAME);
  const [agent, setAgent] = useState<Agent>(defaultAgent || "claude");
  // The tools the assistant may start on: the ones a conversation can start
  // with now (the picker's own rule), plus the current choice so the select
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
        const cur = defaultAgent;
        setAgentChoices(
          cur && !ids.includes(cur) ? [...ids, cur] : ids.length ? ids : ["claude"],
        );
      })
      .catch(() => {});
    return () => {
      live = false;
    };
  }, [defaultAgent]);
  const [root, setRoot] = useState("~/assistants");
  const [language, setLanguage] = useState<Language>(browserLanguage);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const shown = name.trim() || MAIN_NAME;
  const submit = async () => {
    setBusy(true);
    setError("");
    try {
      const out = await api<{ session?: string }>("assistants/setup", "POST", {
        root,
        agent,
        name: shown,
        language,
      });
      assistantsChanged();
      onDone(out.session);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };
  return (
    <Dialog open onOpenChange={(open) => !open && !busy && onClose()}>
      <DialogContent className="modal modal-content setup-dialog">
        <DialogTitle asChild>
          <h2>{tr("assistants.setup.title", { name: shown })}</h2>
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
            void submit();
          }}
        >
          <ul className="setup-points">
            <li>
              <strong>{shown}</strong>
              {tr("assistants.setup.point1After")}
            </li>
            <li>
              {tr("assistants.setup.point2", { name: shown })}
            </li>
            <li>
              {tr("assistants.setup.point3")}
            </li>
          </ul>
          {!defaultAgent && (
            <p className="error-text" role="alert">
              {tr("assistants.setup.noAgent")}
            </p>
          )}
          <label className="routine-field">
            <span className="routine-label">{tr("assistants.setup.name")}</span>
            <Input
              value={name}
              maxLength={60}
              onChange={(e) => setName(e.target.value)}
            />
          </label>
          <div className="routine-row">
            <span className="routine-label">
              {tr("assistants.setup.defaultAgent")}
            </span>
            <div className="agent-switch">
              <select
                className="agent-select"
                aria-label={tr("assistants.setup.defaultAgent")}
                value={agent}
                onChange={(e) => setAgent(e.target.value)}
              >
                {agentChoices.map((a) => (
                  <option key={a} value={a}>
                    {agentName(a)}
                  </option>
                ))}
              </select>
            </div>
          </div>
          <div className="routine-row">
            <span className="routine-label">
              {tr("assistants.setup.language")}
            </span>
            <div
              className="agent-switch"
              role="radiogroup"
              aria-label={tr("assistants.setup.language")}
            >
              {LANGUAGES.map(([v, label]) => (
                <button
                  type="button"
                  role="radio"
                  aria-checked={language === v}
                  key={v}
                  className={language === v ? "on" : ""}
                  onClick={() => setLanguage(v)}
                >
                  {label}
                </button>
              ))}
            </div>
          </div>
          <details className="setup-folder">
            <summary>{tr("assistants.setup.folder")}</summary>
            <label className="routine-field">
              <span className="routine-label">
                {tr("assistants.setup.repository")}
              </span>
              <Input
                className="routine-mono"
                value={root}
                onChange={(e) => setRoot(e.target.value)}
              />
            </label>
          </details>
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
              {tr("assistants.setup.notNow")}
            </Button>
            <Button type="submit" disabled={busy || !root.trim()}>
              {busy && <Loader2 size={14} className="spin" />}
              {tr("assistants.setup.submit", { name: shown })}
            </Button>
          </div>
        </form>
      </DialogContent>
    </Dialog>
  );
}
