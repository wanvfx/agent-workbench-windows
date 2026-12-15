import { Sparkles } from "lucide-react";
import { useI18n } from "../i18n";
import { localizeStarter, pickStarter, type Starter } from "../lib/assistants";

// A row of ways to start (lib/assistants.ts MAIN_STARTERS): a click puts the
// start of the message in the composer (nothing is sent), or opens the
// routine dialog.
export function QuickStart({
  starters,
  onPick,
}: {
  starters: Starter[];
  onPick: (text: string) => void;
}) {
  const { t: tr } = useI18n();
  return (
    <div
      className="quick-start"
      role="group"
      aria-label={tr("assistantHome.quickStart")}
      // One line that scrolls sideways: a mouse wheel scrolls it too.
      onWheel={(e) => {
        const el = e.currentTarget;
        if (
          el.scrollWidth > el.clientWidth &&
          Math.abs(e.deltaY) > Math.abs(e.deltaX)
        )
          el.scrollLeft += e.deltaY;
      }}
    >
      <Sparkles size={13} aria-hidden className="quick-start-icon" />
      {starters.map((s) => (
        <button
          key={s.label}
          type="button"
          className="quick-start-chip"
          onClick={() => pickStarter(localizeStarter(s, tr), onPick)}
        >
          {s.labelKey ? tr(s.labelKey) : s.label}
        </button>
      ))}
    </div>
  );
}
