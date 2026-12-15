import { useState } from "react";
import { Check, Copy } from "lucide-react";
import { copyText } from "../lib/copy";
import { ManualCopyDialog } from "../components/ManualCopyDialog";
import { useI18n } from "../i18n";

export function CopyButton({
  text,
  label,
}: {
  text: string;
  label?: string;
}) {
  const { t: tr } = useI18n();
  const caption = label ?? tr("transcript.copy");
  const [done, setDone] = useState(false);
  const [manual, setManual] = useState<string | null>(null);
  return (
    <>
      <button
        type="button"
        className="copy-button"
        aria-label={caption}
        title={caption}
        onClick={() =>
          void copyText(text).then((copied) => {
            if (!copied) return setManual(text);
            setDone(true);
            setTimeout(() => setDone(false), 1200);
          })
        }
      >
        {done ? <Check size={12} /> : <Copy size={12} />}
      </button>
      <ManualCopyDialog text={manual} onClose={() => setManual(null)} />
    </>
  );
}
