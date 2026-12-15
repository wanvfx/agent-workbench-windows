import { Lightbulb, LightbulbOff } from "lucide-react";
import { usePreferences } from "../composer/suggestion";
import { useI18n } from "../i18n";

// Prompt suggestions for every session, in the header's ⋯ menu next to the
// notifications. Off, Claude Code makes none (no extra request per turn).
export function SuggestToggle() {
  const { t: tr } = useI18n();
  const { prefs, error, update } = usePreferences();
  const on = prefs?.suggestions ?? false;
  const hint = error
    ? error
    : !prefs
      ? tr("toggles.loading")
      : on
        ? tr("toggles.suggest.on")
        : tr("toggles.suggest.off");
  return (
    <button
      type="button"
      className="notify-toggle"
      role="switch"
      aria-checked={on}
      disabled={!prefs}
      title={tr("toggles.suggest.title")}
      onClick={() => void update({ suggestions: !on })}
    >
      {on ? <Lightbulb size={14} /> : <LightbulbOff size={14} />}
      <span className="notify-text">
        <span>{tr("toggles.suggest.label")}</span>
        <small>{hint}</small>
      </span>
      <span className="notify-state">{tr(on ? "toggles.on" : "toggles.off")}</span>
    </button>
  );
}
