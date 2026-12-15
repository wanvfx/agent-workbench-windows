import { AgentIcon } from "../components/AgentIcon";
import type { RecordRemains } from "./useTranscript";
import { useI18n } from "../i18n";

// A Codex thread whose record is gone: Codex still lists it, but there is
// nothing to show or continue. What its index keeps is shown instead.
export function RecordMissing({ remains }: { remains: RecordRemains }) {
  const { t: tr } = useI18n();
  const created = remains.created ? new Date(remains.created) : null;
  return (
    <div className="empty-conversation record-missing">
      <AgentIcon agent="codex" size={48} />
      <h1>{tr("transcript.recordMissing.title")}</h1>
      <p>
        {tr("transcript.recordMissing.body")}
        {created &&
          tr("transcript.recordMissing.started", {
            date: created.toLocaleDateString(),
          })}
      </p>
      {remains.firstMessage && (
        <blockquote className="record-first-message">
          {remains.firstMessage}
        </blockquote>
      )}
      {remains.tokensUsed ? (
        <p className="subtle">
          {tr("transcript.recordMissing.tokens", {
            count: remains.tokensUsed.toLocaleString(),
          })}
        </p>
      ) : null}
    </div>
  );
}
