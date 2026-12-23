import { ListCollapse, ListTree } from "lucide-react";
import { usePreferences, type Preferences } from "../composer/suggestion";
import { useI18n } from "../i18n";

// Whether a conversation shows the work behind each reply, for the
// assistants' sessions and for the others (transcript/details.ts). Until the
// server says, what it starts with.
export const showsDetails = (prefs: Preferences | null, assistant: boolean) =>
  assistant
    ? (prefs?.assistantDetails ?? false)
    : (prefs?.sessionDetails ?? true);

export function DetailToggles() {
  const { t } = useI18n();
  const { prefs, error, update } = usePreferences();
  const row = (label: string, assistant: boolean) => {
    const on = showsDetails(prefs, assistant);
    return (
      <button
        type="button"
        className="notify-toggle"
        role="switch"
        aria-checked={on}
        disabled={!prefs}
        title={t("details.tip")}
        onClick={() =>
          void update(
            assistant ? { assistantDetails: !on } : { sessionDetails: !on },
          )
        }
      >
        {on ? <ListTree size={14} /> : <ListCollapse size={14} />}
        <span className="notify-text">
          <span>{label}</span>
          <small>
            {error ||
              (!prefs
                ? t("details.loading")
                : on
                  ? t("details.shown")
                  : t("details.folded"))}
          </small>
        </span>
        <span className="notify-state">
          {on ? t("details.on") : t("details.off")}
        </span>
      </button>
    );
  };
  return (
    <>
      {row(t("details.assistant"), true)}
      {row(t("details.session"), false)}
    </>
  );
}
