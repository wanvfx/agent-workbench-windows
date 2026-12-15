import { useRef, useState } from "react";
import { X } from "lucide-react";
import { Dialog, DialogContent, DialogTitle } from "../components/ui/dialog";
import { Button } from "../components/ui/button";
import { TextEditor, type TextIO } from "../preview/TextEditor";
import { mayLeave } from "../preview/unsaved";
import { readSnippetsFile, saveSnippetsFile } from "../composer/snippets";
import { useI18n } from "../i18n";

// "/snippets" (docs/architecture.md#snippets): the snippets file in the editor the preview panel
// uses, in a dialog, since the file is in no session's folder and the
// new-session page has no panel. Saving it is all it takes: no agent.
export function SnippetsDialog({ onClose }: { onClose: () => void }) {
  const { t: tr } = useI18n();
  const [path, setPath] = useState("shared/wiki/snippets.md");
  const [missing, setMissing] = useState(false);
  const [error, setError] = useState("");
  const failed = useRef(false);
  // The editor's unsaved changes, apart from the preview panel's.
  const guard = useRef(Symbol("snippets")).current;
  const io = useRef<TextIO>({
    load: async () => {
      const f = await readSnippetsFile();
      setPath(f.path);
      setMissing(!f.exists);
      return { text: f.text, stamp: f.stamp };
    },
    save: async (text, stamp) => {
      const next = await saveSnippetsFile(text, stamp);
      setMissing(false);
      return next;
    },
  }).current;
  const close = () => {
    if (mayLeave(guard, tr)) onClose();
  };
  return (
    <Dialog open onOpenChange={(open) => !open && close()}>
      <DialogContent
        className="modal modal-content snippets-dialog"
        // Esc in the text box lets go of it (TextEditor); Esc again closes.
        onEscapeKeyDown={(e) => {
          if (e.target instanceof HTMLTextAreaElement) e.preventDefault();
        }}
      >
        <DialogTitle asChild>
          <h2>{tr("snippets.title")}</h2>
        </DialogTitle>
        <button
          className="modal-close"
          aria-label={tr("common.close")}
          onClick={close}
        >
          <X size={18} />
        </button>
        <p className="subtle">
          {tr("snippets.intro.before")}
          <code>## name</code>
          {tr("snippets.intro.mid")}
          <code>&gt; </code>
          {" "}
          {tr("snippets.intro.after")}
          <code>/s name</code>
          {tr("snippets.intro.use")}
          {missing && tr("snippets.missing")}
        </p>
        {error ? (
          <div className="snippets-error" role="alert">
            <span>{error}</span>
            <Button size="sm" variant="outline" onClick={onClose}>
              {tr("common.close")}
            </Button>
          </div>
        ) : (
          <TextEditor
            session=""
            path={path}
            io={io}
            guard={guard}
            onDone={() => !failed.current && onClose()}
            onSaved={() => {}}
            onError={(e) => {
              failed.current = true;
              setError(e instanceof Error ? e.message : String(e));
            }}
          />
        )}
      </DialogContent>
    </Dialog>
  );
}
