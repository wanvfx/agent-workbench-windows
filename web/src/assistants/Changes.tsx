import { useState } from "react";
import { BookOpen, Loader2, RotateCcw, Undo2, X } from "lucide-react";
import { api } from "../lib/api";
import {
  changesChanged,
  changeText,
  type AssistantChange,
} from "../lib/assistants";
import { shortTime } from "../routines/when";
import { Button } from "../components/ui/button";
import { useI18n } from "../i18n";

// Undo and Retry for a change; an error shows next to them.
function useAct() {
  const [busy, setBusy] = useState("");
  const [error, setError] = useState("");
  const act = (c: AssistantChange, what: "undo" | "retry") => {
    setBusy(c.id);
    setError("");
    api(`assistants/changes/${c.id}/${what}`, "POST")
      .then(changesChanged)
      .catch((e) => setError(e instanceof Error ? e.message : String(e)))
      .finally(() => setBusy(""));
  };
  return { busy, error, act };
}

function Actions({
  change: c,
  busy,
  act,
}: {
  change: AssistantChange;
  busy: string;
  act: (c: AssistantChange, what: "undo" | "retry") => void;
}) {
  const { t: tr } = useI18n();
  const working = busy === c.id;
  return (
    <>
      {(c.status === "done" || c.status === "failed") && c.commit && (
        <Button
          size="sm"
          variant="ghost"
          disabled={working}
          onClick={() => act(c, "undo")}
        >
          {working ? (
            <Loader2 size={14} className="spin" />
          ) : (
            <Undo2 size={14} />
          )}
          {tr("assistants.undo")}
        </Button>
      )}
      {c.status === "failed" && c.kind === "ingest" && (
        <Button
          size="sm"
          variant="ghost"
          disabled={working}
          onClick={() => act(c, "retry")}
        >
          <RotateCcw size={14} />
          {tr("assistants.retry")}
        </Button>
      )}
    </>
  );
}

function Files({ files }: { files?: string[] }) {
  const { t: tr } = useI18n();
  if (!files?.length) return null;
  return (
    <details className="change-files">
      <summary>
        {tr(
          files.length === 1 ? "assistants.files.one" : "assistants.files.many",
          { n: files.length },
        )}
      </summary>
      <ul>
        {files.map((f) => (
          <li key={f}>
            <code>{f}</code>
          </li>
        ))}
      </ul>
    </details>
  );
}

// The latest memory update from the open conversation, above the composer
// (docs/architecture.md#background-runs); it can be closed until the next one.
export function ChangeBanner({ change }: { change: AssistantChange }) {
  const { t: tr } = useI18n();
  const [closed, setClosed] = useState("");
  const { busy, error, act } = useAct();
  if (closed === change.id + change.status) return null;
  return (
    <div className="archived-banner change-banner" role="status">
      {change.status === "running" ? (
        <Loader2 size={14} className="spin" />
      ) : (
        <BookOpen size={14} />
      )}
      <span>
        {changeText(change, tr)}
        {error && <span className="error-text"> {error}</span>}
      </span>
      <Files files={change.status === "done" ? change.files : undefined} />
      <Actions change={change} busy={busy} act={act} />
      <button
        className="change-close"
        aria-label={tr("common.close")}
        onClick={() => setClosed(change.id + change.status)}
      >
        <X size={14} />
      </button>
    </div>
  );
}

// Settings → Assistants: what background runs changed lately.
export function ChangeList({
  list,
  inside = false,
}: {
  list: AssistantChange[];
  // Inside a part with its own title.
  inside?: boolean;
}) {
  const { t: tr } = useI18n();
  const { busy, error, act } = useAct();
  if (!list.length) return null;
  const Box = inside ? "div" : "section";
  return (
    <Box className={inside ? undefined : "settings-section"}>
      {!inside && <h3>{tr("assistants.recentChanges")}</h3>}
      <p className="subtle">
        {tr("assistants.changesIntro1")}
        <code>background = true</code>
        {tr("assistants.changesIntro2")}
      </p>
      {error && (
        <p className="error-text" role="alert">
          {error}
        </p>
      )}
      <ul className="routine-list">
        {list.map((c) => (
          <li key={c.id} className="routine-item">
            <div className="routine-head">
              <span className="routine-name">{c.title}</span>
              <span className="change-actions">
                <Actions change={c} busy={busy} act={act} />
              </span>
            </div>
            <p className="routine-meta">
              {shortTime(c.started, undefined, tr)} · {c.assistant} ·{" "}
              {tr(
                c.kind === "ingest"
                  ? "assistants.change.fromConversation"
                  : "assistants.change.routine",
              )}
            </p>
            <p className={`routine-meta change-${c.status}`}>
              {changeText(c, tr)}
            </p>
            <Files files={c.files} />
          </li>
        ))}
      </ul>
    </Box>
  );
}
